using NsfCleaner.Core.Protection;
using NsfCleaner.Tests.TestSupport;

namespace NsfCleaner.Tests.Protection;

/// <summary>
/// Level 4 rules exercised against a mock Windows layout in a temp folder.
/// Nothing is ever deleted: these tests only ask the guard for verdicts.
/// </summary>
public sealed class ProtectionGuardTests : IDisposable
{
    private readonly MockSystem _system = new();
    private readonly ProtectionGuard _guard;

    public ProtectionGuardTests() => _guard = new ProtectionGuard(_system.Paths);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _system.Dispose();

    [Theory]
    // Windows: everything protected except a few cleanable folders (whose roots stay).
    [InlineData(@"Windows", ProtectionReason.WindowsDirectory)]
    [InlineData(@"Windows\System32\kernel32.dll", ProtectionReason.WindowsDirectory)]
    [InlineData(@"Windows\WinSxS\amd64_component\file.dll", ProtectionReason.WindowsDirectory)]
    [InlineData(@"Windows\Installer\product.msi", ProtectionReason.WindowsDirectory)]
    [InlineData(@"Windows\SoftwareDistribution\DataStore\DataStore.edb", ProtectionReason.WindowsDirectory)]
    [InlineData(@"Windows\Temp", ProtectionReason.CriticalFolder)]
    [InlineData(@"Windows\Temp\old.tmp", ProtectionReason.None)]
    [InlineData(@"Windows\SoftwareDistribution\Download\update.cab", ProtectionReason.None)]
    [InlineData(@"Windows\Prefetch\APP.EXE-12345678.pf", ProtectionReason.None)]
    [InlineData(@"Windows\MEMORY.DMP", ProtectionReason.None)]
    // Normalization tricks must not escape the Windows rules.
    [InlineData(@"Windows\Temp\..\System32\kernel32.dll", ProtectionReason.WindowsDirectory)]
    [InlineData(@"Windows/System32/kernel32.dll", ProtectionReason.WindowsDirectory)]
    [InlineData(@"Windows\System32.\kernel32.dll", ProtectionReason.WindowsDirectory)]
    [InlineData(@"Windows\System32\kernel32.dll   ", ProtectionReason.WindowsDirectory)]
    // Program Files: default deny; only cache/log folders' non-executable contents are cleanable.
    [InlineData(@"Program Files", ProtectionReason.CriticalFolder)]
    [InlineData(@"Program Files\Contoso", ProtectionReason.ProgramFilesApplication)]
    [InlineData(@"Program Files\Contoso\contoso.exe", ProtectionReason.ProgramFilesExecutable)]
    [InlineData(@"Program Files\Contoso\data\settings.dat", ProtectionReason.ProgramFilesApplication)]
    [InlineData(@"Program Files\Contoso\logs", ProtectionReason.CriticalFolder)]
    [InlineData(@"Program Files\Contoso\logs\today.log", ProtectionReason.None)]
    [InlineData(@"Program Files (x86)\Steam\appcache\httpcache\ab\cdef", ProtectionReason.None)]
    [InlineData(@"Program Files (x86)\Steam\appcache\httpcache\payload.dll", ProtectionReason.ProgramFilesExecutable)]
    [InlineData(@"Program Files\Common Files\Contoso\shared.dat", ProtectionReason.SystemComponent)]
    [InlineData(@"Program Files\WindowsApps\Package\resources.pri", ProtectionReason.SystemComponent)]
    [InlineData(@"Program Files\Windows Defender\MpCmdRun.log", ProtectionReason.SystemComponent)]
    // ProgramData
    [InlineData(@"ProgramData", ProtectionReason.CriticalFolder)]
    [InlineData(@"ProgramData\Package Cache\{0F2A6B54}\setup.exe", ProtectionReason.InstallerCache)]
    [InlineData(@"ProgramData\Microsoft\Crypto\RSA\machine-key", ProtectionReason.SystemProgramData)]
    [InlineData(@"ProgramData\Microsoft\Windows\WER\ReportArchive", ProtectionReason.SystemProgramData)]
    [InlineData(@"ProgramData\Microsoft\Windows\WER\ReportArchive\AppCrash_1\Report.wer", ProtectionReason.None)]
    [InlineData(@"ProgramData\NVIDIA Corporation\NV_Cache\shader.bin", ProtectionReason.None)]
    // Profiles: structural folders are never deleted as a whole; their contents are evaluated elsewhere.
    [InlineData(@"Users", ProtectionReason.CriticalFolder)]
    [InlineData(@"Users\me", ProtectionReason.CriticalFolder)]
    [InlineData(@"Users\someone-else", ProtectionReason.CriticalFolder)]
    [InlineData(@"Users\me\AppData", ProtectionReason.CriticalFolder)]
    [InlineData(@"Users\someone-else\AppData\Roaming", ProtectionReason.CriticalFolder)]
    [InlineData(@"Users\me\AppData\Local\Temp", ProtectionReason.CriticalFolder)]
    [InlineData(@"Users\me\AppData\Local\Temp\setup-123\install.log", ProtectionReason.None)]
    [InlineData(@"Users\me\Documents", ProtectionReason.CriticalFolder)]
    [InlineData(@"Users\me\Documents\report.docx", ProtectionReason.None)]
    // The Default profile is the template of every new user; All Users / Default User are its legacy aliases.
    [InlineData(@"Users\Default\Desktop", ProtectionReason.SystemProfile)]
    [InlineData(@"Users\Default\AppData\Local\Temp\x.tmp", ProtectionReason.SystemProfile)]
    [InlineData(@"Users\All Users\Microsoft\x", ProtectionReason.SystemProfile)]
    [InlineData(@"Users\Default User\NTUSER.DAT", ProtectionReason.SystemProfile)]
    [InlineData(@"Users\Defaults\notes.txt", ProtectionReason.None)]
    // NSF Cleaner's own data and executable.
    [InlineData(@"Users\me\AppData\Local\NSF Cleaner", ProtectionReason.ApplicationData)]
    [InlineData(@"Users\me\AppData\Local\NSF Cleaner\history\session.jsonl", ProtectionReason.ApplicationData)]
    [InlineData(@"Tools\NSFCleaner.exe", ProtectionReason.ApplicationData)]
    [InlineData(@"Tools", ProtectionReason.ApplicationData)]
    // Inputs a delete API could misinterpret.
    [InlineData(@"Users\me\AppData\Local\Temp\*.tmp", ProtectionReason.InvalidPath)]
    [InlineData(@"Users\me\AppData\Local\Temp\file.txt:hidden", ProtectionReason.InvalidPath)]
    [InlineData(@"Users\me\AppData\Local\Temp\CON", ProtectionReason.InvalidPath)]
    public void Evaluate_applies_the_level_4_rules(string relativePath, ProtectionReason expected)
    {
        var verdict = _guard.Evaluate(_system.At(relativePath));

        Assert.Equal(expected, verdict.Reason);
    }

    [Fact]
    public void A_folder_that_contains_protected_folders_is_protected()
    {
        Assert.True(_guard.Evaluate(_system.RootPath).IsProtected);
    }

    [Fact]
    public void Extended_length_prefix_does_not_bypass_protection()
    {
        var verdict = _guard.Evaluate(@"\\?\" + _system.At(@"Windows\System32\kernel32.dll"));

        Assert.Equal(ProtectionReason.WindowsDirectory, verdict.Reason);
    }

    [Fact]
    public void Volume_roots_and_volume_system_items_are_protected()
    {
        var root = Path.GetPathRoot(_system.RootPath)!;

        Assert.Equal(ProtectionReason.VolumeRoot, _guard.Evaluate(root).Reason);
        Assert.Equal(ProtectionReason.VolumeSystemArea, _guard.Evaluate(root + "System Volume Information").Reason);
        Assert.Equal(ProtectionReason.VolumeSystemArea, _guard.Evaluate(root + @"$Recycle.Bin\S-1-5-21\$RABC.txt").Reason);
        Assert.Equal(ProtectionReason.VolumeSystemArea, _guard.Evaluate(root + "pagefile.sys").Reason);
        Assert.Equal(ProtectionReason.VolumeSystemArea, _guard.Evaluate(root + @"Recovery\WindowsRE\winre.wim").Reason);
        Assert.Equal(ProtectionReason.VolumeSystemArea, _guard.Evaluate(root + @"Windows.old\Users").Reason);
    }

    [Theory]
    [InlineData(@"\\server\share\folder\file.txt", ProtectionReason.NetworkPath)]
    [InlineData(@"relative\file.txt", ProtectionReason.InvalidPath)]
    [InlineData(@"\\.\PhysicalDrive0", ProtectionReason.InvalidPath)]
    [InlineData("", ProtectionReason.InvalidPath)]
    public void Network_and_malformed_paths_are_protected(string path, ProtectionReason expected)
    {
        Assert.Equal(expected, _guard.Evaluate(path).Reason);
        Assert.Equal(expected, _guard.EvaluateForDeletion(path, Ct).Reason);
    }

    [Fact]
    public void EvaluateForDeletion_allows_ordinary_temp_content_and_returns_its_canonical_path()
    {
        var file = _system.CreateFile(@"Users\me\AppData\Local\Temp\job\a.tmp");

        var verdict = _guard.EvaluateForDeletion(file.Replace('\\', '/'), Ct);

        Assert.False(verdict.IsProtected);
        Assert.Equal(file, verdict.CanonicalPath, ignoreCase: true);
        Assert.False(_guard.EvaluateForDeletion(Path.GetDirectoryName(file)!, Ct).IsProtected);
    }

    [Fact]
    public void EvaluateForDeletion_allows_items_that_do_not_exist()
    {
        var missing = _system.At(@"Users\me\AppData\Local\Temp\gone\missing.tmp");

        Assert.False(_guard.EvaluateForDeletion(missing, Ct).IsProtected);
    }

    [Fact]
    public void EvaluateForDeletion_expands_8dot3_short_names()
    {
        var exe = _system.CreateFile(@"Program Files\Contoso Application Suite\contoso.exe");
        var shortPath = ShortPath.Get(exe);
        Assert.SkipUnless(ShortPath.HasShortSegments(shortPath), "8.3 name generation is disabled on this volume.");

        // Path.GetFullPath already expands short names of existing items, so even the fast check sees through it...
        Assert.Equal(ProtectionReason.ProgramFilesExecutable, _guard.Evaluate(shortPath!).Reason);

        // ...and the deletion check expands them explicitly as well, returning the long canonical path.
        var verdict = _guard.EvaluateForDeletion(shortPath!, Ct);
        Assert.Equal(ProtectionReason.ProgramFilesExecutable, verdict.Reason);
        Assert.Equal(exe, verdict.CanonicalPath, ignoreCase: true);
    }

    [Fact]
    public void EvaluateForDeletion_follows_junctions_into_protected_folders()
    {
        var kernel = _system.CreateFile(@"Windows\System32\kernel32.dll");
        var job = _system.CreateDirectory(@"Users\me\AppData\Local\Temp\job");
        var link = Path.Join(job, "innocent-looking");
        Junction.Create(link, _system.At(@"Windows\System32"));
        var throughLink = Path.Join(link, "kernel32.dll");

        // Lexically harmless...
        Assert.False(_guard.Evaluate(throughLink).IsProtected);

        // ...but the deletion check sees where it really points.
        var verdict = _guard.EvaluateForDeletion(throughLink, Ct);
        Assert.Equal(ProtectionReason.ProtectedLinkTarget, verdict.Reason);
        Assert.Equal(kernel, verdict.RelatedPath, ignoreCase: true);

        Assert.Equal(ProtectionReason.ProtectedLinkTarget, _guard.EvaluateForDeletion(link, Ct).Reason);

        var folder = _guard.EvaluateForDeletion(job, Ct);
        Assert.Equal(ProtectionReason.ContainsProtectedItem, folder.Reason);
        Assert.Equal(link, folder.RelatedPath, ignoreCase: true);
    }

    [Fact]
    public void EvaluateForDeletion_follows_junctions_into_the_real_windows_directory()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var job = _system.CreateDirectory(@"Users\me\AppData\Local\Temp\job");
        var link = Path.Join(job, "win");
        Junction.Create(link, windows);

        var verdict = _guard.EvaluateForDeletion(Path.Join(link, @"System32\kernel32.dll"), Ct);

        Assert.Equal(ProtectionReason.ProtectedLinkTarget, verdict.Reason);
    }

    [Fact]
    public void EvaluateForDeletion_allows_junctions_to_unprotected_targets()
    {
        var target = _system.CreateDirectory(@"Users\me\AppData\Local\Temp\real-data");
        _system.CreateDirectory(@"Users\me\AppData\Local\Temp\job");
        var link = _system.At(@"Users\me\AppData\Local\Temp\job\link");
        Junction.Create(link, target);

        Assert.False(_guard.EvaluateForDeletion(link, Ct).IsProtected);
        Assert.False(_guard.EvaluateForDeletion(_system.At(@"Users\me\AppData\Local\Temp\job"), Ct).IsProtected);
    }

    [Fact]
    public void EvaluateForDeletion_refuses_cache_folders_that_contain_executables()
    {
        _system.CreateFile(@"Program Files\Contoso\cache\sub\data.bin");
        var folder = _system.At(@"Program Files\Contoso\cache\sub");
        Assert.False(_guard.EvaluateForDeletion(folder, Ct).IsProtected);

        _system.CreateFile(@"Program Files\Contoso\cache\sub\deeper\payload.dll");
        var verdict = _guard.EvaluateForDeletion(folder, Ct);

        Assert.Equal(ProtectionReason.ContainsProtectedItem, verdict.Reason);
        Assert.EndsWith("payload.dll", verdict.RelatedPath);
    }
}
