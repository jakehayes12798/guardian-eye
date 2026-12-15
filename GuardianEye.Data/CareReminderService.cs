using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Data;

/// <summary>Stores and manages the shared reminder lifecycle used by the Pets and Health Lenses.</summary>
public sealed class CareReminderService(IDbContextFactory<CoreDbContext> coreFactory)
{
    /// <summary>Validates a reminder look-ahead window shared by each Lens adapter.</summary>
    /// <param name="days">The requested number of days to look ahead.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 through 3650 days.</exception>
    public static void ValidateLookAheadDays(int days)
    {
        if (days is < 0 or > 3650)
            throw new ArgumentOutOfRangeException(
                nameof(days),
                days,
                "Look-ahead days must be between 0 and 3650. Choose a smaller date window and retry."
            );
    }

    /// <summary>Creates one reminder for a source event or updates its current source details without duplicating it.</summary>
    /// <param name="dueEvent">The source event to synchronize.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The stored reminder.</returns>
    /// <exception cref="ArgumentException">The event has an invalid domain or missing identity.</exception>
    public async Task<CareReminder> EnsureAsync(
        CareDueEvent dueEvent,
        CancellationToken cancellationToken = default
    )
    {
        if (
            string.IsNullOrWhiteSpace(dueEvent.Domain)
            || dueEvent.Domain.Length > 30
            || string.IsNullOrWhiteSpace(dueEvent.EventKey)
            || dueEvent.EventKey.Length > 500
            || string.IsNullOrWhiteSpace(dueEvent.ItemKind)
            || dueEvent.ItemKind.Length > 40
            || string.IsNullOrWhiteSpace(dueEvent.ItemDisplay)
            || dueEvent.ItemDisplay.Length > 500
        )
            throw new ArgumentException(
                "The reminder source needs a domain, event identity of at most 500 characters, item kind, and item display within the configured length limits. Correct the source mapping and retry.",
                nameof(dueEvent)
            );

        await using var db = await coreFactory.CreateDbContextAsync(cancellationToken);
        if (
            !await db.DataSubjects.AnyAsync(
                x => x.Id == dueEvent.SubjectId && x.HouseholdId == dueEvent.HouseholdId,
                cancellationToken
            )
        )
            throw new ArgumentException(
                $"Subject '{dueEvent.SubjectId}' is not part of household '{dueEvent.HouseholdId}'. Correct the source mapping and retry.",
                nameof(dueEvent)
            );
        var row = await db.CareReminders.FirstOrDefaultAsync(
            x =>
                x.HouseholdId == dueEvent.HouseholdId
                && x.Domain == dueEvent.Domain
                && x.EventKey == dueEvent.EventKey,
            cancellationToken
        );
        if (row is null)
        {
            row = new CareReminder
            {
                HouseholdId = dueEvent.HouseholdId,
                SubjectId = dueEvent.SubjectId,
                Domain = dueEvent.Domain,
                EventKey = dueEvent.EventKey,
                ItemKind = dueEvent.ItemKind,
                ItemDisplay = dueEvent.ItemDisplay,
                DueOn = dueEvent.DueOn,
            };
            db.CareReminders.Add(row);
        }
        else
        {
            var dueDateChanged = dueEvent.DueOn is not null && row.DueOn != dueEvent.DueOn;
            row.SubjectId = dueEvent.SubjectId;
            row.ItemKind = dueEvent.ItemKind;
            row.ItemDisplay = dueEvent.ItemDisplay;
            if (!row.DueDateIsManual)
            {
                row.DueOn = dueEvent.DueOn;
                if (dueDateChanged)
                {
                    row.OptedIn = false;
                    row.Status = CareReminder.Active;
                }
            }
            row.UpdatedAt = DateTimeOffset.UtcNow;
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await using var retryDb = await coreFactory.CreateDbContextAsync(cancellationToken);
            var concurrent = await retryDb
                .CareReminders.AsNoTracking()
                .FirstOrDefaultAsync(
                    x =>
                        x.HouseholdId == dueEvent.HouseholdId
                        && x.Domain == dueEvent.Domain
                        && x.EventKey == dueEvent.EventKey,
                    cancellationToken
                );
            if (concurrent is null)
                throw;
            return concurrent;
        }
        return row;
    }

    /// <summary>
    /// Moves every reminder whose event key starts with one prefix to the same key under another prefix, keeping its
    /// due date, opt-in and lifecycle state. Used when a source Lens renames the identity its records hang from.
    /// </summary>
    /// <param name="db">The core context; the caller owns its transaction.</param>
    /// <param name="householdId">The household that owns the reminders.</param>
    /// <param name="domain">The source Lens name.</param>
    /// <param name="oldPrefix">The current start of the event keys to move.</param>
    /// <param name="newPrefix">The start the keys should have afterwards.</param>
    /// <param name="apply">True to rewrite the keys, false to only count them and check for clashes.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>
    /// How many reminders match, and how many of them already have a reminder under the new key. Nothing is rewritten
    /// when any clash exists, because moving onto an existing reminder would overwrite its state.
    /// </returns>
    public static async Task<ReminderRekeyResult> RekeyEventsAsync(
        CoreDbContext db,
        Guid householdId,
        string domain,
        string oldPrefix,
        string newPrefix,
        bool apply,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(db);
        if (string.IsNullOrEmpty(oldPrefix) || string.IsNullOrEmpty(newPrefix))
            throw new ArgumentException(
                "Both event key prefixes must be non-empty; pass the prefix that identifies the records being moved.",
                nameof(oldPrefix)
            );
        var moving = db.CareReminders.Where(x =>
            x.HouseholdId == householdId && x.Domain == domain && x.EventKey.StartsWith(oldPrefix)
        );
        var matching = await moving.CountAsync(cancellationToken);
        var clashes = await moving.CountAsync(
            old =>
                db.CareReminders.Any(other =>
                    other.HouseholdId == old.HouseholdId
                    && other.Domain == old.Domain
                    && other.EventKey == newPrefix + old.EventKey.Substring(oldPrefix.Length)
                ),
            cancellationToken
        );
        if (apply && clashes == 0 && matching > 0)
            await moving.ExecuteUpdateAsync(
                u =>
                    u.SetProperty(
                        x => x.EventKey,
                        x => newPrefix + x.EventKey.Substring(oldPrefix.Length)
                    ),
                cancellationToken
            );
        return new ReminderRekeyResult(matching, clashes);
    }

    /// <summary>Returns all reminders for one source Lens and subject set.</summary>
    /// <param name="domain">The Lens name.</param>
    /// <param name="subjectIds">The subjects already authorized by the caller.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>Reminders ordered by due date and item name.</returns>
    public async Task<IReadOnlyList<CareReminder>> ListAsync(
        string domain,
        IReadOnlyCollection<Guid> subjectIds,
        CancellationToken cancellationToken = default
    )
    {
        await using var db = await coreFactory.CreateDbContextAsync(cancellationToken);
        return await db
            .CareReminders.AsNoTracking()
            .Where(x => x.Domain == domain && subjectIds.Contains(x.SubjectId))
            .OrderBy(x => x.DueOn)
            .ThenBy(x => x.ItemDisplay)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Finds a reminder only within the requesting Lens domain.</summary>
    /// <param name="domain">The Lens name.</param>
    /// <param name="id">The reminder identifier.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The reminder.</returns>
    /// <exception cref="InvalidOperationException">No reminder in the requested domain has that identifier.</exception>
    public async Task<CareReminder> GetAsync(
        string domain,
        Guid id,
        CancellationToken cancellationToken = default
    )
    {
        await using var db = await coreFactory.CreateDbContextAsync(cancellationToken);
        return await db
            .CareReminders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.Domain == domain, cancellationToken)
            ?? throw new InvalidOperationException(
                $"No reminder with id '{id}' exists in the {domain} Lens. Refresh that Lens's reminder list and use its current id."
            );
    }

    /// <summary>Changes whether the caller has opted in to a stored reminder.</summary>
    /// <param name="id">The reminder identifier.</param>
    /// <param name="optedIn">Whether reminders should be enabled.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The updated reminder.</returns>
    /// <exception cref="InvalidOperationException">The reminder identifier does not exist.</exception>
    public async Task<CareReminder> SetOptInAsync(
        string domain,
        Guid id,
        bool optedIn,
        CancellationToken cancellationToken = default
    )
    {
        await using var db = await coreFactory.CreateDbContextAsync(cancellationToken);
        var row = await FindAsync(db, domain, id, cancellationToken);
        if (optedIn && row.DueOn is null)
            throw new InvalidOperationException(
                $"Reminder '{id}' has no scheduled due date, so it cannot be opted in. Set an explicit due date and retry."
            );
        if (optedIn && row.Status != CareReminder.Active)
            throw new InvalidOperationException(
                $"Reminder '{id}' is already {row.Status} and cannot be opted in again. Record a new due event with a new due date first."
            );
        row.OptedIn = optedIn;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return row;
    }

    /// <summary>Sets a due date supplied by a caller for a source event that did not include one.</summary>
    /// <param name="id">The reminder identifier.</param>
    /// <param name="dueOn">The due date, or null to clear it.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The updated reminder.</returns>
    public async Task<CareReminder> SetDueDateAsync(
        string domain,
        Guid id,
        DateOnly? dueOn,
        CancellationToken cancellationToken = default
    )
    {
        await using var db = await coreFactory.CreateDbContextAsync(cancellationToken);
        var row = await FindAsync(db, domain, id, cancellationToken);
        if (row.DueOn != dueOn)
        {
            row.OptedIn = false;
            row.Status = CareReminder.Active;
        }
        row.DueOn = dueOn;
        row.DueDateIsManual = true;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return row;
    }

    /// <summary>Marks a reminder completed or dismissed without changing its source medical record.</summary>
    /// <param name="id">The reminder identifier.</param>
    /// <param name="status">Either <see cref="CareReminder.Completed">CareReminder.Completed</see> or <see cref="CareReminder.Dismissed">CareReminder.Dismissed</see>.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The updated reminder.</returns>
    /// <exception cref="ArgumentException">The requested lifecycle state is unsupported.</exception>
    public async Task<CareReminder> SetStatusAsync(
        string domain,
        Guid id,
        string status,
        CancellationToken cancellationToken = default
    )
    {
        if (status is not (CareReminder.Completed or CareReminder.Dismissed))
            throw new ArgumentException(
                $"Reminder status '{status}' is not supported. Use completed or dismissed.",
                nameof(status)
            );
        await using var db = await coreFactory.CreateDbContextAsync(cancellationToken);
        var row = await FindAsync(db, domain, id, cancellationToken);
        row.Status = status;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return row;
    }

    private static async Task<CareReminder> FindAsync(
        CoreDbContext db,
        string domain,
        Guid id,
        CancellationToken cancellationToken
    ) =>
        await db.CareReminders.FirstOrDefaultAsync(
            x => x.Id == id && x.Domain == domain,
            cancellationToken
        )
        ?? throw new InvalidOperationException(
            $"No reminder with id '{id}' exists. Refresh the reminder list and use its current id."
        );
}
