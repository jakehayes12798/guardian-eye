namespace GuardianEye.Lens.Finance.Models;

/// <summary>A persistent identity for one person's debt.</summary>
public sealed class Liability
{
    /// <summary>The stable ID used to look up this liability.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The household that owns this record.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>The person whose debt is recorded.</summary>
    public Guid SubjectId { get; set; }
}

/// <summary>The values a source states for one debt at a point in time.</summary>
/// <param name="Creditor">The creditor name as reported.</param>
/// <param name="AccountEnding">The visible account suffix, if present.</param>
/// <param name="Type">The normalized type, or other when the source supplies no recognized type.</param>
/// <param name="Status">The reported status.</param>
/// <param name="Balance">The balance as reported, which may already include interest.</param>
/// <param name="OriginalAmount">The reported original amount.</param>
/// <param name="CreditLimit">The reported credit limit.</param>
/// <param name="ScheduledPayment">The reported scheduled payment amount.</param>
/// <param name="PastDueAmount">The reported amount past due.</param>
/// <param name="InterestRate">The reported percentage rate.</param>
/// <param name="RepaymentPlan">The repayment plan as reported.</param>
/// <param name="NextDueDate">The reported next payment date.</param>
public sealed record ReportedLiability(
    string Creditor,
    string? AccountEnding,
    string Type,
    string? Status,
    decimal? Balance,
    decimal? OriginalAmount,
    decimal? CreditLimit,
    decimal? ScheduledPayment,
    decimal? PastDueAmount,
    decimal? InterestRate,
    string? RepaymentPlan,
    DateOnly? NextDueDate
);

/// <summary>A reported account linked to its reviewed credit report and, once identified, to a liability.</summary>
public sealed class LiabilityObservation
{
    /// <summary>The ID used to resolve an ambiguous observation.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The household that owns this observation.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>The person whose debt was observed.</summary>
    public Guid SubjectId { get; set; }

    /// <summary>The reviewed snapshot that reported these values.</summary>
    public Guid CreditReportId { get; set; }

    /// <summary>The reviewed snapshot and its provenance.</summary>
    public CreditReport Report { get; set; } = null!;

    /// <summary>The account's sequential position in the source extraction.</summary>
    public int SourcePosition { get; set; }

    /// <summary>The assigned liability, or null when the match needs review.</summary>
    public Guid? LiabilityId { get; set; }

    /// <summary>The normalized creditor name used for matching.</summary>
    public string CreditorKey { get; set; } = "";

    /// <summary>Only the explicitly reported values and a masked account suffix.</summary>
    public ReportedLiability Values { get; set; } = null!;
}
