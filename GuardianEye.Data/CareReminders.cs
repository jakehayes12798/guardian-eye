namespace GuardianEye.Data;

/// <summary>A scheduled reminder for a due event recorded by one domain Lens.</summary>
public sealed class CareReminder
{
    /// <summary>Gets or sets the stable reminder identifier.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the owning household identifier.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>Gets or sets the data subject the due event belongs to.</summary>
    public Guid SubjectId { get; set; }

    /// <summary>Gets or sets the source Lens name, such as <c>pets</c> or <c>health</c>.</summary>
    public string Domain { get; set; } = "";

    /// <summary>Gets or sets the stable source event identity within the domain.</summary>
    public string EventKey { get; set; } = "";

    /// <summary>Gets or sets the kind of due item, such as vaccination or medication.</summary>
    public string ItemKind { get; set; } = "";

    /// <summary>Gets or sets the display label copied from the source record, up to 500 characters.</summary>
    public string ItemDisplay { get; set; } = "";

    /// <summary>Gets or sets the explicitly recorded due date, if one is known.</summary>
    public DateOnly? DueOn { get; set; }

    /// <summary>Gets or sets whether the due date was supplied by a person for this reminder.</summary>
    public bool DueDateIsManual { get; set; }

    /// <summary>Gets or sets whether the household opted in to this reminder.</summary>
    public bool OptedIn { get; set; }

    /// <summary>Gets or sets the lifecycle status: active, completed, or dismissed.</summary>
    public string Status { get; set; } = Active;

    /// <summary>Gets or sets when the lifecycle status last changed.</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The lifecycle state for an open reminder.</summary>
    public const string Active = "active";

    /// <summary>The lifecycle state for a completed reminder.</summary>
    public const string Completed = "completed";

    /// <summary>The lifecycle state for a dismissed reminder.</summary>
    public const string Dismissed = "dismissed";

    /// <summary>Gets the user-facing lifecycle status for a reminder on a reference date.</summary>
    /// <param name="referenceDate">The local date used to classify overdue reminders.</param>
    /// <returns>The completed, dismissed, overdue, or upcoming status.</returns>
    public string DisplayStatus(DateOnly referenceDate) =>
        Status is Completed or Dismissed ? Status
        : DueOn is { } dueOn && dueOn < referenceDate ? "overdue"
        : "upcoming";
}

/// <summary>Domain-specific due event data passed into the shared reminder store.</summary>
/// <param name="HouseholdId">The household that owns the source record.</param>
/// <param name="SubjectId">The pet or person the source record belongs to.</param>
/// <param name="Domain">The source Lens name.</param>
/// <param name="EventKey">A stable source record identity.</param>
/// <param name="ItemKind">The source item kind.</param>
/// <param name="ItemDisplay">The source item name.</param>
/// <param name="DueOn">The explicit due date, if recorded.</param>
public sealed record CareDueEvent(
    Guid HouseholdId,
    Guid SubjectId,
    string Domain,
    string EventKey,
    string ItemKind,
    string ItemDisplay,
    DateOnly? DueOn
);

/// <summary>The outcome of moving reminders between event key prefixes.</summary>
/// <param name="Matching">How many reminders had an event key under the old prefix.</param>
/// <param name="Clashes">How many of those already have a reminder under the new key, which blocks the move.</param>
public sealed record ReminderRekeyResult(int Matching, int Clashes);
