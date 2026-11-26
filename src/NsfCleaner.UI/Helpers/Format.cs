using System.Globalization;

namespace NsfCleaner.UI.Helpers;

/// <summary>Turkish number, size, date and duration formatting for the UI.</summary>
public static class Format
{
    public static CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    /// <summary>"0 B", "512 KB", "3,09 GB", "15,4 GB", "196 GB" (binary units, as Explorer shows them).</summary>
    public static string Bytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{Math.Max(0, bytes).ToString(Culture)} B";
        }

        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var pattern = value < 10 ? "0.##" : value < 100 ? "0.#" : "0";
        return $"{value.ToString(pattern, Culture)} {Units[unit]}";
    }

    /// <summary>"1.234.567".</summary>
    public static string Count(long value) => value.ToString("N0", Culture);

    /// <summary>"1 dosya", "1.234 dosya".</summary>
    public static string Count(long value, string noun) => $"{Count(value)} {noun}";

    /// <summary>"bugün", "dün", "5 gün önce", "3 hafta önce", "4 ay önce", "2 yıl önce".</summary>
    public static string Age(DateTime? utc, DateTime nowUtc)
    {
        if (utc is not { } time || time == default)
        {
            return string.Empty;
        }

        var days = (nowUtc - time).TotalDays;
        return days switch
        {
            < 1 => "bugün",
            < 2 => "dün",
            < 14 => $"{(int)days} gün önce",
            < 60 => $"{(int)(days / 7)} hafta önce",
            < 365 => $"{(int)(days / 30)} ay önce",
            _ => $"{(int)(days / 365)} yıl önce",
        };
    }

    /// <summary>Local date and time, e.g. "26.11.2026 14:05".</summary>
    public static string DateTime(DateTime? utc) =>
        utc is { } time && time != default ? time.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Culture) : "—";

    /// <summary>"0,4 sn", "15 sn", "2 dk 05 sn", "1 sa 03 dk".</summary>
    public static string Duration(TimeSpan duration) => duration.TotalSeconds switch
    {
        < 1 => $"{duration.TotalSeconds.ToString("0.0", Culture)} sn",
        < 60 => $"{(int)duration.TotalSeconds} sn",
        < 3600 => $"{(int)duration.TotalMinutes} dk {duration.Seconds:00} sn",
        _ => $"{(int)duration.TotalHours} sa {duration.Minutes:00} dk",
    };

    /// <summary>
    /// Case-insensitive search for paths and Turkish text: "windows" finds "WINDOWS" (invariant
    /// rules) and "ılık" finds "ILIK" (Turkish rules).
    /// </summary>
    public static bool Contains(string text, string query)
    {
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, query, options) >= 0
            || Culture.CompareInfo.IndexOf(text, query, options) >= 0;
    }
}
