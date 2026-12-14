namespace GuardianEye.Lens.Bills.Models;

/// <summary>
/// Describes one fetched bill, or the failure to fetch it, from a single bill source.
/// </summary>
public class BillReport
{
    /// <summary>
    /// The provider name this bill is from (e.g. "FirstEnergy").
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// The amount currently due.
    /// </summary>
    public decimal AmountDue { get; set; }

    /// <summary>
    /// The date the amount is due, if known.
    /// </summary>
    public DateTime? DueDate { get; set; }

    /// <summary>
    /// A URL where this bill can be paid.
    /// </summary>
    public string PaymentUrl { get; set; } = "";

    /// <summary>
    /// Whether this bill was fetched successfully.
    /// </summary>
    public bool Success { get; set; }

    /// <summary>Whether the values came from a stored observation.</summary>
    public bool IsCached { get; set; }

    /// <summary>
    /// A human-readable status or error message.
    /// </summary>
    public string Message { get; set; } = "";

    /// <summary>
    /// When this report was produced.
    /// </summary>
    public DateTime FetchedAt { get; set; } = DateTime.Now;
}
