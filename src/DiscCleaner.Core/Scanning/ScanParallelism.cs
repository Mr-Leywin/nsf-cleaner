using DiscCleaner.Core.Drives;

namespace DiscCleaner.Core.Scanning;

/// <summary>How many folders to read at once on one volume.</summary>
public static class ScanParallelism
{
    /// <summary>
    /// SSDs serve many small requests in parallel; on a spinning disk extra threads only add
    /// head movement, so two keep the queue full without thrashing.
    /// </summary>
    public static int ForMedia(StorageMediaKind media) => media switch
    {
        StorageMediaKind.Ssd => Math.Clamp(Environment.ProcessorCount, 4, 12),
        StorageMediaKind.Hdd => 2,
        _ => 3,
    };
}
