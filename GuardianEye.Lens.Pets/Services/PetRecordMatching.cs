namespace GuardianEye.Lens.Pets.Services;

/// <summary>
/// How the Pets Lens decides that two descriptions are the same record: shared by the portal import and the PDF extraction so a record the
/// household already entered by hand (different casing, units or blank fields) is never added a second time.
/// </summary>
internal static class PetRecordMatching
{
    /// <summary>Compares two text values ignoring case and surrounding whitespace.</summary>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns>True when both are equal after trimming, or both are empty.</returns>
    internal static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Compares two optional text values where a hand-entered record often lacks fields another source shows, so a blank on either
    /// side is not a difference.
    /// </summary>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns>True when either side is blank or both are the same text.</returns>
    internal static bool Compatible(string? left, string? right) =>
        string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right) || Same(left, right);

    /// <summary>Maps a weight unit as written (kg, lbs, pounds, oz...) to the UCUM code stored on a measurement.</summary>
    /// <param name="unit">The unit as shown in a record.</param>
    /// <returns><c>kg</c>, <c>g</c>, <c>[lb_av]</c> or <c>[oz_av]</c>; <see langword="null"/> when the unit is not a supported weight unit.</returns>
    internal static string? NormalizeWeightUnit(string? unit) =>
        unit?.Trim().ToLowerInvariant() switch
        {
            "kg" or "kgs" or "kilogram" or "kilograms" => "kg",
            "g" or "gram" or "grams" => "g",
            "lb" or "lbs" or "pound" or "pounds" or "[lb_av]" => "[lb_av]",
            "oz" or "ounce" or "ounces" or "[oz_av]" => "[oz_av]",
            _ => null,
        };

    /// <summary>
    /// Compares two weights across units (55 lb is about 24.9 kg) within half a percent, which covers display rounding. Units that are
    /// not weight units are compared exactly.
    /// </summary>
    /// <param name="left">The first value.</param>
    /// <param name="leftUnit">The first unit as written or as a UCUM code.</param>
    /// <param name="right">The second value.</param>
    /// <param name="rightUnit">The second unit as written or as a UCUM code.</param>
    /// <returns>True when both describe the same weight.</returns>
    internal static bool SameWeight(
        decimal left,
        string? leftUnit,
        decimal right,
        string? rightUnit
    )
    {
        if (ToGrams(left, leftUnit) is not { } a || ToGrams(right, rightUnit) is not { } b)
            return left == right && Same(leftUnit, rightUnit);
        return Math.Abs(a - b) <= Math.Max(a, b) * 0.005m;
    }

    private static decimal? ToGrams(decimal value, string? unit) =>
        NormalizeWeightUnit(unit) switch
        {
            "kg" => value * 1000m,
            "g" => value,
            "[lb_av]" => value * 453.59237m,
            "[oz_av]" => value * 28.349523125m,
            _ => null,
        };
}
