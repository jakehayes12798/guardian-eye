using GuardianEye.Core.Tools;
using GuardianEye.Lens.Health.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Health.Services;

/// <summary>
/// Finds the provider a caller means. A stable id or an exact name (ignoring case) is taken as given, and so is a name that differs only
/// in case, spacing or punctuation when it is the only one. A near miss is never chosen for the caller: the error lists the close
/// names and their ids so the assistant can ask the person to confirm.
/// </summary>
public static class ProviderLookup
{
    /// <summary>Finds one provider in a household by id or name.</summary>
    /// <param name="db">The health database.</param>
    /// <param name="householdId">The household whose providers are searched.</param>
    /// <param name="identifier">A provider id (a GUID) or a provider name.</param>
    /// <param name="ct">Cancels the search.</param>
    /// <returns>The matching provider, not tracked by the context.</returns>
    /// <exception cref="ToolException">Nothing was given, nothing matches, or the name matches more than one provider. The message lists close matches and the next step.</exception>
    public static async Task<Provider> RequireAsync(
        HealthDbContext db,
        Guid householdId,
        string? identifier,
        CancellationToken ct = default
    )
    {
        var wanted = identifier?.Trim();
        if (string.IsNullOrEmpty(wanted))
            throw new ToolException(
                "No provider was named. Give the provider's exact name or id: list_health_providers (use nameContains) shows both, and add_health_provider adds a provider that is new."
            );

        if (Guid.TryParse(wanted, out var id))
            return await db
                .Providers.AsNoTracking()
                .FirstOrDefaultAsync(p => p.HouseholdId == householdId && p.Id == id, ct)
                ?? throw new ToolException(
                    $"No provider has the id {id}. Use list_health_providers to find the right id or name, or add_health_provider if it is new."
                );

        var lower = wanted.ToLowerInvariant();
        var exact = await db
            .Providers.AsNoTracking()
            .Where(p => p.HouseholdId == householdId && p.Name.ToLower() == lower)
            .ToListAsync(ct);
        if (exact.Count == 1)
            return exact[0];
        if (exact.Count > 1)
            throw Ambiguous(wanted, exact);

        var all = await db
            .Providers.AsNoTracking()
            .Where(p => p.HouseholdId == householdId)
            .ToListAsync(ct);
        var normalized = ProviderNameMatcher.Normalize(wanted);
        if (normalized.Length > 0)
        {
            var same = all.Where(p => ProviderNameMatcher.Normalize(p.Name) == normalized).ToList();
            if (same.Count == 1)
                return same[0];
            if (same.Count > 1)
                throw Ambiguous(wanted, same);
        }

        // Only standard-sensitivity, real entries are offered: naming a sensitive provider in an error would reveal that it exists.
        var close = ProviderNameMatcher.Suggest(
            wanted,
            all.Where(p =>
                    p.DefaultSensitivity == Sensitivity.Standard
                    && !ProviderNameMatcher.IsTestEntry(p.Name, p.Kind)
                )
                .Select(p => new ProviderCandidate(p.Id, p.Name, p.Kind))
        );
        throw new ToolException(
            close.Count == 0
                ? $"No health provider matches '{wanted}' and none has a similar name. Use list_health_providers with nameContains to browse, or add_health_provider if it is new."
                : $"No health provider is named '{wanted}'. Close matches: {Describe(close)}. Ask the person which one they mean, then retry with its exact name or id. If none is right, add the provider first with add_health_provider."
        );
    }

    private static ToolException Ambiguous(string wanted, IEnumerable<Provider> matches) =>
        new(
            $"More than one provider is named '{wanted}': {Describe(matches.Select(p => new ProviderCandidate(p.Id, p.Name, p.Kind)))}. Retry with the id of the one you mean, or merge the duplicates with merge_health_providers."
        );

    private static string Describe(IEnumerable<ProviderCandidate> providers) =>
        string.Join("; ", providers.Select(p => $"'{p.Name}' (id {p.Id})"));
}
