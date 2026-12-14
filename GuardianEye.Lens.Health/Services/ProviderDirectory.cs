using GuardianEye.Lens.Health.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Health.Services;

public sealed record ProviderEntry(string Name, string? Kind, string Sensitivity);

/// <summary>Where one person's record from one health system stands. Holds no tokens or secrets, only the connection's state.</summary>
public sealed record ConnectionEntry(
    string Person,
    string Provider,
    string Status,
    bool NeedsSignIn,
    DateTimeOffset ConnectedAt,
    DateTimeOffset? LastSyncedAt,
    string? LastError,
    bool PartialSync = false
);

public sealed record ProviderOverview(
    IReadOnlyList<ProviderEntry> Providers,
    IReadOnlyList<ConnectionEntry> Connections
);

/// <summary>
/// The health systems the household has records from and which of them refresh on their own. What the caller may see follows
/// ADR-0017: a connection is shown only for a person the caller may see, and a sensitive provider only to someone with full
/// reach on that person.
/// </summary>
public sealed class ProviderDirectory(
    IDbContextFactory<HealthDbContext> healthFactory,
    AccessService access
)
{
    public async Task<ProviderOverview> ListAsync()
    {
        var caller = await access.GetCallerAsync();
        var people = await access.SubjectsAsync(caller);
        if (people.Count == 0)
            return new ProviderOverview([], []);

        var householdId = await access.HouseholdIdAsync();
        await using var db = await healthFactory.CreateDbContextAsync();
        var providers = await db
            .Providers.AsNoTracking()
            .Where(p => p.HouseholdId == householdId)
            .OrderBy(p => p.Name)
            .ToListAsync();
        var byId = providers.ToDictionary(p => p.Id);
        var personIds = people.Select(p => p.Id).ToList();
        var connections = await db
            .HealthConnections.AsNoTracking()
            .Where(c => personIds.Contains(c.SubjectId))
            .OrderBy(c => c.ConnectedAt)
            .ToListAsync();

        // A sensitive provider is known only to someone with full reach on a person it has records for or a connection with.
        var fullReachIds = people.Where(p => p.Reach == Reach.All).Select(p => p.Id).ToList();
        var sensitiveKnown = (
            await db
                .IngestRuns.AsNoTracking()
                .Where(r => r.ProviderId != null && fullReachIds.Contains(r.SubjectId))
                .Select(r => r.ProviderId!.Value)
                .Distinct()
                .ToListAsync()
        )
            .Concat(
                connections.Where(c => fullReachIds.Contains(c.SubjectId)).Select(c => c.ProviderId)
            )
            .ToHashSet();

        var entries = new List<ConnectionEntry>();
        var shownPerPerson = new Dictionary<Guid, int>();
        foreach (var c in connections)
        {
            var person = people.First(p => p.Id == c.SubjectId);
            var provider = byId[c.ProviderId];
            if (person.Reach != Reach.All && provider.DefaultSensitivity != Sensitivity.Standard)
                continue;
            entries.Add(
                new ConnectionEntry(
                    person.Name,
                    provider.Name,
                    c.Status,
                    c.Status == HealthConnection.NeedsReconnect,
                    c.ConnectedAt,
                    c.LastSyncedAt,
                    LastErrorForCaller(c),
                    PartialSync(c)
                )
            );
            shownPerPerson[c.SubjectId] = shownPerPerson.GetValueOrDefault(c.SubjectId) + 1;
        }
        // Connection details are part of someone's health record: reads of another person's are audited (ADR-0017); one's own are not.
        foreach (var (subjectId, count) in shownPerPerson)
            await access.LogReadAsync(caller, subjectId, "list_health_providers", count);

        var visible = providers
            .Where(p =>
                p.DefaultSensitivity == Sensitivity.Standard || sensitiveKnown.Contains(p.Id)
            )
            .Select(p => new ProviderEntry(p.Name, p.Kind, p.DefaultSensitivity))
            .ToList();
        return new ProviderOverview(visible, entries);
    }

    private static bool PartialSync(HealthConnection connection) =>
        connection.Status != HealthConnection.NeedsReconnect
        && connection.LastError?.StartsWith("Partial sync:", StringComparison.Ordinal) == true;

    private static string? LastErrorForCaller(HealthConnection connection)
    {
        var detail = string.IsNullOrWhiteSpace(connection.LastError)
            ? ""
            : $" Details: {connection.LastError}";
        if (connection.Status == HealthConnection.NeedsReconnect)
            return "The saved sign-in needs to be renewed."
                + detail
                + " Next step: ask the assistant to reconnect with start_health_connection and complete sign-in.";
        if (PartialSync(connection))
            return "The last sync imported available data, but some health records could not be retrieved."
                + detail
                + " Next step: review the sync details; the connection is still active and does not need reconnecting.";
        if (!string.IsNullOrWhiteSpace(connection.LastError))
            return "The last sync failed."
                + detail
                + " Next step: wait for the next automatic sync; if it fails again, ask the assistant to reconnect with start_health_connection.";
        return null;
    }
}
