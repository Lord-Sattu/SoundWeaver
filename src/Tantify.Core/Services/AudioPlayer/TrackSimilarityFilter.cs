using System.Text.RegularExpressions;
using Tantify.Core.Models;

namespace Tantify.Core.Services.AudioPlayer;

/// <summary>
/// Detects title and audio variations of the same song (remixes, slowed/reverb, official audio,
/// live versions, covers, acoustic edits) to prevent repetitive autoplay loops.
/// </summary>
public static partial class TrackSimilarityFilter
{
    [GeneratedRegex(@"\s*[\(\[\{].*?[\)\]\}]", RegexOptions.Compiled)]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"[^a-z0-9\s]", RegexOptions.Compiled)]
    private static partial Regex SpecialCharsRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex MultipleSpacesRegex();

    /// <summary>
    /// Normalizes a track title by stripping bracketed modifiers (e.g. [Official Video], (Remix)),
    /// trailing dashes, punctuation, and extraneous spaces.
    /// </summary>
    public static string NormalizeTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;

        var clean = BracketRegex().Replace(title.ToLowerInvariant(), " ");
        var dashIdx = clean.IndexOf('-');
        if (dashIdx > 0)
        {
            clean = clean[..dashIdx];
        }

        clean = SpecialCharsRegex().Replace(clean, " ");
        clean = MultipleSpacesRegex().Replace(clean, " ").Trim();
        return clean;
    }

    /// <summary>
    /// Returns true if the candidate track represents essentially the same underlying song
    /// (e.g. remix, video version, live performance, or duplicate).
    /// </summary>
    public static bool IsSameSong(TantifyTrack seed, TantifyTrack candidate)
    {
        if (string.Equals(seed.Id, candidate.Id, StringComparison.OrdinalIgnoreCase)) return true;

        var seedNorm = NormalizeTitle(seed.Title);
        var candNorm = NormalizeTitle(candidate.Title);

        if (string.IsNullOrWhiteSpace(seedNorm) || string.IsNullOrWhiteSpace(candNorm))
        {
            return string.Equals(seed.Title.Trim(), candidate.Title.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // 1. Exact match of normalized titles
        if (string.Equals(seedNorm, candNorm, StringComparison.OrdinalIgnoreCase)) return true;

        // 2. Substring match: if one normalized core title is contained in the other
        if (seedNorm.Length >= 4 && candNorm.Contains(seedNorm, StringComparison.OrdinalIgnoreCase)) return true;
        if (candNorm.Length >= 4 && seedNorm.Contains(candNorm, StringComparison.OrdinalIgnoreCase)) return true;

        // 3. Significant word overlap check
        var seedWords = seedNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 2)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candWords = candNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 2)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (seedWords.Count > 0 && candWords.Count > 0)
        {
            var matchCount = seedWords.Count(candWords.Contains);
            var minWords = Math.Min(seedWords.Count, candWords.Count);
            if (minWords > 0 && (double)matchCount / minWords >= 0.75)
            {
                return true;
            }
        }

        return false;
    }
}
