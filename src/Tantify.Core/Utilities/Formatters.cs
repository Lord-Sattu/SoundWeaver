using System.Text.RegularExpressions;

namespace Tantify.Core.Utilities;

public static partial class Formatters
{
    public static string FormatDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return "0:00";
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:D2}:{duration.Seconds:D2}"
            : $"{duration.Minutes}:{duration.Seconds:D2}";
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB"];
        double size = bytes;
        var idx = 0;
        while (size >= 1024 && idx < units.Length - 1)
        {
            size /= 1024;
            idx++;
        }
        return idx == 0 ? $"{size:F0} {units[idx]}" : $"{size:F1} {units[idx]}";
    }

    public static string SanitizeFilename(string input)
    {
        var cleaned = InvalidFilenameCharsRegex().Replace(input, "_");
        cleaned = MultiWhitespaceRegex().Replace(cleaned, " ").Trim();
        if (string.IsNullOrEmpty(cleaned)) return "tantify_track";
        return cleaned.Length > 100 ? cleaned[..100] : cleaned;
    }

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1F]")]
    private static partial Regex InvalidFilenameCharsRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();
}
