using NsfCleaner.Core.Cleanup;

namespace NsfCleaner.Tests.Cleanup;

/// <summary>The bulk keeper rules on plain paths and dates: one copy always stays.</summary>
public class DuplicateKeeperRulesTests
{
    private static readonly DateTime Day = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DuplicateFile Old = File(@"D:\Archive\2019\trips\photos\photo.jpg", 0);
    private static readonly DuplicateFile Mid = File(@"C:\Users\me\Pictures\photo.jpg", 10);
    private static readonly DuplicateFile New = File(@"C:\Users\me\Downloads\photo (1).jpg", 20);

    private static readonly DuplicateFile[] Group = [Mid, Old, New];

    [Theory]
    [InlineData(KeeperRule.Oldest, @"D:\Archive\2019\trips\photos\photo.jpg")]
    [InlineData(KeeperRule.Newest, @"C:\Users\me\Downloads\photo (1).jpg")]
    [InlineData(KeeperRule.ShortestPath, @"C:\Users\me\Pictures\photo.jpg")]
    [InlineData(KeeperRule.DeepestPath, @"D:\Archive\2019\trips\photos\photo.jpg")]
    public void Plain_rules_keep_one_copy_and_select_all_the_others(KeeperRule rule, string keeper)
    {
        var decision = DuplicateKeeperRules.Decide(Group, rule);

        Assert.Equal(KeeperDecisionKind.Applied, decision.Kind);
        Assert.Equal(keeper, decision.Keeper!.Path);
        Assert.Equal(2, decision.ToDelete.Count);
        Assert.DoesNotContain(decision.Keeper, decision.ToDelete);
    }

    [Fact]
    public void Keep_in_a_location_keeps_the_copy_there_and_selects_the_copies_elsewhere()
    {
        var decision = DuplicateKeeperRules.Decide(Group, KeeperRule.KeepInLocation, @"D:\");

        Assert.Equal(Old, decision.Keeper);
        Assert.Equal([Mid, New], decision.ToDelete);
    }

    [Fact]
    public void Keep_in_a_location_with_two_copies_there_keeps_both_and_prefers_the_current_keeper()
    {
        var decision = DuplicateKeeperRules.Decide(Group, KeeperRule.KeepInLocation, @"C:\Users\me", currentKeeper: New.Path);

        Assert.Equal(New, decision.Keeper);
        Assert.Equal([Old], decision.ToDelete); // the other copy in C:\Users\me is not selected either
    }

    [Fact]
    public void Delete_in_a_location_selects_only_the_copies_there()
    {
        var decision = DuplicateKeeperRules.Decide(Group, KeeperRule.DeleteInLocation, @"C:\Users\me\Downloads", currentKeeper: New.Path);

        Assert.Equal([New], decision.ToDelete);
        Assert.Equal(Old, decision.Keeper); // the current keeper was in the folder, so the oldest elsewhere stays
    }

    [Fact]
    public void Delete_in_a_location_that_holds_every_copy_changes_nothing()
    {
        var decision = DuplicateKeeperRules.Decide([Mid, New], KeeperRule.DeleteInLocation, @"C:\Users");

        Assert.Equal(KeeperDecisionKind.AllCopiesInLocation, decision.Kind);
        Assert.Null(decision.Keeper);
        Assert.Empty(decision.ToDelete);
    }

    [Fact]
    public void A_location_without_copies_leaves_the_group_alone_and_folders_match_whole_names()
    {
        Assert.Equal(KeeperDecisionKind.NoCopyInLocation, DuplicateKeeperRules.Decide(Group, KeeperRule.KeepInLocation, @"E:\").Kind);
        Assert.Equal(KeeperDecisionKind.NoCopyInLocation, DuplicateKeeperRules.Decide(Group, KeeperRule.DeleteInLocation, @"C:\Users\me\Down").Kind);
    }

    [Fact]
    public void Applying_a_rule_again_changes_nothing()
    {
        var first = DuplicateKeeperRules.Decide(Group, KeeperRule.Newest);
        var reordered = new[] { New, Old, Mid };

        var second = DuplicateKeeperRules.Decide(reordered, KeeperRule.Newest, currentKeeper: first.Keeper!.Path);

        Assert.Equal(first.Keeper, second.Keeper);
        Assert.Equal(first.ToDelete.ToHashSet(), second.ToDelete.ToHashSet());
    }

    private static DuplicateFile File(string path, int days) => new(path, Day.AddDays(days), Day, IsSuggestedKeeper: false);
}
