using DiscCleaner.Core.Config;
using DiscCleaner.Core.Paths;
using DiscCleaner.Core.Protection;
using DiscCleaner.Tests.TestSupport;

namespace DiscCleaner.Tests.Protection;

/// <summary>
/// Read-only checks against the real system folders of the machine running the tests.
/// They only ask for verdicts; nothing is created or deleted outside %TEMP%.
/// </summary>
public class ProtectionGuardRealSystemTests
{
    private static readonly ProtectionGuard Guard = new(SystemPaths.Detect(AppPaths.CreateDefault()));

    private static string WindowsDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Real_system_files_are_protected()
    {
        Assert.Equal(ProtectionReason.WindowsDirectory, Guard.Evaluate(Path.Join(WindowsDirectory, @"System32\kernel32.dll")).Reason);
        Assert.Equal(ProtectionReason.WindowsDirectory, Guard.Evaluate(Path.Join(WindowsDirectory, "WinSxS")).Reason);
        Assert.Equal(ProtectionReason.WindowsDirectory, Guard.Evaluate(Path.Join(WindowsDirectory, "SysWOW64")).Reason);
        Assert.Equal(ProtectionReason.WindowsDirectory, Guard.EvaluateForDeletion(Path.Join(WindowsDirectory, @"System32\drivers"), Ct).Reason);
        Assert.Equal(ProtectionReason.VolumeRoot, Guard.Evaluate(Path.GetPathRoot(WindowsDirectory)!).Reason);
    }

    [Fact]
    public void Real_program_files_and_profile_folders_are_protected()
    {
        Assert.Equal(ProtectionReason.CriticalFolder, Guard.EvaluateForDeletion(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Ct).Reason);
        Assert.Equal(ProtectionReason.CriticalFolder, Guard.EvaluateForDeletion(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Ct).Reason);
        Assert.Equal(ProtectionReason.CriticalFolder, Guard.EvaluateForDeletion(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Ct).Reason);
        Assert.Equal(ProtectionReason.CriticalFolder, Guard.EvaluateForDeletion(Path.GetTempPath(), Ct).Reason);
    }

    [Fact]
    public void Short_name_of_program_files_is_still_protected()
    {
        var shortPath = ShortPath.Get(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Assert.SkipUnless(ShortPath.HasShortSegments(shortPath), "8.3 name generation is disabled on the system volume.");

        Assert.Equal(ProtectionReason.CriticalFolder, Guard.EvaluateForDeletion(shortPath!, Ct).Reason);
    }

    [Fact]
    public void An_ordinary_temp_file_is_not_protected()
    {
        var path = Path.Join(Path.GetTempPath(), $"disccleaner-missing-{Guid.NewGuid():N}.tmp");

        Assert.False(Guard.EvaluateForDeletion(path, Ct).IsProtected);
    }
}
