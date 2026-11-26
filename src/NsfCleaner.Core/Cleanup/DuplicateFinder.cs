using System.Buffers;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using NsfCleaner.Core.Interop;
using NsfCleaner.Core.Paths;

namespace NsfCleaner.Core.Cleanup;

internal sealed record DuplicateInput(string Path, long Size, DateTime CreationTimeUtc, DateTime LastWriteTimeUtc);

/// <summary>
/// Finds files with identical content in three narrowing steps: same size → same SHA-256 of
/// the first 64 KB → same SHA-256 of the whole file. Hard links (one file under several names)
/// are recognised by file ID and are not duplicates. Files are opened read-only, never
/// followed through links, cloud-only files are never read (that would download them), and
/// reading does not change their last-access time.
/// </summary>
internal sealed class DuplicateFinder(ILogger logger)
{
    internal const int PartialBytes = 64 * 1024;
    private const int BufferSize = 1024 * 1024;
    private const int MaxParallelReads = 4;
    private const uint CloudOnlyAttributes = 0x1000 | 0x4_0000 | 0x40_0000;

    private long _hashedBytes;
    private long _bytesToHash;
    private int _unreadable;

    public int UnreadableFiles => _unreadable;

    public List<DuplicateGroup> Find(IReadOnlyList<DuplicateInput> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        var sameSize = files
            .GroupBy(f => f.Size)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToList();

        _bytesToHash = sameSize.Sum(f => Math.Min(f.Size, PartialBytes));
        Report(progress);

        // Step 2: identity and first 64 KB.
        var partial = Hash(sameSize, partialOnly: true, progress, cancellationToken);
        var samePrefix = partial
            .GroupBy(p => (p.File.Size, p.Hash))
            .Select(g => DistinctFiles(g))
            .Where(g => g.Count > 1)
            .ToList();

        // Step 3: the whole content (already known for files that fit in the first block).
        var needFullHash = samePrefix.SelectMany(g => g).Where(p => p.File.Size > PartialBytes).Select(p => p.File).ToList();
        Interlocked.Add(ref _bytesToHash, needFullHash.Sum(f => f.Size));
        var full = Hash(needFullHash, partialOnly: false, progress, cancellationToken).ToDictionary(p => p.File.Path, p => p.Hash, StringComparer.OrdinalIgnoreCase);

        var groups = new List<DuplicateGroup>();
        foreach (var candidates in samePrefix)
        {
            var byContent = candidates
                .Select(p => (p.File, Hash: p.File.Size <= PartialBytes ? p.Hash : full.GetValueOrDefault(p.File.Path)))
                .Where(p => p.Hash is not null)
                .GroupBy(p => p.Hash!, StringComparer.Ordinal);

            foreach (var copies in byContent)
            {
                var members = copies.Select(c => c.File).ToList();
                if (members.Count > 1)
                {
                    groups.Add(CreateGroup(copies.Key, members));
                }
            }
        }

        return groups;
    }

    private static List<HashedFile> DistinctFiles(IEnumerable<HashedFile> files) =>
        files.GroupBy(f => f.Identity).Select(g => g.OrderBy(f => f.File.Path, StringComparer.OrdinalIgnoreCase).First()).ToList();

    private static DuplicateGroup CreateGroup(string hash, List<DuplicateInput> members)
    {
        var keeper = members
            .OrderBy(m => m.CreationTimeUtc)
            .ThenBy(m => m.Path.Length)
            .ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
            .First();

        return new DuplicateGroup
        {
            Id = hash[..16],
            Hash = hash,
            Size = members[0].Size,
            Files = members
                .OrderBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
                .Select(m => new DuplicateFile(m.Path, m.CreationTimeUtc, m.LastWriteTimeUtc, ReferenceEquals(m, keeper)))
                .ToList(),
        };
    }

    private List<HashedFile> Hash(List<DuplicateInput> files, bool partialOnly, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        var results = new HashedFile?[files.Count];
        Parallel.For(
            0,
            files.Count,
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelReads, CancellationToken = cancellationToken },
            index =>
            {
                results[index] = TryHash(files[index], partialOnly, cancellationToken);
                Report(progress);
            });

        return results.OfType<HashedFile>().ToList();
    }

    private HashedFile? TryHash(DuplicateInput file, bool partialOnly, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(partialOnly ? PartialBytes : BufferSize);
        try
        {
            using var handle = Open(file.Path, out var info);
            if (handle is null)
            {
                return Unreadable(file, "could not be opened");
            }

            var size = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
            if ((info.FileAttributes & CloudOnlyAttributes) != 0 || size != file.Size)
            {
                return Unreadable(file, "changed since the scan or not stored locally");
            }

            using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 0);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var remaining = partialOnly ? Math.Min(size, PartialBytes) : size;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (read == 0)
                {
                    return Unreadable(file, "ended early");
                }

                hash.AppendData(buffer, 0, read);
                remaining -= read;
                Interlocked.Add(ref _hashedBytes, read);
            }

            return new HashedFile(file, Convert.ToHexString(hash.GetHashAndReset()), (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unreadable(file, ex.Message);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Read-only, never through a link, and without touching the last-access time.</summary>
    private static SafeFileHandle? Open(string path, out NativeMethods.ByHandleFileInformation info)
    {
        info = default;
        var extended = PathResolver.ToExtendedPath(path);
        const uint flags = NativeMethods.FileFlagSequentialScan | NativeMethods.FileFlagOpenReparsePoint;

        var handle = NativeMethods.CreateFileW(extended, NativeMethods.GenericRead | NativeMethods.FileWriteAttributes, NativeMethods.FileShareAll, IntPtr.Zero, NativeMethods.OpenExisting, flags, IntPtr.Zero);
        var preserveAccessTime = !handle.IsInvalid;
        if (!preserveAccessTime)
        {
            handle.Dispose();
            handle = NativeMethods.CreateFileW(extended, NativeMethods.GenericRead, NativeMethods.FileShareAll, IntPtr.Zero, NativeMethods.OpenExisting, flags, IntPtr.Zero);
        }

        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        if (preserveAccessTime)
        {
            var keep = -1L;
            NativeMethods.SetFileTime(handle, IntPtr.Zero, ref keep, IntPtr.Zero);
        }

        if (!NativeMethods.GetFileInformationByHandle(handle, out info)
            || (info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0
            || (info.FileAttributes & (uint)FileAttributes.Directory) != 0)
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }

    private HashedFile? Unreadable(DuplicateInput file, string reason)
    {
        Interlocked.Increment(ref _unreadable);
        logger.LogDebug("Duplicate check skipped {Path}: {Reason}", file.Path, reason);
        return null;
    }

    private void Report(IProgress<AnalysisProgress>? progress) =>
        progress?.Report(new AnalysisProgress(AnalysisStage.HashingDuplicates, Interlocked.Read(ref _hashedBytes), Interlocked.Read(ref _bytesToHash)));

    private sealed record HashedFile(DuplicateInput File, string Hash, (uint Volume, ulong FileIndex) Identity);
}
