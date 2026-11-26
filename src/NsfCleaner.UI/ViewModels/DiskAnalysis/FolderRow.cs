using CommunityToolkit.Mvvm.ComponentModel;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Scanning;
using NsfCleaner.UI.Helpers;

namespace NsfCleaner.UI.ViewModels.DiskAnalysis;

public enum FolderRowKind
{
    /// <summary>A scanned folder (expandable when it has subfolders).</summary>
    Folder,

    /// <summary>The files directly inside the parent folder, as one line.</summary>
    Files,

    /// <summary>"… and N smaller folders" when a folder has very many subfolders.</summary>
    More,
}

/// <summary>One line of the folder size tree.</summary>
public sealed class FolderRow : ObservableObject
{
    private readonly DateTime _now;
    private bool _isExpanded;
    private string? _path;
    private ExclusionMatch? _exclusion;
    private bool _exclusionKnown;

    internal FolderRow(DiskAnalysisViewModel owner, FolderNode? node, FolderRow? parent, int depth, FolderRowKind kind, long size, long parentSize, DateTime nowUtc)
    {
        Owner = owner;
        Node = node;
        Parent = parent;
        Depth = depth;
        Kind = kind;
        Size = size;
        ParentSize = parentSize;
        _now = nowUtc;
    }

    public DiskAnalysisViewModel Owner { get; }

    public FolderNode? Node { get; }

    public FolderRow? Parent { get; }

    public int Depth { get; }

    public FolderRowKind Kind { get; }

    public long Size { get; }

    /// <summary>The size the percentage is measured against (the parent folder, or the disk for a root).</summary>
    public long ParentSize { get; }

    /// <summary>For <see cref="FolderRowKind.Files"/> and <see cref="FolderRowKind.More"/>: how many files / folders.</summary>
    public long Count { get; init; }

    public bool IsFolder => Kind == FolderRowKind.Folder;

    public bool IsRoot => Parent is null;

    public string Name => Kind switch
    {
        FolderRowKind.Files => "Bu klasördeki dosyalar",
        FolderRowKind.More => $"… ve {Format.Count(Count)} küçük klasör daha",
        _ => Node!.Name,
    };

    /// <summary>Full path of the folder (of the parent folder for the other kinds).</summary>
    public string Path => _path ??= Kind == FolderRowKind.Folder ? Node!.GetFullPath() : Parent?.Path ?? string.Empty;

    public bool CanExpand => IsFolder && Node!.Children.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (CanExpand && SetProperty(ref _isExpanded, value))
            {
                Owner.OnExpansionChanged(this);
            }
        }
    }

    public double Fraction => ParentSize <= 0 ? 0 : Math.Clamp((double)Size / ParentSize, 0, 1);

    public double Percent => Fraction * 100;

    public string PercentText => ParentSize <= 0 ? string.Empty : Fraction switch
    {
        0 => "%0",
        < 0.001 => "<%0,1",
        _ => "%" + (Fraction * 100).ToString(Fraction < 0.1 ? "0.0" : "0", Format.Culture),
    };

    public string SizeText => Format.Bytes(Size);

    public string CountText => Kind switch
    {
        FolderRowKind.Files => Format.Count(Count, "dosya"),
        FolderRowKind.More => Format.Count(Count, "klasör"),
        _ => Node!.TotalFolderCount > 0
            ? $"{Format.Count(Node.TotalFileCount, "dosya")} · {Format.Count(Node.TotalFolderCount, "klasör")}"
            : Format.Count(Node.TotalFileCount, "dosya"),
    };

    public string LastChangeText => IsFolder && Node!.LatestFileWriteUtc != default ? Format.Age(Node.LatestFileWriteUtc, _now) : string.Empty;

    /// <summary>Why the size may be incomplete or zero (link, skipped, unreadable).</summary>
    public string? FlagText
    {
        get
        {
            if (!IsFolder)
            {
                return null;
            }

            var flags = Node!.Flags;
            return (flags & FolderFlags.Link) != 0 ? "Bağlantı (içine girilmedi)"
                : (flags & FolderFlags.Excluded) != 0 ? "Taramada atlandı"
                : (flags & FolderFlags.Inaccessible) != 0 ? "Erişilemedi"
                : (flags & FolderFlags.NotScanned) != 0 ? "Taranmadı"
                : (flags & FolderFlags.Incomplete) != 0 ? "Kısmen okunabildi"
                : null;
        }
    }

    public bool HasFlag => FlagText is not null;

    /// <summary>The exclusion that covers the folder now ("Kilitli" / "Atlanıyor").</summary>
    public string? ExclusionText
    {
        get
        {
            if (!IsFolder)
            {
                return null;
            }

            if (!_exclusionKnown)
            {
                _exclusion = Owner.ExclusionOf(Path);
                _exclusionKnown = true;
            }

            return _exclusion switch
            {
                null => null,
                { Mode: ExclusionMode.SkipScan } m => $"Atlanıyor · {m.Rule.Label ?? m.Rule.Value}",
                var m => $"Kilitli · {m.Rule.Label ?? m.Rule.Value}",
            };
        }
    }

    public bool HasExclusion => ExclusionText is not null;

    public string Glyph => Kind switch
    {
        FolderRowKind.Files => "",
        FolderRowKind.More => "",
        _ when (Node!.Flags & FolderFlags.Link) != 0 => "",
        _ when Parent is null => "",
        _ => "",
    };

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{Name}, {SizeText}, {PercentText}";

    /// <summary>Called after exclusions changed: the badge is looked up again.</summary>
    internal void RefreshExclusion()
    {
        _exclusionKnown = false;
        OnPropertyChanged(nameof(ExclusionText));
        OnPropertyChanged(nameof(HasExclusion));
    }
}
