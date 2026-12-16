using System.Text;
using System.Text.RegularExpressions;

namespace GuardianEye.Lens.Health.Services;

/// <summary>A provider as the matcher sees it: enough to suggest it and let the caller confirm it.</summary>
/// <param name="Id">The provider's stable id.</param>
/// <param name="Name">The provider's display name.</param>
/// <param name="Kind">The provider's kind, when known.</param>
public sealed record ProviderCandidate(Guid Id, string Name, string? Kind);

/// <summary>
/// Pure name matching for providers: a forgiving comparison that ignores case, spacing and punctuation, a ranked list of close
/// names for a near miss, and a test for the machine-made names that tests leave behind.
/// </summary>
public static partial class ProviderNameMatcher
{
    /// <summary>The lowest score a name needs to be offered as a close match.</summary>
    public const double SuggestionThreshold = 0.4;

    /// <summary>The most close matches offered at once.</summary>
    public const int MaxSuggestions = 5;

    /// <summary>The kind that marks an entry as made by a test or a demonstration, so default listings hide it.</summary>
    public const string TestKind = "test";

    // Names that tests and fixtures generate: a short prefix and eight hex characters ("Epic-1a2b3c4d", "Prov-1a2b3c4d", "CcdaProv-1a2b3c4d") or ten ("Provider-1a2b3c4d5e"), or
    // "Synthetic" followed by words and a 32-digit hex or dashed GUID suffix.
    [GeneratedRegex(
        @"\A(?:(?:Epic|Provider|Prov)-[0-9a-f]{8}|(?:Provider|Prov)-[0-9a-f]{10}|CcdaProv-[0-9a-f]{8})\z",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex ShortGenerated();

    [GeneratedRegex(
        @"\ASynthetic\b.*[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\z|\ASynthetic\b.*\b[0-9a-f]{32}\z",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex SyntheticGenerated();

    /// <summary>Lower-cases a name and drops everything except letters and digits, so "Axess Pointe, Inc." equals "axesspointeinc".</summary>
    /// <param name="value">The name to normalize.</param>
    /// <returns>The normalized text, empty when there is nothing to compare.</returns>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
            if (char.IsLetterOrDigit(c))
                builder.Append(char.ToLowerInvariant(c));
        return builder.ToString();
    }

    /// <summary>
    /// True when a provider looks like one a test or demonstration created rather than a real health system: its kind is "test", or it has
    /// no kind and a machine-made name. Giving a real provider any kind keeps it out of this rule.
    /// </summary>
    /// <param name="name">The provider's name.</param>
    /// <param name="kind">The provider's kind, when set.</param>
    /// <returns>True for a machine-made or explicitly test-kind entry.</returns>
    public static bool IsTestEntry(string name, string? kind) =>
        string.Equals(kind?.Trim(), TestKind, StringComparison.OrdinalIgnoreCase)
        || (
            string.IsNullOrWhiteSpace(kind)
            && (ShortGenerated().IsMatch(name.Trim()) || SyntheticGenerated().IsMatch(name.Trim()))
        );

    /// <summary>
    /// Ranks the candidates closest to a name the caller typed. A name that contains, or is contained in, a candidate scores highest;
    /// otherwise the score comes from how many three-letter runs the two names share, so a misspelling such as "AxxessPoint" still finds
    /// "Axess Pointe Community Health Inc.".
    /// </summary>
    /// <param name="query">What the caller typed.</param>
    /// <param name="candidates">The providers to choose from.</param>
    /// <returns>Up to <see cref="MaxSuggestions">MaxSuggestions</see> candidates, best first; empty when nothing is close.</returns>
    public static IReadOnlyList<ProviderCandidate> Suggest(
        string? query,
        IEnumerable<ProviderCandidate> candidates
    )
    {
        var wanted = Normalize(query);
        if (wanted.Length < 3)
            return [];
        var wantedGrams = Trigrams(wanted);
        return
        [
            .. candidates
                .Select(c => (Candidate: c, Score: Score(wanted, wantedGrams, Normalize(c.Name))))
                .Where(x => x.Score >= SuggestionThreshold)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Candidate.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MaxSuggestions)
                .Select(x => x.Candidate),
        ];
    }

    private static double Score(string wanted, HashSet<string> wantedGrams, string other)
    {
        if (other.Length == 0)
            return 0;
        if (
            other.Contains(wanted, StringComparison.Ordinal)
            || wanted.Contains(other, StringComparison.Ordinal)
        )
            return 1;
        var otherGrams = Trigrams(other);
        if (otherGrams.Count == 0 || wantedGrams.Count == 0)
            return 0;
        var shared = wantedGrams.Count(otherGrams.Contains);
        var containment = (double)shared / wantedGrams.Count;
        var dice = 2.0 * shared / (wantedGrams.Count + otherGrams.Count);
        return containment * 0.7 + dice * 0.3;
    }

    private static HashSet<string> Trigrams(string value)
    {
        var grams = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 3 <= value.Length; i++)
            grams.Add(value.Substring(i, 3));
        return grams;
    }
}
