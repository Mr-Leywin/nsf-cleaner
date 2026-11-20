using DiscCleaner.Core.Paths;

namespace DiscCleaner.Tests.Paths;

public class PathComparisonTests
{
    [Theory]
    [InlineData(@"C:\Data", @"C:\Data", true)]
    [InlineData(@"C:\Data\File.txt", @"C:\Data", true)]
    [InlineData(@"c:\data\file.txt", @"C:\Data", true)]
    [InlineData(@"C:\Data2\File.txt", @"C:\Data", false)]
    [InlineData(@"C:\Dat", @"C:\Data", false)]
    [InlineData(@"C:\Anything\Deep", @"C:\", true)]
    [InlineData(@"D:\Data", @"C:\Data", false)]
    public void IsSameOrUnder_compares_whole_segments(string path, string root, bool expected)
    {
        Assert.Equal(expected, PathComparison.IsSameOrUnder(path, root));
    }

    [Fact]
    public void IsStrictlyUnder_excludes_the_root_itself()
    {
        Assert.False(PathComparison.IsStrictlyUnder(@"C:\Data", @"C:\Data"));
        Assert.True(PathComparison.IsStrictlyUnder(@"C:\Data\x", @"C:\Data"));
    }

    [Fact]
    public void RelativeSegments_splits_the_part_below_the_root()
    {
        Assert.Equal(["a", "b.txt"], PathComparison.RelativeSegments(@"C:\Data\a\b.txt", @"C:\Data"));
        Assert.Equal(["Data", "a"], PathComparison.RelativeSegments(@"C:\Data\a", @"C:\"));
        Assert.Empty(PathComparison.RelativeSegments(@"C:\Data", @"C:\Data"));
    }
}
