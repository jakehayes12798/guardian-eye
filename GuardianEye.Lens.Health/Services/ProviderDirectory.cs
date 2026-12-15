using GuardianEye.Lens.Health.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Health.Services;

/// <summary>One health system the household has records from.</summary>
/// <param name="Id">The provider's stable id, accepted by the tools in place of its name.</param>
/// <param name="Name">The provider's display name.</param>
/// <param name="Kind">What sort of organization it is, when known; a "test" kind marks a machine-made entry.</param>
/// <param name="Sensitivity">The default sensitivity of what the provider supplies.</param>
/// <param name="Connected">True when a person the caller may see has a sign-in connection to this provider.</param>
public sealed record ProviderEntry(
    Guid Id,
    string Name,
    string? Kind,
    string Sensitivity,
    bool Connected = false
);

/// <summary>Narrows and pages the provider list.</summary>
/// <param name="NameContains">Keeps providers whose name contains this text, ignoring case, spacing and punctuation.</param>
/// <param name="Kind">Keeps providers whose kind contains this text, ignoring case.</param>
/// <param name="ConnectedOnly">Keeps only providers with a connection the caller may see.</param>
/// <param name="IncludeTestEntries">Shows machine-made test entries, which are hidden by default.</param>
/// <param name="Limit">How many providers to return, from 1 to 200.</param>
/// <param name="Offset">How many matching providers to skip, for the next page.</param>
public sealed record ProviderQuery(
    string? NameContains = null,
    string? Kind = null,
    bool ConnectedOnly = false,
    bool IncludeTestEntries = false,
    int Limit = ProviderQuery.DefaultLimit,
    int Offset = 0
)
{
    /// <summary>The page size when none is given.</summary>
    public const int DefaultLimit = 50;

    /// <summary>The largest page size.</summary>
    public const int MaxLimit = 200;
}

/// <summary>Where one person's record from one health system stands. Holds no tokens or secrets, only the connection's state.</summary>
public sealed record ConnectionEntry(
    string Person,
    string Provider,
    string Status,
    bool NeedsSignIn,
    DateTimeOffset ConnectedAt,
    DateTimeOffset? LastSyncedAt,
    string? LastError,
    bool PartialSync = false,
    Guid ProviderId = default
);

/// <summary>The providers and connections a caller may see, with the paging details of the provider list.</summary>
/// <param name="Providers">One page of providers, connected ones first.</param>
/// <param name="Connections">Every connection the caller may see.</param>
public sealed record ProviderOverview(
    IReadOnlyList<ProviderEntry> Providers,
    IReadOnlyList<ConnectionEntry> Connections
)
{
    /// <summary>How many providers match the filters, before paging.</summary>
    public int ProviderTotal { get; init; }

    /// <summary>How many matching providers were skipped.</summary>
    public int Offset { get; init; }

    /// <summary>The page size used.</summary>
    public int Limit { get; init; }

    /// <summary>True when more matching providers follow this page.</summary>
    public bool HasMore => Offset + Providers.Count < ProviderTotal;

    /// <summary>How many machine-made test entries the default listing left out; ask again with includeTestEntries to see them.</summary>
    public int HiddenTestEntries { get; init; }
}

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
    /// <summary>Lists the providers and connections the caller may see.</summary>
    /// <param name="query">Filters and paging for the provider list; all providers up to the default page size when omitted.</param>
    /// <returns>One page of providers, every visible connection, and the counts needed to page.</returns>
    public async Task<ProviderOverview> ListAsync(ProviderQuery? query = null)
    {
        query ??= new ProviderQuery();
        var limit = Math.Clamp(query.Limit, 1, ProviderQuery.MaxLimit);
        var offset = Math.Max(query.Offset, 0);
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
        var connectedIds = new HashSet<Guid>();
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
                    PartialSync(c),
                    provider.Id
                )
            );
            connectedIds.Add(provider.Id);
            shownPerPerson[c.SubjectId] = shownPerPerson.GetValueOrDefault(c.SubjectId) + 1;
        }
        // Connection details are part of someone's health record: reads of another person's are audited (ADR-0017); one's own are not.
        foreach (var (subjectId, count) in shownPerPerson)
            await access.LogReadAsync(caller, subjectId, "list_health_providers", count);

        var wantedName = ProviderNameMatcher.Normalize(query.NameContains);
        var matching = providers
            .Where(p =>
                p.DefaultSensitivity == Sensitivity.Standard || sensitiveKnown.Contains(p.Id)
            )
            .Where(p =>
                wantedName.Length == 0
                || ProviderNameMatcher
                    .Normalize(p.Name)
                    .Contains(wantedName, StringComparison.Ordinal)
            )
            .Where(p =>
                string.IsNullOrWhiteSpace(query.Kind)
                || (p.Kind ?? "").Contains(query.Kind.Trim(), StringComparison.OrdinalIgnoreCase)
            )
            .Where(p => !query.ConnectedOnly || connectedIds.Contains(p.Id))
            .ToList();
        var hidden = matching.Count(p => ProviderNameMatcher.IsTestEntry(p.Name, p.Kind));
        var shown = query.IncludeTestEntries
            ? matching
            : matching.Where(p => !ProviderNameMatcher.IsTestEntry(p.Name, p.Kind)).ToList();
        var page = shown
            .OrderByDescending(p => connectedIds.Contains(p.Id))
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Skip(offset)
            .Take(limit)
            .Select(p => new ProviderEntry(
                p.Id,
                p.Name,
                p.Kind,
                p.DefaultSensitivity,
                connectedIds.Contains(p.Id)
            ))
            .ToList();
        return new ProviderOverview(page, entries)
        {
            ProviderTotal = shown.Count,
            Offset = offset,
            Limit = limit,
            HiddenTestEntries = query.IncludeTestEntries ? 0 : hidden,
        };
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
