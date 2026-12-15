using System.Globalization;
using System.Text.RegularExpressions;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>How well a date found in a document could be read.</summary>
internal enum DateReading
{
    /// <summary>Exactly one calendar date.</summary>
    Valid,

    /// <summary>Two different dates are equally plausible (03/04/2026 is March 4 or April 3).</summary>
    Ambiguous,

    /// <summary>Not a real calendar date, or a two-digit year that cannot be trusted.</summary>
    Malformed,
}

/// <summary>The result of reading one date.</summary>
/// <param name="Reading">Whether the date was read, is ambiguous or is malformed.</param>
/// <param name="Date">The date when <see cref="Reading">Reading</see> is valid, or the month-first reading when ambiguous.</param>
/// <param name="Alternate">The day-first reading when ambiguous.</param>
/// <param name="Text">The date as written in the document.</param>
internal sealed record DateParse(
    DateReading Reading,
    DateOnly? Date,
    DateOnly? Alternate,
    string Text
);

/// <summary>
/// Reads the dates a clinic record prints. Only a date that has one meaning is returned as valid: a numeric date whose first two parts
/// are both 12 or less is ambiguous, and a two-digit year is malformed, so the user decides instead of the extractor guessing.
/// </summary>
internal static partial class PetDateParser
{
    private const string Months =
        "Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|June?|July?|Aug(?:ust)?|Sep(?:t(?:ember)?)?|Oct(?:ober)?|Nov(?:ember)?|Dec(?:ember)?";

    /// <summary>Finds every date written in a line of text.</summary>
    /// <param name="line">A line from a document.</param>
    /// <returns>The matches in reading order, each covering exactly the date text.</returns>
    internal static MatchCollection Find(string line) => DatePattern().Matches(line);

    /// <summary>Reads one date exactly as <see cref="Find">Find</see> matched it.</summary>
    /// <param name="text">The matched date text.</param>
    /// <returns>The reading, with both interpretations when ambiguous.</returns>
    internal static DateParse Parse(string text)
    {
        var t = text.Trim();
        string[] iso = ["yyyy-M-d", "yyyy/M/d", "yyyy.M.d"];
        if (
            DateOnly.TryParseExact(
                t,
                iso,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var d
            )
        )
            return new(DateReading.Valid, d, null, t);

        var cleaned = OrdinalSuffix().Replace(t.Replace(".", " ").Replace(",", " "), "$1");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        string[] named = ["MMM d yyyy", "MMMM d yyyy", "d MMM yyyy", "d MMMM yyyy"];
        var fixedSept = cleaned.Replace("Sept ", "Sep ", StringComparison.OrdinalIgnoreCase);
        if (
            Regex.IsMatch(fixedSept, Months, RegexOptions.IgnoreCase)
            && DateOnly.TryParseExact(
                fixedSept,
                named,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out d
            )
        )
            return new(DateReading.Valid, d, null, t);

        var parts = Regex.Split(t, @"[-/.]");
        if (
            parts.Length == 3
            && int.TryParse(parts[0], out var a)
            && int.TryParse(parts[1], out var b)
        )
        {
            if (parts[2].Length != 4 || !int.TryParse(parts[2], out var year))
                return new(DateReading.Malformed, null, null, t);
            var monthFirst = TryDate(year, a, b);
            var dayFirst = TryDate(year, b, a);
            if (a == b && monthFirst is not null)
                return new(DateReading.Valid, monthFirst, null, t);
            if (monthFirst is not null && dayFirst is not null)
                return new(DateReading.Ambiguous, monthFirst, dayFirst, t);
            var only = monthFirst ?? dayFirst;
            return only is not null
                ? new(DateReading.Valid, only, null, t)
                : new(DateReading.Malformed, null, null, t);
        }
        return new(DateReading.Malformed, null, null, t);
    }

    private static DateOnly? TryDate(int year, int month, int day) =>
        month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : null;

    [GeneratedRegex(
        $@"\b\d{{4}}[-/.]\d{{1,2}}[-/.]\d{{1,2}}\b|\b\d{{1,2}}[-/.]\d{{1,2}}[-/.]\d{{4}}\b|\b\d{{1,2}}/\d{{1,2}}/\d{{2}}\b(?!\d)|\b(?:{Months})\.?\s+\d{{1,2}}(?:st|nd|rd|th)?,?\s+\d{{4}}\b|\b\d{{1,2}}(?:st|nd|rd|th)?\s+(?:{Months})\.?,?\s+\d{{4}}\b",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"(\d)(?:st|nd|rd|th)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OrdinalSuffix();
}
