namespace GuardianEye.Lens.Finance.Models;

/// <summary>One reviewed, user-supplied credit-report snapshot.</summary>
public class CreditReport
{
    /// <summary>GuardianEye's identifier for this report.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The household that owns this report.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>The person whose report was uploaded.</summary>
    public Guid SubjectId { get; set; }

    /// <summary>The bureau selected during review.</summary>
    public string Bureau { get; set; } = "";

    /// <summary>The as-of date shown on the report, not the upload date.</summary>
    public DateOnly ReportDate { get; set; }

    /// <summary>The number of text pages extracted from the source PDF.</summary>
    public int PageCount { get; set; }

    /// <summary>When the user confirmed the extracted report.</summary>
    public DateTimeOffset ImportedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>SHA-256 fingerprint of the sanitized extracted pages, used only for duplicate detection.</summary>
    public string ContentHash { get; set; } = "";

    /// <summary>Whether the confirmed snapshot has had its liabilities extracted.</summary>
    public bool LiabilitiesIndexed { get; set; }

    /// <summary>Sanitized, text-extracted pages as a JSON array; the source PDF is never stored.</summary>
    public string ExtractedPages { get; set; } = "[]";

    /// <summary>Best-effort section and label/value extraction as a JSON array.</summary>
    public string StructuredSections { get; set; } = "[]";
}

/// <summary>Supported credit-report bureaus.</summary>
public static class CreditReportBureaus
{
    /// <summary>Equifax.</summary>
    public const string Equifax = "Equifax";

    /// <summary>Experian.</summary>
    public const string Experian = "Experian";

    /// <summary>TransUnion.</summary>
    public const string TransUnion = "TransUnion";

    /// <summary>Returns whether a bureau name is supported.</summary>
    /// <param name="bureau">The bureau name to check.</param>
    /// <returns><see langword="true"/> when the name matches a supported bureau.</returns>
    public static bool IsSupported(string? bureau) =>
        string.Equals(bureau, Equifax, StringComparison.OrdinalIgnoreCase)
        || string.Equals(bureau, Experian, StringComparison.OrdinalIgnoreCase)
        || string.Equals(bureau, TransUnion, StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns the canonical spelling of a supported bureau name.</summary>
    /// <param name="bureau">The bureau name to normalize.</param>
    /// <returns>The canonical supported name.</returns>
    /// <exception cref="ArgumentException">When the name is not supported.</exception>
    public static string Normalize(string bureau)
    {
        if (string.Equals(bureau, Equifax, StringComparison.OrdinalIgnoreCase))
            return Equifax;
        if (string.Equals(bureau, Experian, StringComparison.OrdinalIgnoreCase))
            return Experian;
        if (string.Equals(bureau, TransUnion, StringComparison.OrdinalIgnoreCase))
            return TransUnion;
        throw new ArgumentException("Choose Equifax, Experian, or TransUnion.", nameof(bureau));
    }
}
