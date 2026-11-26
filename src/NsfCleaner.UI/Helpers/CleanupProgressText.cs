using System.IO;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Deletion;

namespace NsfCleaner.UI.Helpers;

/// <summary>The words of the cleanup progress dialog.</summary>
public static class CleanupProgressText
{
    /// <summary>"C: Geri Dönüşüm Kutusu boşaltılıyor", "Kalıcı olarak siliniyor: Cache"...</summary>
    public static string Activity(CleanupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (progress.Item is not { } item || progress.CurrentItem is null)
        {
            return "Tamamlanıyor…";
        }

        if (item.Kind == CandidateKind.RecycleBin)
        {
            return progress.Method == DeletionMethod.None
                ? $"{DriveName(item.Path)} Geri Dönüşüm Kutusu denetleniyor"
                : $"{DriveName(item.Path)} Geri Dönüşüm Kutusu boşaltılıyor";
        }

        var name = Name(item);
        return progress.Method switch
        {
            DeletionMethod.Permanent => $"Kalıcı olarak siliniyor: {name}",
            DeletionMethod.RecycleBin => $"Geri Dönüşüm Kutusuna taşınıyor: {name}",
            _ => $"Denetleniyor: {name}",
        };
    }

    /// <summary>The path line under the activity; none for a Recycle Bin ("C:\" reads like the whole drive).</summary>
    public static string? Location(CleanupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return progress.Item is { Kind: not CandidateKind.RecycleBin } ? progress.CurrentItem : null;
    }

    /// <summary>What was removed inside the current item: "12.345 dosya · 3,2 GB / 10,4 GB".</summary>
    public static string? ItemDetail(CleanupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (progress.CurrentItem is null || progress.Item is null)
        {
            return null;
        }

        if (progress.ItemFiles == 0 && progress.ItemBytes == 0)
        {
            return progress.Item.Kind == CandidateKind.RecycleBin && progress.ItemTotalBytes is > 0 && progress.Method != DeletionMethod.None
                ? $"{Format.Bytes(progress.ItemTotalBytes.Value)} silinecek"
                : null;
        }

        var verb = progress.Method == DeletionMethod.RecycleBin ? "taşındı" : "silindi";
        var amount = progress.ItemTotalBytes is { } total and > 0
            ? $"{Format.Bytes(progress.ItemBytes)} / {Format.Bytes(total)}"
            : Format.Bytes(progress.ItemBytes);
        return $"Bu öğede {Format.Count(progress.ItemFiles, "dosya")} {verb} · {amount}";
    }

    /// <summary>The run as a whole: "3 / 45 öğe · 1,2 GB".</summary>
    public static string Overall(CleanupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return $"{Format.Count(progress.ItemsDone)} / {Format.Count(progress.ItemsTotal)} öğe · {Format.Bytes(progress.Bytes + progress.ItemBytes)}";
    }

    /// <summary>"C:" for "C:\".</summary>
    public static string DriveName(string root) =>
        (Path.GetPathRoot(root) ?? root).TrimEnd('\\') is { Length: > 0 } drive ? drive : root;

    private static string Name(CleanupCandidate item) => item.Kind switch
    {
        CandidateKind.File or CandidateKind.Folder when Path.GetFileName(item.Path.TrimEnd('\\')) is { Length: > 0 } name => name,
        _ => item.Title,
    };
}
