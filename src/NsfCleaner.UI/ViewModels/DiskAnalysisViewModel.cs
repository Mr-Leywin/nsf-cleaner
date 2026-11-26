using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Scanning;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels.DiskAnalysis;

namespace NsfCleaner.UI.ViewModels;

/// <summary>A drive offered on the empty Disk Analysis page.</summary>
public sealed record DriveChoice(string Root, string Text)
{
    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => Text;
}

/// <summary>
/// Which folders take the space: the tree of the last scan, largest first, expanded on demand.
/// Without a scan, a drive or folder can be analysed from here.
/// </summary>
public sealed partial class DiskAnalysisViewModel : PageViewModel
{
    /// <summary>Subfolders shown per folder; the rest is summarised in one line.</summary>
    internal const int MaxChildren = 300;

    private readonly IDriveSource _drives;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly ExclusionEditor _exclusions;
    private readonly SettingsService _settings;
    private readonly SystemPaths _paths;
    private readonly IElevationService _elevation;
    private readonly TimeProvider _time;
    private ScanOutcome? _outcome;
    private ExclusionEvaluator? _evaluator;
    private DateTime _now;

    public DiskAnalysisViewModel(
        ScanWorkflow workflow,
        IDriveSource drives,
        IDialogService dialogs,
        IShellService shell,
        ExclusionEditor exclusions,
        SettingsService settings,
        SystemPaths paths,
        IElevationService elevation,
        TimeProvider time)
    {
        Workflow = workflow;
        _drives = drives;
        _dialogs = dialogs;
        _shell = shell;
        _exclusions = exclusions;
        _settings = settings;
        _paths = paths;
        _elevation = elevation;
        _time = time;

        Workflow.Completed += (_, outcome) => Load(outcome);
        Workflow.PropertyChanged += OnWorkflowChanged;
        _settings.Changed += (_, _) => RefreshExclusions();
        if (Workflow.LastOutcome is { } last)
        {
            Load(last);
        }
    }

    public override string Title => "Disk Analizi";

    public override string Description => "Hangi klasörün ne kadar yer kapladığını büyükten küçüğe gör.";

    public override string IconGlyph => "";

    public ScanWorkflow Workflow { get; }

    public BulkObservableCollection<FolderRow> Rows { get; } = [];

    [ObservableProperty]
    public partial FolderRow? SelectedRow { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DriveChoice> Drives { get; private set; } = [];

    public bool HasTree => _outcome is not null;

    public bool ShowEmptyState => !HasTree && !Workflow.IsRunning;

    public string Summary => _outcome is not { } o
        ? string.Empty
        : $"{string.Join(", ", o.Roots)} · {Format.Bytes(o.Scan.TotalBytes)} · {Format.Count(o.Scan.FileCount, "dosya")} · {Format.Count(o.Scan.FolderCount, "klasör")} · {Format.DateTime(o.FinishedUtc)}";

    /// <summary>Locations that could not be read, with a hint when administrator rights would help.</summary>
    public string? ErrorText => _outcome is not { Scan.ErrorCount: > 0 } o
        ? null
        : _elevation.IsElevated
            ? $"{Format.Count(o.Scan.ErrorCount, "konum")} okunamadı; boyutlar bu konumlar olmadan hesaplandı."
            : $"{Format.Count(o.Scan.ErrorCount, "konum")} okunamadı (çoğu yalnızca yöneticiye açık). Ayarlar'dan yönetici olarak yeniden başlatırsan bunlar da taranır.";

    public override void OnNavigatedTo()
    {
        Drives = [.. _drives.GetDrives().Select(d => new DriveChoice(d.Root, $"{d.Root.TrimEnd('\\')} diskini analiz et"))];
        if (Workflow.LastOutcome is { } last && !ReferenceEquals(last, _outcome))
        {
            Load(last);
        }
    }

    public void Load(ScanOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        _outcome = outcome;
        _now = _time.GetUtcNow().UtcDateTime;
        _evaluator = null;
        SelectedRow = null;
        StatusMessage = null;

        var rows = new List<FolderRow>();
        foreach (var root in outcome.Scan.Roots.Where(r => r.Tree is not null))
        {
            var tree = root.Tree!;
            var isVolume = root.Drive is not null && root.Path is { } p && string.Equals(Path.GetPathRoot(p), p, StringComparison.OrdinalIgnoreCase);
            var reference = isVolume ? root.Drive!.TotalBytes : tree.TotalSize;
            var row = new FolderRow(this, tree, null, 0, FolderRowKind.Folder, tree.TotalSize, reference, _now);
            rows.Add(row);
        }

        Rows.ReplaceAll(rows);
        foreach (var root in rows)
        {
            root.IsExpanded = true; // the first level is what one wants to see
        }

        OnPropertyChanged(nameof(HasTree));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(ErrorText));
    }

    /// <summary>Rows shown under an expanded folder: subfolders and its own files, largest first.</summary>
    internal List<FolderRow> ChildRows(FolderRow row)
    {
        var node = row.Node!;
        var parentSize = node.TotalSize;
        var children = node.Children.OrderByDescending(c => c.TotalSize).ToList();
        var shown = children.Take(MaxChildren)
            .Select(c => new FolderRow(this, c, row, row.Depth + 1, FolderRowKind.Folder, c.TotalSize, parentSize, _now))
            .ToList();

        if (node.OwnFileCount > 0)
        {
            var files = new FolderRow(this, null, row, row.Depth + 1, FolderRowKind.Files, node.OwnSize, parentSize, _now) { Count = node.OwnFileCount };
            var at = shown.FindIndex(r => r.Size < files.Size);
            shown.Insert(at < 0 ? shown.Count : at, files);
        }

        if (children.Count > MaxChildren)
        {
            var rest = children.Skip(MaxChildren).ToList();
            shown.Add(new FolderRow(this, null, row, row.Depth + 1, FolderRowKind.More, rest.Sum(c => c.TotalSize), parentSize, _now) { Count = rest.Count });
        }

        return shown;
    }

    internal void OnExpansionChanged(FolderRow row)
    {
        var index = Rows.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        if (row.IsExpanded)
        {
            Rows.InsertRange(index + 1, ChildRows(row));
        }
        else
        {
            var end = index + 1;
            while (end < Rows.Count && Rows[end].Depth > row.Depth)
            {
                end++;
            }

            Rows.RemoveRange(index + 1, end - index - 1);
        }
    }

    /// <summary>The exclusion covering a folder path, with the current settings.</summary>
    internal ExclusionMatch? ExclusionOf(string path)
    {
        _evaluator ??= new ExclusionEvaluator(_settings.Current.Exclusions.ComposeWith(BuiltInExclusions.Create(_paths)));
        return string.IsNullOrEmpty(path) ? null : _evaluator.Match(path, isDirectory: true);
    }

    private void RefreshExclusions()
    {
        _evaluator = null;
        foreach (var row in Rows)
        {
            row.RefreshExclusion();
        }
    }

    // ================================================================== commands

    private bool CanScan => !Workflow.IsRunning;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task ScanDriveAsync(string? root) =>
        root is null ? Task.CompletedTask : Workflow.RunAsync([root], wholeDrives: true);

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task ScanFolderAsync()
    {
        var folder = _dialogs.PickFolder("Analiz edilecek klasörü seç");
        return folder is null ? Task.CompletedTask : Workflow.RunAsync([folder], wholeDrives: false);
    }

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task RescanAsync() =>
        _outcome is { } o ? Workflow.RunAsync(o.Roots, o.WholeDrives) : Task.CompletedTask;

    [RelayCommand]
    private void CancelScan() => Workflow.Cancel();

    [RelayCommand]
    private void ToggleExpand(FolderRow? row)
    {
        row ??= SelectedRow;
        if (row is { CanExpand: true })
        {
            row.IsExpanded = !row.IsExpanded;
        }
    }

    [RelayCommand]
    private void Expand(FolderRow? row)
    {
        row ??= SelectedRow;
        if (row is { CanExpand: true, IsExpanded: false })
        {
            row.IsExpanded = true;
        }
    }

    [RelayCommand]
    private void Collapse(FolderRow? row)
    {
        row ??= SelectedRow;
        if (row is { IsExpanded: true })
        {
            row.IsExpanded = false;
        }
        else if (row?.Parent is { } parent)
        {
            SelectedRow = parent; // Left on a child goes to its folder, like Explorer
        }
    }

    [RelayCommand]
    private void ShowInExplorer(FolderRow? row)
    {
        if (row is not null && row.Path.Length > 0)
        {
            _shell.ShowInExplorer(row.Path);
        }
    }

    [RelayCommand]
    private void CopyPath(FolderRow? row)
    {
        if (row is not null && row.Path.Length > 0)
        {
            _shell.CopyToClipboard(row.Path);
            StatusMessage = "Yol panoya kopyalandı.";
        }
    }

    [RelayCommand]
    private void SkipFolder(FolderRow? row) => Exclude(row, ExclusionMode.SkipScan);

    [RelayCommand]
    private void LockFolder(FolderRow? row) => Exclude(row, ExclusionMode.LockDeletion);

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

    private void Exclude(FolderRow? row, ExclusionMode mode)
    {
        if (row is not { IsFolder: true } || row.Path.Length == 0)
        {
            return;
        }

        var name = row.IsRoot ? row.Path : row.Name;
        StatusMessage = _exclusions.Add(ExclusionKind.Folder, row.Path, mode, name).Message;
    }

    private void OnWorkflowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScanWorkflow.IsRunning) or nameof(ScanWorkflow.State))
        {
            OnPropertyChanged(nameof(ShowEmptyState));
            ScanDriveCommand.NotifyCanExecuteChanged();
            ScanFolderCommand.NotifyCanExecuteChanged();
            RescanCommand.NotifyCanExecuteChanged();
        }
    }
}
