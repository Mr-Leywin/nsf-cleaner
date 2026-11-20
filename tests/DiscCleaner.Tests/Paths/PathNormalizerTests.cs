using DiscCleaner.Core.Paths;

namespace DiscCleaner.Tests.Paths;

/// <summary>Pure string tests: no file-system access, so literal drive letters are fine here.</summary>
public class PathNormalizerTests
{
    [Theory]
    [InlineData(@"C:\Windows\..\Temp\", @"C:\Temp")]
    [InlineData(@"c:\temp", @"C:\temp")]
    [InlineData(@"C:/Data//Projects/", @"C:\Data\Projects")]
    [InlineData(@"C:\Data\.\Projects", @"C:\Data\Projects")]
    [InlineData(@"\\?\C:\Data\Projects", @"C:\Data\Projects")]
    [InlineData(@"\\?\UNC\server\share\folder", @"\\server\share\folder")]
    [InlineData(@"C:\Windows\System32.\kernel32.dll", @"C:\Windows\System32\kernel32.dll")]
    [InlineData(@"C:\Windows\System32\kernel32.dll   ", @"C:\Windows\System32\kernel32.dll")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\Data\console.txt", @"C:\Data\console.txt")]
    [InlineData(@"C:\Data\COM10", @"C:\Data\COM10")]
    public void Produces_the_canonical_form(string input, string expected)
    {
        Assert.True(PathNormalizer.TryNormalize(input, out var normalized, out var rejection), $"rejected: {rejection}");
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("", PathRejection.Empty)]
    [InlineData("   ", PathRejection.Empty)]
    [InlineData(@"relative\path", PathRejection.NotFullyQualified)]
    [InlineData(@"C:drive-relative", PathRejection.NotFullyQualified)]
    [InlineData(@"\rooted-without-drive", PathRejection.NotFullyQualified)]
    [InlineData(@"\\server-without-share", PathRejection.NotFullyQualified)]
    [InlineData(@"C:\Temp\*.tmp", PathRejection.InvalidCharacters)]
    [InlineData(@"C:\Temp\file?.txt", PathRejection.InvalidCharacters)]
    [InlineData(@"C:\Temp\a|b", PathRejection.InvalidCharacters)]
    [InlineData("C:\\Temp\\a\u0001b", PathRejection.InvalidCharacters)]
    [InlineData(@"C:\Temp\file.txt:hidden", PathRejection.AlternateDataStream)]
    [InlineData(@"C:\Temp\folder::$INDEX_ALLOCATION", PathRejection.AlternateDataStream)]
    [InlineData(@"\\.\PhysicalDrive0", PathRejection.DevicePath)]
    [InlineData(@"\\.\C:", PathRejection.DevicePath)]
    [InlineData(@"\\?\Volume{12345678-1234-1234-1234-123456789abc}\Windows", PathRejection.DevicePath)]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolume1\Windows", PathRejection.DevicePath)]
    [InlineData(@"\??\C:\Windows", PathRejection.DevicePath)]
    [InlineData(@"C:\Temp\CON", PathRejection.DevicePath)]
    [InlineData(@"C:\Temp\nul.txt", PathRejection.DevicePath)]
    [InlineData(@"C:\Temp\LPT1\file", PathRejection.DevicePath)]
    public void Rejects_paths_that_are_unsafe_to_hand_to_a_delete_api(string input, PathRejection expected)
    {
        Assert.False(PathNormalizer.TryNormalize(input, out _, out var rejection));
        Assert.Equal(expected, rejection);
    }

    [Fact]
    public void Normalize_throws_for_rejected_paths()
    {
        Assert.Throws<ArgumentException>(() => PathNormalizer.Normalize(@"C:\Temp\*"));
    }
}
