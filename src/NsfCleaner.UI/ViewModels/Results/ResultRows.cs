using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Protection;
using NsfCleaner.UI.Helpers;

namespace NsfCleaner.UI.ViewModels.Results;

/// <summary>A row of the results list (level header, category, duplicate group, item).</summary>
public abstract class ResultRow(ResultsViewModel owner, int depth) : ObservableObject
{
    public ResultsViewModel Owner { get; } = owner;

    /// <summary>Indentation level: 0 level header, 1 category, 2 item / duplicate group, 3 copy.</summary>
    public int Depth { get; } = depth;
}

/// <summary>A row that groups selectable items and offers a tri-state checkbox for them.</summary>
public abstract class GroupRow(ResultsViewModel owner, int depth) : ResultRow(owner, depth)
{
    private bool _isExpanded;

    /// <summary>Every selectable or informational leaf below this row.</summary>
    public abstract IEnumerable<CandidateRow> Leaves { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                Owner.OnExpansionChanged(this);
            }
        }
    }

    /// <summary>
    /// <c>true</c> when every selectable item (that the current filter shows) is selected,
    /// <c>false</c> when none, <c>null</c> otherwise. Setting it selects or clears them all.
    /// </summary>
    public bool? IsChecked
    {
        get
        {
            var any = false;
            var all = true;
            foreach (var leaf in Leaves)
            {
                if (!leaf.IsSelectable || !Owner.Passes(leaf))
                {
                    continue;
                }

                any |= leaf.IsSelected;
                all &= leaf.IsSelected;
            }

            return !any ? false : all ? true : null;
        }
        set => Owner.SetSelection(this, value == true);
    }

    public bool HasSelectable => Leaves.Any(l => l.IsSelectable);

    public long TotalSize => Leaves.Sum(l => l.Size);

    public long SelectedSize => Leaves.Where(l => l.IsSelected).Sum(l => l.Size);

    public int ItemCount => Leaves.Count();

    public int SelectedCount => Leaves.Count(l => l.IsSelected);

    public string TotalSizeText => Format.Bytes(TotalSize);

    public virtual string CountText =>
        SelectedCount == 0
            ? Format.Count(ItemCount, "öğe")
            : $"{Format.Count(ItemCount, "öğe")} · {Format.Count(SelectedCount)} seçili ({Format.Bytes(SelectedSize)})";

    /// <summary>Raised by the owner after selections below changed.</summary>
    public virtual void RefreshSelection()
    {
        OnPropertyChanged(nameof(IsChecked));
        OnPropertyChanged(nameof(SelectedSize));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>Raised by the owner after items below were added, removed or changed.</summary>
    public virtual void RefreshTotals()
    {
        RefreshSelection();
        OnPropertyChanged(nameof(TotalSize));
        OnPropertyChanged(nameof(TotalSizeText));
        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(HasSelectable));
    }
}

/// <summary>"SEVİYE 1 · Güvenli" with its categories.</summary>
public sealed class LevelHeaderRow(ResultsViewModel owner, RiskLevelInfo info) : GroupRow(owner, 0)
{
    public RiskLevelInfo Info { get; } = info;

    public RiskLevel Level => Info.Level;

    public List<CategoryRow> Categories { get; } = [];

    public override IEnumerable<CandidateRow> Leaves => Categories.SelectMany(c => c.Leaves);

    public bool IsProtectedLevel => Level == RiskLevel.Protected;

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{Info.Badge} {Info.Title}, {TotalSizeText}";
}

/// <summary>A category inside a level, e.g. "Tarayıcı önbellekleri".</summary>
public sealed class CategoryRow(ResultsViewModel owner, LevelHeaderRow level, CleanupCategory category) : GroupRow(owner, 1)
{
    public LevelHeaderRow Parent { get; } = level;

    public CategoryInfo Info { get; } = CategoryInfo.Of(category);

    public CleanupCategory Category { get; } = category;

    public RiskLevel Level => Parent.Level;

    public string Title => Level == RiskLevel.Protected
        ? Category == CleanupCategory.LargeFiles ? "Büyük sistem dosyaları" : $"{Info.Title} (korumalı)"
        : Info.Title;

    /// <summary>Why the items are offered — or, for Level 4, why they are only shown.</summary>
    public string Why => Level == RiskLevel.Protected
        ? "Windows'un çalışması için gereken dosyalar (ör. sayfa dosyası, hazırda bekletme dosyası). Yalnızca ne kadar yer kapladıklarını görmen için listelenir; silinemezler."
        : Info.Why;

    /// <summary><see cref="CandidateRow"/>s, or <see cref="DuplicateGroupRow"/>s for duplicates.</summary>
    public List<ResultRow> Children { get; } = [];

    public override IEnumerable<CandidateRow> Leaves => Children.SelectMany(c => c switch
    {
        CandidateRow item => [item],
        DuplicateGroupRow group => group.Copies,
        _ => Enumerable.Empty<CandidateRow>(),
    });

    public bool IsDuplicates => Category == CleanupCategory.Duplicates;

    public override string CountText => IsDuplicates
        ? $"{Format.Count(Children.Count, "grup")} · {base.CountText}"
        : base.CountText;

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{Title}, {TotalSizeText}";
}

/// <summary>
/// Files with identical content. One copy (the keeper) always stays; the others are
/// <see cref="Copies"/> the user may select.
/// </summary>
public sealed class DuplicateGroupRow : GroupRow
{
    private KeeperRow _keeper;

    public DuplicateGroupRow(ResultsViewModel owner, CategoryRow parent, DuplicateGroup group, KeeperRow keeper)
        : base(owner, 2)
    {
        Parent = parent;
        Group = group;
        _keeper = keeper;
    }

    public CategoryRow Parent { get; }

    public DuplicateGroup Group { get; private set; }

    public KeeperRow Keeper
    {
        get => _keeper;
        set
        {
            if (SetProperty(ref _keeper, value))
            {
                OnPropertyChanged(nameof(Name));
            }
        }
    }

    public List<CandidateRow> Copies { get; } = [];

    public override IEnumerable<CandidateRow> Leaves => Copies;

    /// <summary>The keeper followed by the copies (for the details pane).</summary>
    public IReadOnlyList<ResultRow> Members => [Keeper, .. Copies];

    public string Name => Path.GetFileName(Keeper.Path);

    public long CopySize => Group.Size;

    public string Summary => $"{Format.Count(Copies.Count + 1, "kopya")} · her biri {Format.Bytes(Group.Size)}";

    public string HashText => Group.Hash.Length > 16 ? Group.Hash[..16] + "…" : Group.Hash;

    /// <summary>The group as the cleanup must see it: the keeper the user chose is the suggested one.</summary>
    public DuplicateGroup ToGroup() => Group with
    {
        Files = [.. Group.Files.Select(f => f with { IsSuggestedKeeper = PathEquals(f.Path, Keeper.Path) })],
    };

    public override void RefreshTotals()
    {
        base.RefreshTotals();
        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"Kopya grubu: {Name}, {Summary}";

    private static bool PathEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The copy of a duplicate group that stays. Never selectable.</summary>
public sealed class KeeperRow(ResultsViewModel owner, DuplicateGroupRow? group, DuplicateFile file, DateTime nowUtc) : ResultRow(owner, 3)
{
    public DuplicateGroupRow? Group { get; internal set; } = group;

    public string Path { get; } = file.Path;

    public DuplicateFile File { get; } = file;

    public string Name => System.IO.Path.GetFileName(Path);

    public string Location => System.IO.Path.GetDirectoryName(Path) ?? Path;

    public string DateText => Format.Age(File.LastWriteTimeUtc, nowUtc);

    public string LastWriteText => Format.DateTime(File.LastWriteTimeUtc);

    public string SizeText => Group is null ? string.Empty : Format.Bytes(Group.Group.Size);

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"Kalacak kopya: {Name}";
}

/// <summary>One cleanup candidate: a file, folder, folder contents or a Recycle Bin.</summary>
public sealed class CandidateRow : ResultRow
{
    private readonly DateTime _now;
    private CleanupCandidate _candidate;
    private bool _isSelected;
    private bool _isLiftedByUser;
    private string? _statusNote;

    public CandidateRow(ResultsViewModel owner, CleanupCandidate candidate, int depth, DateTime nowUtc)
        : base(owner, depth)
    {
        _candidate = candidate;
        _now = nowUtc;
        _isSelected = candidate.IsPreselected;
    }

    public CleanupCandidate Candidate
    {
        get => _candidate;
        private set
        {
            _candidate = value;
            OnPropertyChanged(string.Empty); // everything derived from it
        }
    }

    public CategoryRow? Category { get; internal set; }

    public DuplicateGroupRow? DuplicateGroup { get; internal set; }

    public string Path => Candidate.Path;

    public long Size => Candidate.Size;

    public RiskLevel Level => Candidate.Level;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            var next = value && IsSelectable;
            if (SetProperty(ref _isSelected, next))
            {
                Owner.OnItemSelectionChanged(this);
            }
            else if (value != next)
            {
                OnPropertyChanged(); // a checkbox ticked on a locked row springs back
            }
        }
    }

    public bool IsSelectable => Candidate.IsSelectable;

    public bool IsLocked => Candidate.IsLocked;

    public bool IsProtected => Candidate.IsProtected;

    public bool IsDuplicateCopy => Candidate.DuplicateGroupId is not null;

    /// <summary>The user lifted a lock for this item (for this cleanup).</summary>
    public bool IsLiftedByUser
    {
        get => _isLiftedByUser;
        private set => SetProperty(ref _isLiftedByUser, value);
    }

    public bool CanLift => Candidate.Lock?.CanBeLiftedForItem == true && Candidate.Kind is CandidateKind.File or CandidateKind.Folder;

    /// <summary>What happened to it in the last cleanup (when it is still listed).</summary>
    public string? StatusNote
    {
        get => _statusNote;
        set
        {
            if (SetProperty(ref _statusNote, value))
            {
                OnPropertyChanged(nameof(HasStatusNote));
            }
        }
    }

    public bool HasStatusNote => !string.IsNullOrEmpty(StatusNote);

    public string Name => Candidate.Kind switch
    {
        CandidateKind.RecycleBin => Candidate.Title,
        _ => System.IO.Path.GetFileName(Path.TrimEnd('\\')) is { Length: > 0 } name ? name : Path,
    };

    /// <summary>Where it is: the parent folder for files, the folder itself for folder entries.</summary>
    public string Location => Candidate.Kind switch
    {
        CandidateKind.File => System.IO.Path.GetDirectoryName(Path) ?? Path,
        _ => Path,
    };

    /// <summary>Why it is offered (from the analysis), e.g. "Eski indirme (45 gün)".</summary>
    public string Reason => Candidate.Kind == CandidateKind.RecycleBin
        ? $"{Format.Count(Candidate.FileCount, "öğe")} silinmiş öğe"
        : Candidate.Title;

    public string SizeText => Format.Bytes(Size);

    public string DateText => Format.Age(Candidate.LastWriteTimeUtc, _now);

    public string LastWriteText => Format.DateTime(Candidate.LastWriteTimeUtc);

    public string LastAccessText => Format.DateTime(Candidate.LastAccessTimeUtc);

    public bool HasLastAccess => Candidate.LastAccessTimeUtc is not null;

    public bool IsFolderEntry => Candidate.Kind is CandidateKind.Folder or CandidateKind.FolderContents;

    /// <summary>The category's "why", or the protection reason for Level 4.</summary>
    public string? Why => IsProtected ? $"{ProtectionText}. Sistem veya kurulu programlar için gerekli." : Category?.Why;

    public string LevelBadge => RiskLevelInfo.All.First(i => i.Level == Level).Badge;

    public string LevelTitle => RiskLevelInfo.All.First(i => i.Level == Level).Title;

    public string FileCountText => Candidate.Kind == CandidateKind.File ? string.Empty : Format.Count(Candidate.FileCount, "dosya");

    public string KindGlyph => Candidate.Kind switch
    {
        CandidateKind.File => "",
        CandidateKind.RecycleBin => "",
        _ => "",
    };

    /// <summary>"Belgeler" — the exclusion that locks the item.</summary>
    public string? LockLabel => Candidate.Lock is { } match ? LockName(match) : null;

    public string? LockText => Candidate.Lock is { } match
        ? match.Mode == ExclusionMode.SkipScan
            ? $"Taramada atlanıyor · {LockName(match)}"
            : $"Kilitli · {LockName(match)}"
        : null;

    public string? ProtectionText => IsProtected ? ProtectionReasonText.Describe(Candidate.Protection) : null;

    /// <summary>Short state shown instead of a checkbox when the row cannot be selected.</summary>
    public string StateTooltip => IsProtected
        ? $"Seviye 4 · {ProtectionText}. Sistem için gerekli; hiçbir koşulda silinemez."
        : IsLocked
            ? CanLift
                ? $"{LockText}. Ayrıntı panelindeki (ya da sağ tık menüsündeki) \"Kilidi kaldır\" ile yalnızca bu öğeyi bu temizlik için silinebilir yapabilirsin."
                : $"{LockText}. İstisnalar sayfasından değiştirilebilir."
            : IsLiftedByUser
                ? "Kilidini bu temizlik için sen kaldırdın."
                : "Seçmek için tıkla.";

    public string FolderName => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path.TrimEnd('\\')) ?? string.Empty);

    public bool CanExcludeFolder => Candidate.Kind != CandidateKind.RecycleBin && System.IO.Path.GetDirectoryName(Path.TrimEnd('\\')) is not null;

    public bool CanExcludeItem => Candidate.Kind != CandidateKind.RecycleBin;

    public bool HasLocation => Candidate.Kind != CandidateKind.RecycleBin;

    /// <summary>Replaces the candidate after a lock change (selection is kept only while selectable).</summary>
    internal void Update(CleanupCandidate candidate, bool liftedByUser)
    {
        Candidate = candidate;
        IsLiftedByUser = liftedByUser;
        if (!candidate.IsSelectable && _isSelected)
        {
            _isSelected = false;
            OnPropertyChanged(nameof(IsSelected));
            Owner.OnItemSelectionChanged(this);
        }
    }

    /// <summary>Sets the selection without notifying the owner (bulk changes).</summary>
    internal bool SetSelectedSilently(bool value)
    {
        var next = value && IsSelectable;
        if (_isSelected == next)
        {
            return false;
        }

        _isSelected = next;
        OnPropertyChanged(nameof(IsSelected));
        return true;
    }

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() =>
        $"{Name}, {SizeText}, {(IsProtected ? "korumalı" : IsLocked ? "kilitli" : IsSelected ? "seçili" : "seçili değil")}";

    internal void ShrinkBy(long bytes)
    {
        Candidate = Candidate with { Size = Math.Max(0, Candidate.Size - bytes) };
    }

    private static string LockName(ExclusionMatch match) =>
        match.Type == ExclusionMatchType.ContainsExcludedItem
            ? $"içinde korunan öğe var ({match.Rule.Label ?? match.Rule.Value})"
            : match.Rule.Label ?? match.Rule.Value;
}
