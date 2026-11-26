namespace NsfCleaner.Core.Protection;

/// <summary>Why the protection guard refuses a path. <see cref="None"/> means "not protected".</summary>
public enum ProtectionReason
{
    None = 0,

    /// <summary>Wildcards, alternate data streams, device paths, relative paths...</summary>
    InvalidPath,

    /// <summary>Network shares and mapped network drives are never touched.</summary>
    NetworkPath,

    /// <summary>The path exists but where it really points could not be verified.</summary>
    UnresolvablePath,

    /// <summary>The root of a drive or share.</summary>
    VolumeRoot,

    /// <summary>Volume-level system items: System Volume Information, $Recycle.Bin, pagefile.sys, Boot, Recovery...</summary>
    VolumeSystemArea,

    /// <summary>Inside a Windows installation, outside its few cleanable sub-folders.</summary>
    WindowsDirectory,

    /// <summary>Windows components under Program Files (WindowsApps, Common Files...).</summary>
    SystemComponent,

    /// <summary>A folder that must never be deleted as a whole (user profile, AppData, Temp itself...), or one of its ancestors.</summary>
    CriticalFolder,

    /// <summary>An application's install folder or its non-cache content under Program Files.</summary>
    ProgramFilesApplication,

    /// <summary>An executable or library under Program Files.</summary>
    ProgramFilesExecutable,

    /// <summary>Installer caches needed to repair or uninstall software.</summary>
    InstallerCache,

    /// <summary>Windows data under ProgramData\Microsoft.</summary>
    SystemProgramData,

    /// <summary>NSF Cleaner's own data or executable.</summary>
    ApplicationData,

    /// <summary>A junction or symbolic link that resolves into a protected location.</summary>
    ProtectedLinkTarget,

    /// <summary>A folder that contains a protected item.</summary>
    ContainsProtectedItem,

    /// <summary>The Default profile template (copied to every new user) and its legacy aliases.</summary>
    SystemProfile,
}

/// <param name="Reason">Why the path is protected, or <see cref="ProtectionReason.None"/>.</param>
/// <param name="CanonicalPath">
/// The canonical path that was evaluated. A cleaner must act on exactly this path,
/// never on the original input string.
/// </param>
/// <param name="RelatedPath">For links the resolved target; for folders the protected item found inside.</param>
public sealed record ProtectionVerdict(ProtectionReason Reason, string? CanonicalPath, string? RelatedPath = null)
{
    public bool IsProtected => Reason != ProtectionReason.None;

    public static ProtectionVerdict Allowed(string canonicalPath) => new(ProtectionReason.None, canonicalPath);
}
