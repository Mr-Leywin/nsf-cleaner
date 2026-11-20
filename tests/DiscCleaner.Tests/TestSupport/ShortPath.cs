using System.Runtime.InteropServices;

namespace DiscCleaner.Tests.TestSupport;

/// <summary>Produces 8.3 short names, to prove they cannot be used to sneak past protection.</summary>
internal static class ShortPath
{
    /// <summary>The short form of an existing path, or <c>null</c> when unavailable.</summary>
    public static string? Get(string longPath)
    {
        var buffer = new char[1024];
        var length = GetShortPathNameW(longPath, buffer, (uint)buffer.Length);
        return length == 0 || length >= buffer.Length ? null : new string(buffer, 0, (int)length);
    }

    /// <summary>True when the volume generated at least one 8.3 name for this path.</summary>
    public static bool HasShortSegments(string? path) => path is not null && path.Contains('~');

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetShortPathNameW(string lpszLongPath, [Out] char[] lpszShortPath, uint cchBuffer);
}
