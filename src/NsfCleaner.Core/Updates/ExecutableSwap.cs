namespace NsfCleaner.Core.Updates;

/// <summary>
/// Puts a verified new exe in place of the running one. Windows lets a running exe be renamed but
/// not deleted, so the old file steps aside as "NSFCleaner.exe.old" and is removed by the next start.
/// Every step that can fail happens before the running exe is touched, and a failure after it puts
/// the old file back: the app is never left without an exe.
/// </summary>
public static class ExecutableSwap
{
    private const string NewSuffix = ".new";
    private const string OldSuffix = ".old";

    /// <summary>Whether files can be created next to <paramref name="currentExe"/> (not so under Program Files without admin rights).</summary>
    public static bool CanReplace(string currentExe, out string? problem)
    {
        problem = null;
        var folder = Path.GetDirectoryName(Path.GetFullPath(currentExe));
        if (folder is null || !File.Exists(currentExe))
        {
            problem = "Uygulama dosyası bulunamadı.";
            return false;
        }

        var probe = Path.Combine(folder, $".nsfcleaner-write-test-{Guid.NewGuid():N}");
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"Uygulamanın bulunduğu klasöre yazılamıyor ({folder}).";
            return false;
        }
    }

    /// <summary>Replaces <paramref name="currentExe"/> with a copy of <paramref name="newExe"/>; returns where the old file went.</summary>
    public static string Replace(string currentExe, string newExe)
    {
        currentExe = Path.GetFullPath(currentExe);
        var staged = currentExe + NewSuffix;

        // 1. Copy next to the app (may cross drives; the running exe is untouched if this fails).
        File.Copy(newExe, staged, overwrite: true);
        if (new FileInfo(staged).Length != new FileInfo(newExe).Length)
        {
            TryDelete(staged);
            throw new IOException("Yeni dosya uygulama klasörüne eksiksiz kopyalanamadı.");
        }

        // 2. Step the running exe aside (a leftover .old from an earlier update may still be locked).
        var old = FreeOldName(currentExe);
        try
        {
            File.Move(currentExe, old);
        }
        catch
        {
            TryDelete(staged);
            throw;
        }

        // 3. Same folder, so this is a rename, not a copy.
        try
        {
            File.Move(staged, currentExe);
        }
        catch
        {
            File.Move(old, currentExe); // put the working exe back
            TryDelete(staged);
            throw;
        }

        return old;
    }

    /// <summary>Deletes "NSFCleaner.exe.old*" files left by an update; those still locked stay for next time.</summary>
    public static int CleanUpLeftovers(string currentExe)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(currentExe));
        if (folder is null || !Directory.Exists(folder))
        {
            return 0;
        }

        var name = Path.GetFileName(currentExe);
        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(folder, name + OldSuffix + "*")
                     .Concat(Directory.EnumerateFiles(folder, name + NewSuffix)))
        {
            if (TryDelete(file))
            {
                removed++;
            }
        }

        return removed;
    }

    private static string FreeOldName(string currentExe)
    {
        var candidate = currentExe + OldSuffix;
        for (var i = 1; File.Exists(candidate) && !TryDelete(candidate); i++)
        {
            candidate = $"{currentExe}{OldSuffix}{i}";
        }

        return candidate;
    }

    private static bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
