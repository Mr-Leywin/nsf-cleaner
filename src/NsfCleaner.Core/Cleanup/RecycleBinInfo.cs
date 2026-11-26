using System.Runtime.InteropServices;

namespace NsfCleaner.Core.Cleanup;

/// <summary>Size and item count of a volume's Recycle Bin.</summary>
public interface IRecycleBinInfo
{
    /// <returns><c>null</c> when the volume has no Recycle Bin or it cannot be queried.</returns>
    (long Size, long Items)? Query(string volumeRoot);
}

/// <summary>Asks the Windows shell (read-only); the Recycle Bin folders themselves are never touched.</summary>
public sealed class ShellRecycleBinInfo : IRecycleBinInfo
{
    public (long Size, long Items)? Query(string volumeRoot)
    {
        var info = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
        return SHQueryRecycleBinW(volumeRoot, ref info) == 0 ? (info.TotalSize, info.Items) : null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHQueryRecycleBinW(string pszRootPath, ref ShQueryRbInfo pSHQueryRBInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public int Size;
        public long TotalSize;
        public long Items;
    }
}
