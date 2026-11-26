using CommunityToolkit.Mvvm.ComponentModel;
using NsfCleaner.Core.Drives;
using NsfCleaner.UI.Helpers;

namespace NsfCleaner.UI.ViewModels;

/// <summary>A disk on the dashboard: how full it is, what it is, whether to scan it.</summary>
public sealed partial class DriveCardViewModel(DriveDescriptor drive, Action selectionChanged) : ObservableObject
{
    public DriveDescriptor Drive { get; } = drive;

    public string Root => Drive.Root;

    public string Letter => Drive.Root.TrimEnd('\\');

    public string DisplayName => string.IsNullOrWhiteSpace(Drive.Label)
        ? $"{(Drive.DriveType == System.IO.DriveType.Removable ? "Çıkarılabilir Disk" : "Yerel Disk")} ({Letter})"
        : $"{Drive.Label} ({Letter})";

    public string MediaText
    {
        get
        {
            var media = Drive.MediaKind switch
            {
                StorageMediaKind.Ssd => "SSD",
                StorageMediaKind.Hdd => "HDD",
                _ => null,
            };
            var bus = Drive.BusKind switch
            {
                StorageBusKind.Nvme => "NVMe",
                StorageBusKind.Usb => "USB",
                StorageBusKind.Sata or StorageBusKind.Ata => "SATA",
                StorageBusKind.Virtual => "Sanal",
                StorageBusKind.SdCard => "SD kart",
                _ => null,
            };
            return string.Join(" ", new[] { bus, media }.Where(p => p is not null)) is { Length: > 0 } text ? text : "Disk";
        }
    }

    public string? Model => Drive.Model;

    /// <summary>"NVMe SSD · Samsung SSD 980 PRO 1TB".</summary>
    public string MediaLine => string.IsNullOrWhiteSpace(Model) ? MediaText : $"{MediaText} · {Model}";

    public bool IsSystemDrive => Drive.IsSystemDrive;

    public bool IsRemovable => Drive.DriveType == System.IO.DriveType.Removable;

    public double UsedFraction => Drive.TotalBytes <= 0 ? 0 : (double)Drive.UsedBytes / Drive.TotalBytes;

    public double UsedPercent => UsedFraction * 100;

    /// <summary>0 normal, 1 getting full (≥ 80%), 2 nearly full (≥ 90%).</summary>
    public int FullnessLevel => UsedFraction >= 0.9 ? 2 : UsedFraction >= 0.8 ? 1 : 0;

    public string UsageText => $"{Format.Bytes(Drive.FreeBytes)} boş · toplam {Format.Bytes(Drive.TotalBytes)}";

    public string UsedText => $"%{(int)Math.Round(UsedPercent)} dolu";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecycleBinText), nameof(HasRecycleBinItems))]
    public partial long RecycleBinBytes { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecycleBinText), nameof(HasRecycleBinItems))]
    public partial long RecycleBinItems { get; set; }

    public bool HasRecycleBinItems => RecycleBinItems > 0;

    public string RecycleBinText => RecycleBinItems > 0
        ? $"Geri Dönüşüm Kutusu: {Format.Bytes(RecycleBinBytes)}"
        : "Geri Dönüşüm Kutusu boş";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value) => selectionChanged();

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{DisplayName}, {UsedText}, {UsageText}";
}
