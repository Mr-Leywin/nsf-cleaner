using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiscCleaner.Core.Interop;

/// <summary>Win32 functions that .NET does not expose directly.</summary>
internal static class NativeMethods
{
    internal const uint FileReadAttributes = 0x0080;
    internal const uint FileShareAll = 0x1 | 0x2 | 0x4; // READ | WRITE | DELETE
    internal const uint OpenExisting = 3;
    internal const uint FileFlagBackupSemantics = 0x0200_0000; // required to open directories

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    /// <summary>Returns the final path of an open handle, with every junction and symlink resolved.</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        [Out] char[] lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    /// <summary>Expands 8.3 short names (e.g. <c>PROGRA~1</c>) into long names.</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern uint GetLongPathNameW(
        string lpszShortPath,
        [Out] char[] lpszLongPath,
        uint cchBuffer);

    [DllImport("shell32.dll", ExactSpelling = true)]
    internal static extern int SHGetKnownFolderPath(
        in Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);
}
