using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using NsfCleaner.Core.Cleanup;

namespace NsfCleaner.Tests.TestSupport;

internal sealed class FakeSoftwareCatalog(params string[] names) : IInstalledSoftwareCatalog
{
    public IReadOnlyCollection<string> GetNames() => names;
}

internal sealed class FakeRecycleBin((long Size, long Items)? result = null) : IRecycleBinInfo
{
    public List<string> Queried { get; } = [];

    public (long Size, long Items)? Query(string volumeRoot)
    {
        Queried.Add(volumeRoot);
        return result;
    }
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal static class FileAge
{
    /// <summary>Sets creation, last-write and last-access time to <paramref name="days"/> days ago.</summary>
    public static string Set(string path, double days, DateTime? now = null)
    {
        var time = (now ?? DateTime.UtcNow).AddDays(-days);
        if (Directory.Exists(path))
        {
            Directory.SetCreationTimeUtc(path, time);
            Directory.SetLastWriteTimeUtc(path, time);
            Directory.SetLastAccessTimeUtc(path, time);
        }
        else
        {
            File.SetCreationTimeUtc(path, time);
            File.SetLastWriteTimeUtc(path, time);
            File.SetLastAccessTimeUtc(path, time);
        }

        return path;
    }
}

/// <summary>Writes minimal but valid Windows shortcuts (MS-SHLLINK) pointing at a local path.</summary>
internal static class ShortcutFile
{
    private static readonly Guid ShellLinkClassId = new("00021401-0000-0000-C000-000000000046");

    public static string Create(string shortcutPath, string target, uint driveType = 3, bool unicode = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        File.WriteAllBytes(shortcutPath, Build(target, driveType, unicode));
        return shortcutPath;
    }

    public static byte[] Build(string target, uint driveType = 3, bool unicode = true)
    {
        var header = new byte[0x4C];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x4C);
        ShellLinkClassId.TryWriteBytes(header.AsSpan(4));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x14), 0x2 | 0x80); // HasLinkInfo | IsUnicode
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x3C), 1);           // ShowCommand

        var headerSize = unicode ? 0x24 : 0x1C;
        var volumeId = new byte[0x11];
        BinaryPrimitives.WriteUInt32LittleEndian(volumeId, 0x11);
        BinaryPrimitives.WriteUInt32LittleEndian(volumeId.AsSpan(4), driveType);
        BinaryPrimitives.WriteUInt32LittleEndian(volumeId.AsSpan(12), 0x10);

        var ansiPath = ShortcutReader.AnsiEncoding.GetBytes(target + "\0");
        var ansiSuffix = new byte[] { 0 };
        var unicodePath = unicode ? Encoding.Unicode.GetBytes(target + "\0") : [];
        var unicodeSuffix = unicode ? new byte[] { 0, 0 } : [];

        var volumeOffset = headerSize;
        var ansiPathOffset = volumeOffset + volumeId.Length;
        var ansiSuffixOffset = ansiPathOffset + ansiPath.Length;
        var unicodePathOffset = ansiSuffixOffset + ansiSuffix.Length;
        var unicodeSuffixOffset = unicodePathOffset + unicodePath.Length;
        var size = unicodeSuffixOffset + unicodeSuffix.Length;

        var info = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(info, (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(4), (uint)headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(8), 1); // VolumeIDAndLocalBasePath
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(12), (uint)volumeOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(16), (uint)ansiPathOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(24), (uint)ansiSuffixOffset);
        if (unicode)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(28), (uint)unicodePathOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(32), (uint)unicodeSuffixOffset);
        }

        volumeId.CopyTo(info, volumeOffset);
        ansiPath.CopyTo(info, ansiPathOffset);
        ansiSuffix.CopyTo(info, ansiSuffixOffset);
        unicodePath.CopyTo(info, unicodePathOffset);
        unicodeSuffix.CopyTo(info, unicodeSuffixOffset);

        return [.. header, .. info, 0, 0, 0, 0]; // terminal extra-data block
    }

    /// <summary>Creates a shortcut the way Windows itself does (WScript.Shell). Returns false if unavailable.</summary>
    public static bool TryCreateWithShell(string shortcutPath, string target)
    {
        var script = $"$s = (New-Object -ComObject WScript.Shell).CreateShortcut('{shortcutPath}'); $s.TargetPath = '{target}'; $s.Save()";
        var startInfo = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", script })
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            process.StandardError.ReadToEnd();
            return process.WaitForExit(30_000) && process.ExitCode == 0 && File.Exists(shortcutPath);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>NTFS hard links (no administrator rights needed).</summary>
internal static class HardLink
{
    public static void Create(string linkPath, string existingFile)
    {
        var startInfo = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "/c", "mklink", "/H", linkPath, existingFile })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"mklink /H failed: {error}");
        }
    }
}
