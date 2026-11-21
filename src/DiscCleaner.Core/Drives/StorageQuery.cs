using System.Runtime.InteropServices;
using System.Text;
using DiscCleaner.Core.Interop;
using DiscCleaner.Core.Paths;

namespace DiscCleaner.Core.Drives;

internal readonly record struct StorageInfo(StorageMediaKind Media, StorageBusKind Bus, string? Model);

/// <summary>
/// Asks the storage stack about the disk behind a volume: whether it incurs a seek
/// penalty (rotating media) and how it is attached. Works without administrator rights;
/// anything that cannot be determined is reported as unknown.
/// </summary>
internal static class StorageQuery
{
    private static readonly HashSet<string> GenericVendors = new(StringComparer.OrdinalIgnoreCase) { "ATA", "NVMe", "SCSI", "USB" };

    public static StorageInfo Query(string volumeRoot)
    {
        if (!PathNormalizer.IsDriveAbsolute(volumeRoot))
        {
            return default;
        }

        using var handle = NativeMethods.CreateFileW(
            $@"\\.\{volumeRoot[0]}:",
            0, // no data access: device queries only
            NativeMethods.FileShareReadWrite,
            IntPtr.Zero,
            NativeMethods.OpenExisting,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            return default;
        }

        var (bus, model) = QueryDevice(handle);
        var media = QuerySeekPenalty(handle) switch
        {
            true => StorageMediaKind.Hdd,
            false => StorageMediaKind.Ssd,
            null => bus == StorageBusKind.Nvme ? StorageMediaKind.Ssd : StorageMediaKind.Unknown,
        };

        return new StorageInfo(media, bus, model);
    }

    private static bool? QuerySeekPenalty(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        var query = new NativeMethods.StoragePropertyQuery
        {
            PropertyId = NativeMethods.StorageDeviceSeekPenaltyProperty,
            QueryType = NativeMethods.PropertyStandardQuery,
        };

        var ok = NativeMethods.DeviceIoControl(
            handle,
            NativeMethods.IoctlStorageQueryProperty,
            ref query,
            Marshal.SizeOf<NativeMethods.StoragePropertyQuery>(),
            out NativeMethods.DeviceSeekPenaltyDescriptor descriptor,
            Marshal.SizeOf<NativeMethods.DeviceSeekPenaltyDescriptor>(),
            out var returned,
            IntPtr.Zero);

        return ok && returned > 8 ? descriptor.IncursSeekPenalty : null;
    }

    private static (StorageBusKind Bus, string? Model) QueryDevice(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        var query = new NativeMethods.StoragePropertyQuery
        {
            PropertyId = NativeMethods.StorageDeviceProperty,
            QueryType = NativeMethods.PropertyStandardQuery,
        };

        var buffer = new byte[1024];
        var ok = NativeMethods.DeviceIoControl(
            handle,
            NativeMethods.IoctlStorageQueryProperty,
            ref query,
            Marshal.SizeOf<NativeMethods.StoragePropertyQuery>(),
            buffer,
            buffer.Length,
            out var returned,
            IntPtr.Zero);

        // STORAGE_DEVICE_DESCRIPTOR: VendorIdOffset @12, ProductIdOffset @16, BusType @28.
        if (!ok || returned < 32)
        {
            return (StorageBusKind.Unknown, null);
        }

        var bus = MapBus(BitConverter.ToInt32(buffer, 28));
        var vendor = ReadAnsiString(buffer, BitConverter.ToInt32(buffer, 12), returned);
        var product = ReadAnsiString(buffer, BitConverter.ToInt32(buffer, 16), returned);

        var model = product;
        if (!string.IsNullOrEmpty(vendor) && !GenericVendors.Contains(vendor)
            && (product is null || !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)))
        {
            model = string.IsNullOrEmpty(product) ? vendor : $"{vendor} {product}";
        }

        return (bus, string.IsNullOrWhiteSpace(model) ? null : model);
    }

    private static string? ReadAnsiString(byte[] buffer, int offset, int length)
    {
        if (offset <= 0 || offset >= length)
        {
            return null;
        }

        var end = Array.IndexOf(buffer, (byte)0, offset, length - offset);
        var text = Encoding.ASCII.GetString(buffer, offset, (end < 0 ? length : end) - offset).Trim();
        return text.Length == 0 ? null : text;
    }

    private static StorageBusKind MapBus(int busType) => busType switch
    {
        0 => StorageBusKind.Unknown,
        1 => StorageBusKind.Scsi,
        3 => StorageBusKind.Ata,
        7 => StorageBusKind.Usb,
        8 => StorageBusKind.Raid,
        10 => StorageBusKind.Sas,
        11 => StorageBusKind.Sata,
        12 or 13 => StorageBusKind.SdCard,
        14 or 15 => StorageBusKind.Virtual,
        16 => StorageBusKind.StorageSpaces,
        17 => StorageBusKind.Nvme,
        _ => StorageBusKind.Other,
    };
}
