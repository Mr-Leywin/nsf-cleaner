using NsfCleaner.Core.Config;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels;
using NsfCleaner.UI.ViewModels.Dialogs;
using NsfCleaner.UI.ViewModels.Exclusions;

namespace NsfCleaner.Tests.UI;

/// <summary>The exclusions editor; every change is saved to the mock system's settings file.</summary>
public class ExclusionsViewModelTests : IDisposable
{
    private readonly UiHarness _ui = new();

    private ExclusionsViewModel Page => _ui.Get<ExclusionsViewModel>();

    public void Dispose() => _ui.Dispose();

    [Fact]
    public void Built_in_rules_are_grouped_and_separate_from_the_users_rules()
    {
        var headers = Page.BuiltInItems.OfType<RuleGroupHeader>().Select(h => h.Title).ToList();
        Assert.Equal(["Kişisel klasörler", "Oyun kayıtları ve modlar", "Tarayıcı profilleri", "Projeler ve tasarım dosyaları"], headers);
        Assert.Equal("Belgeler", BuiltIn(BuiltInExclusions.PersonalDocumentsId).Name);
        Assert.All(Page.BuiltInItems.OfType<ExclusionRuleViewModel>(), r => Assert.True(r.IsBuiltIn));
        Assert.Empty(Page.UserRules);
        Assert.False(Page.HasUserRules);
        Assert.True(BuiltIn("builtin.browser.chrome").HasCarveOuts);
    }

    [Fact]
    public void Turning_off_a_built_in_protection_asks_first()
    {
        var documents = BuiltIn(BuiltInExclusions.PersonalDocumentsId);

        documents.IsEnabled = false; // the fake declines

        var dialog = Assert.Single(_ui.Dialogs.OfType<MessageDialogViewModel>());
        Assert.Equal(DialogTone.Warning, dialog.Tone);
        Assert.True(BuiltIn(BuiltInExclusions.PersonalDocumentsId).IsEnabled);
        Assert.Empty(Saved().Exclusions.BuiltInOverrides);

        _ui.Dialogs.Answer = FakeDialogService.Accept;
        BuiltIn(BuiltInExclusions.PersonalDocumentsId).IsEnabled = false;

        Assert.False(Saved().Exclusions.BuiltInOverrides[BuiltInExclusions.PersonalDocumentsId].IsEnabled);
        Assert.False(BuiltIn(BuiltInExclusions.PersonalDocumentsId).IsEnabled);
    }

    [Fact]
    public async Task Exclusion_changes_reach_the_listed_results_at_once()
    {
        var holiday = _ui.Mock.CreateFile(@"Users\me\Documents\holiday.mp4", new string('h', 2 * 1024 * 1024));
        await _ui.ScanAsync();
        var row = _ui.Results.AllLeaves.Single(l => l.Path == holiday);
        Assert.True(row.IsLocked);

        _ui.Dialogs.Answer = FakeDialogService.Accept;
        BuiltIn(BuiltInExclusions.PersonalDocumentsId).IsEnabled = false;

        Assert.False(row.IsLocked);
        Assert.True(row.IsSelectable);
        Assert.False(row.IsSelected); // Level 3 still never selects itself

        BuiltIn(BuiltInExclusions.PersonalDocumentsId).IsEnabled = true;
        Assert.True(row.IsLocked);
    }

    [Fact]
    public void A_mode_change_is_saved_and_the_shipped_mode_needs_no_override()
    {
        BuiltIn(BuiltInExclusions.PersonalMusicId).IsSkipMode = true;
        Assert.Equal(ExclusionMode.SkipScan, Saved().Exclusions.BuiltInOverrides[BuiltInExclusions.PersonalMusicId].Mode);
        Assert.True(Page.HasOverrides);

        BuiltIn(BuiltInExclusions.PersonalMusicId).IsLockMode = true;
        Assert.Empty(Saved().Exclusions.BuiltInOverrides);
        Assert.Empty(_ui.Dialogs.Shown); // making protection stronger or switching modes never asks
    }

    [Fact]
    public void Picked_folders_and_files_become_rules_with_the_chosen_mode()
    {
        var games = _ui.Mock.CreateDirectory(@"Data\Games");
        var music = _ui.Mock.CreateDirectory(@"Data\Music");
        var file = _ui.Mock.CreateFile(@"Data\notes.txt", "n");
        Page.IsNewRuleSkip = true;
        _ui.Dialogs.FoldersToPick.AddRange([games, music]);
        _ui.Dialogs.FilesToPick.Add(file);

        Page.AddFoldersCommand.Execute(null);
        Page.AddFilesCommand.Execute(null);

        Assert.Equal(
            [(ExclusionKind.Folder, games), (ExclusionKind.Folder, music), (ExclusionKind.File, file)],
            Saved().Exclusions.UserRules.Select(r => (r.Kind, r.Value)));
        Assert.All(Saved().Exclusions.UserRules, r => Assert.Equal(ExclusionMode.SkipScan, r.Mode));
        Assert.Equal(3, Page.UserRules.Count);
        Assert.Equal("Klasör", Page.UserRules[0].KindText);

        Page.AddFoldersCommand.Execute(null);
        Assert.Equal("0 kural eklendi, 2 zaten vardı.", Page.StatusMessage);
        Assert.Equal(3, Saved().Exclusions.UserRules.Count);
    }

    [Fact]
    public void Dropped_paths_are_added_and_an_existing_item_takes_the_new_mode()
    {
        var folder = _ui.Mock.CreateDirectory(@"Data\Projects");
        var file = _ui.Mock.CreateFile(@"Data\budget.xlsx", "b");

        Page.AddPaths([folder, file]);
        Assert.Equal([ExclusionKind.Folder, ExclusionKind.File], Saved().Exclusions.UserRules.Select(r => r.Kind));

        Page.IsNewRuleSkip = true;
        Page.AddPaths([folder]);
        Assert.Equal(ExclusionMode.SkipScan, Saved().Exclusions.UserRules[0].Mode);
        Assert.Contains("Taramadan tamamen atla", Page.StatusMessage);
    }

    [Fact]
    public void Extensions_are_validated_and_several_can_be_added_at_once()
    {
        Page.ExtensionText = "mkv, .ISO";
        Page.AddExtensionCommand.Execute(null);

        Assert.Equal([".mkv", ".iso"], Saved().Exclusions.UserRules.Select(r => r.Value));
        Assert.Null(Page.ExtensionError);
        Assert.Equal(string.Empty, Page.ExtensionText);

        Page.ExtensionText = "a/b";
        Page.AddExtensionCommand.Execute(null);
        Assert.NotNull(Page.ExtensionError);
        Assert.Equal("a/b", Page.ExtensionText); // kept for correcting
        Assert.Equal(2, Saved().Exclusions.UserRules.Count);
    }

    [Fact]
    public void Removing_a_rule_can_be_undone_in_place()
    {
        Page.AddPaths([_ui.Mock.CreateDirectory(@"Data\A"), _ui.Mock.CreateDirectory(@"Data\B"), _ui.Mock.CreateDirectory(@"Data\C")]);

        Page.RemoveRuleCommand.Execute(Page.UserRules[1]);
        Assert.Equal(["A", "C"], Saved().Exclusions.UserRules.Select(r => r.Label));
        Assert.True(Page.CanUndo);

        Page.UndoRemoveCommand.Execute(null);
        Assert.Equal(["A", "B", "C"], Saved().Exclusions.UserRules.Select(r => r.Label));
        Assert.False(Page.CanUndo);
    }

    [Fact]
    public void User_rules_switch_off_without_a_question()
    {
        Page.AddPaths([_ui.Mock.CreateDirectory(@"Data\A")]);

        Page.UserRules[0].IsEnabled = false;

        Assert.False(Saved().Exclusions.UserRules[0].IsEnabled);
        Assert.Empty(_ui.Dialogs.Shown);
    }

    [Fact]
    public async Task Resetting_restores_the_built_ins_and_keeps_the_users_rules()
    {
        Page.AddPaths([_ui.Mock.CreateDirectory(@"Data\A")]);
        BuiltIn(BuiltInExclusions.PersonalMusicId).IsSkipMode = true;
        _ui.Dialogs.Answer = FakeDialogService.Accept;

        await Page.ResetBuiltInsCommand.ExecuteAsync(null);

        Assert.Empty(Saved().Exclusions.BuiltInOverrides);
        Assert.Single(Saved().Exclusions.UserRules);
    }

    [Fact]
    public void Elevated_sessions_explain_that_drag_and_drop_is_blocked()
    {
        using var ui = new UiHarness();
        ui.Elevation.IsElevated = true;

        Assert.True(ui.Get<ExclusionsViewModel>().IsElevated);
    }

    private ExclusionRuleViewModel BuiltIn(string id) =>
        Page.BuiltInItems.OfType<ExclusionRuleViewModel>().Single(r => r.Id == id);

    private AppSettings Saved() => _ui.Get<SettingsStore>().Load().Settings;
}
