using System.Text;
using NsfCleaner.Core.Paths;

namespace NsfCleaner.Core.Scanning;

/// <summary>What the scanner could (or could not) do with a folder.</summary>
[Flags]
public enum FolderFlags
{
    None = 0,

    /// <summary>Junction, symbolic link or mount point: listed but never followed.</summary>
    Link = 1 << 0,

    /// <summary>Left out by a "skip scanning" exclusion.</summary>
    Excluded = 1 << 1,

    /// <summary>Could not be listed (access denied, removed during the scan...).</summary>
    Inaccessible = 1 << 2,

    /// <summary>The listing stopped part-way because of an error; sizes are lower bounds.</summary>
    Incomplete = 1 << 3,

    /// <summary>The scan was cancelled before this folder was read.</summary>
    NotScanned = 1 << 4,

    /// <summary>Root of a Git working tree (contains <c>.git</c>).</summary>
    GitRepository = 1 << 5,

    /// <summary>This folder is a Git working-tree root or lies inside one.</summary>
    InGitRepository = 1 << 6,
}

/// <summary>
/// One folder of a scanned tree. Only folders are kept in memory; files are streamed to an
/// <see cref="IScanObserver"/> and summarised here as sizes and counts.
/// </summary>
/// <remarks>
/// Sizes are bytes occupied on disk: cloud-only placeholders (OneDrive "files on demand")
/// count as zero. Totals are valid once the scan has completed.
/// </remarks>
public sealed class FolderNode
{
    private static readonly FolderNode[] NoChildren = [];
    private FolderNode[] _children = NoChildren;

    internal FolderNode(string name, FolderNode? parent, FolderFlags flags, DateTime lastWriteTimeUtc)
    {
        Name = name;
        Parent = parent;
        Flags = flags;
        LastWriteTimeUtc = lastWriteTimeUtc;
    }

    /// <summary>Folder name; for a tree root, its full path.</summary>
    public string Name { get; }

    public FolderNode? Parent { get; }

    public IReadOnlyList<FolderNode> Children => _children;

    public FolderFlags Flags { get; internal set; }

    public DateTime LastWriteTimeUtc { get; }

    /// <summary>Size on disk of the files directly in this folder.</summary>
    public long OwnSize { get; internal set; }

    /// <summary>Number of files directly in this folder.</summary>
    public int OwnFileCount { get; internal set; }

    /// <summary>Latest last-write time of the files directly in this folder (default when none).</summary>
    public DateTime OwnLatestFileWriteUtc { get; internal set; }

    /// <summary>Latest last-write time of any file below this folder: when its contents last changed.</summary>
    public DateTime LatestFileWriteUtc { get; private set; }

    /// <summary>Size on disk of everything below this folder.</summary>
    public long TotalSize { get; private set; }

    public long TotalFileCount { get; private set; }

    /// <summary>Number of folders below this one (not counting itself).</summary>
    public long TotalFolderCount { get; private set; }

    public bool IsRoot => Parent is null;

    public bool HasFlag(FolderFlags flag) => (Flags & flag) == flag;

    public string GetFullPath()
    {
        if (Parent is null)
        {
            return Name;
        }

        var segments = new Stack<string>();
        var node = this;
        while (node.Parent is not null)
        {
            segments.Push(node.Name);
            node = node.Parent;
        }

        var builder = new StringBuilder(node.Name, 256);
        foreach (var segment in segments)
        {
            if (builder[^1] != '\\')
            {
                builder.Append('\\');
            }

            builder.Append(segment);
        }

        return builder.ToString();
    }

    /// <summary>
    /// The nearest folder at or above this one that is a Git working-tree root, or <c>null</c>.
    /// When a scan starts inside a repository, the repository root lies outside the tree:
    /// see <see cref="ScanRootResult.EnclosingGitRepository"/>.
    /// </summary>
    public FolderNode? GetGitRepositoryRoot()
    {
        if (!HasFlag(FolderFlags.InGitRepository))
        {
            return null;
        }

        for (var node = this; node is not null; node = node.Parent)
        {
            if (node.HasFlag(FolderFlags.GitRepository))
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>This folder and every folder below it, parents before children.</summary>
    public IEnumerable<FolderNode> EnumerateSubtree()
    {
        var pending = new Stack<FolderNode>();
        pending.Push(this);
        while (pending.TryPop(out var node))
        {
            yield return node;
            for (var i = node._children.Length - 1; i >= 0; i--)
            {
                pending.Push(node._children[i]);
            }
        }
    }

    /// <summary>The folder at <paramref name="path"/> in this subtree, or <c>null</c>.</summary>
    public FolderNode? Find(string path)
    {
        var root = GetFullPath();
        if (!PathComparison.IsSameOrUnder(path, root))
        {
            return null;
        }

        var node = this;
        foreach (var segment in PathComparison.RelativeSegments(path, root))
        {
            node = node._children.FirstOrDefault(c => PathComparison.AreEqual(c.Name, segment));
            if (node is null)
            {
                return null;
            }
        }

        return node;
    }

    public override string ToString() => GetFullPath();

    internal static FolderNode CreateRoot(string path, FolderFlags flags, DateTime lastWriteTimeUtc) =>
        new(path, null, flags, lastWriteTimeUtc);

    internal void SetChildren(FolderNode[] children) => _children = children;

    /// <summary>Fills in the totals of this subtree (children before parents, no recursion).</summary>
    internal void ComputeTotals()
    {
        var order = EnumerateSubtree().ToList();
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var node = order[i];
            long size = node.OwnSize, files = node.OwnFileCount, folders = node._children.Length;
            var latest = node.OwnLatestFileWriteUtc;
            foreach (var child in node._children)
            {
                size += child.TotalSize;
                files += child.TotalFileCount;
                folders += child.TotalFolderCount;
                if (child.LatestFileWriteUtc > latest)
                {
                    latest = child.LatestFileWriteUtc;
                }
            }

            node.LatestFileWriteUtc = latest;

            node.TotalSize = size;
            node.TotalFileCount = files;
            node.TotalFolderCount = folders;
        }
    }
}
