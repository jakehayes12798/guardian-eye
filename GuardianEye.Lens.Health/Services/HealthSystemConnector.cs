using GuardianEye.Lens.Health.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Health.Services;

/// <summary>What one import of a fetched patient-portal record did.</summary>
public sealed record HealthImportSummary(
    int Added,
    int Updated,
    int Skipped,
    int Documents,
    IReadOnlyList<string> Warnings
);

/// <summary>The outcome of refreshing one connection.</summary>
public sealed record SmartFhirSyncResult(
    Guid ConnectionId,
    string Person,
    string Provider,
    bool Succeeded,
    string Message
);

/// <summary>
/// Keeps a person's patient-portal record current without a sign-in: <see cref="ConnectAsync"/> signs in once and saves the refresh token,
/// and <see cref="SyncAllAsync"/> later trades each saved token for a fresh access token and imports what changed. The server may rotate
/// the refresh token on every use, so the new one is saved before anything is fetched; losing it would force a new sign-in.
/// </summary>
public sealed class HealthSystemConnector(
    IDbContextFactory<HealthDbContext> healthFactory,
    HealthImporter importer,
    string documentRoot,
    IRefreshTokenStore store
)
{
    public const int MaxErrorLength = 1000;

    /// <summary>Writes the fetched record (and any C-CDA documents) to the Pending folder and imports it, as one person's data from one provider.</summary>
    public async Task<HealthImportSummary> ImportAsync(
        Guid householdId,
        Guid subjectId,
        Provider provider,
        SmartFhirFetch fetched
    )
    {
        var stamp = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var pending = Path.Combine(documentRoot, "Pending");
        var name = $"health-portal-{stamp}.json";
        await File.WriteAllTextAsync(
            Path.Combine(pending, name),
            SmartFhirSync.ToBundle(fetched.Resources)
        );
        var result = await importer.ImportAsync(
            householdId,
            subjectId,
            provider,
            "standard",
            name,
            "Patient portal FHIR sync",
            "portal"
        );
        int added = result.Added,
            updated = result.Updated,
            skipped = result.Skipped;
        var warnings = result.Warnings.ToList();
        var documents = fetched.Documents ?? [];
        foreach (var d in documents)
        {
            var docName = $"health-portal-doc-{d.Id}-{stamp}.xml";
            await File.WriteAllBytesAsync(Path.Combine(pending, docName), d.Bytes);
            var dr = await importer.ImportAsync(
                householdId,
                subjectId,
                provider,
                "standard",
                docName,
                "Patient portal FHIR sync (C-CDA document)",
                "portal"
            );
            added += dr.Added;
            updated += dr.Updated;
            skipped += dr.Skipped;
            warnings.AddRange(dr.Warnings);
        }
        return new HealthImportSummary(added, updated, skipped, documents.Count, warnings);
    }

    /// <summary>Signs the person in once, saves the refresh token, records the connection and imports their record.</summary>
    /// <param name="clientId">OAuth client id to store for this connection and reuse on refresh.</param>
    /// <param name="publicClient">Whether this system uses a public PKCE client that must not send a secret.</param>
    /// <param name="trustedAuthorizationHost">Optional separate HTTPS authorization host explicitly trusted for this FHIR system.</param>
    public async Task<HealthImportSummary> ConnectAsync(
        HttpClient http,
        string fhirBase,
        string clientId,
        string? clientSecret,
        int port,
        Action<string> say,
        Guid householdId,
        Guid subjectId,
        Provider provider,
        CancellationToken ct,
        string? redirectUri = null,
        string? clientSecretId = null,
        bool publicClient = false,
        string? trustedAuthorizationHost = null
    )
    {
        var tokens = await SmartFhirSync.SignInAsync(
            http,
            fhirBase.TrimEnd('/'),
            clientId,
            port,
            say,
            ct,
            offlineAccess: true,
            publicClient ? null : clientSecret,
            redirectUri
        );
        return await CompleteConnectionAsync(
            http,
            fhirBase,
            tokens,
            householdId,
            subjectId,
            provider,
            ct,
            clientSecretId,
            clientId,
            publicClient,
            trustedAuthorizationHost
        );
    }

    /// <summary>Everything after the sign-in: save the token and connection first (so a failed fetch never loses a sign-in), then fetch and import.</summary>
    /// <param name="clientId">OAuth client id used for this connection and subsequent refreshes.</param>
    /// <param name="publicClient">Whether this connection uses public PKCE and has no client secret.</param>
    /// <param name="trustedAuthorizationHost">Optional separate HTTPS authorization host explicitly trusted for this FHIR system.</param>
    public async Task<HealthImportSummary> CompleteConnectionAsync(
        HttpClient http,
        string fhirBase,
        SmartFhirSync.SmartTokens tokens,
        Guid householdId,
        Guid subjectId,
        Provider provider,
        CancellationToken ct,
        string? clientSecretId = null,
        string? clientId = null,
        bool publicClient = false,
        string? trustedAuthorizationHost = null
    )
    {
        fhirBase = fhirBase.TrimEnd('/');
        var patient = tokens.Patient
            ?? throw new InvalidOperationException("The response had no 'patient'.");
        var refresh = tokens.Refresh
            ?? throw new InvalidOperationException(
                "The health system issued no refresh token, so this record cannot be refreshed without signing in. It may not allow persistent access to personal apps."
            );

        Guid connectionId;
        await using (var db = await healthFactory.CreateDbContextAsync(ct))
        {
            var existing = await db.HealthConnections.FirstOrDefaultAsync(
                c => c.SubjectId == subjectId && c.ProviderId == provider.Id,
                ct
            );
            if (existing is null)
            {
                var id = Guid.NewGuid();
                var secretId = await store.CreateAsync(
                    $"HealthConnection:RefreshToken:{id:N}",
                    refresh,
                    ct
                );
                db.HealthConnections.Add(
                    new HealthConnection
                    {
                        Id = id,
                        HouseholdId = householdId,
                        SubjectId = subjectId,
                        ProviderId = provider.Id,
                        FhirBase = fhirBase,
                        PatientFhirId = patient,
                        RefreshTokenSecretId = secretId,
                        ClientSecretId = clientSecretId,
                        ClientId = clientId,
                        PublicClient = publicClient,
                        TrustedAuthorizationHost = trustedAuthorizationHost,
                    }
                );
                connectionId = id;
            }
            else
            {
                await store.WriteAsync(existing.RefreshTokenSecretId, refresh, ct);
                existing.FhirBase = fhirBase;
                existing.PatientFhirId = patient;
                existing.Status = HealthConnection.Active;
                existing.LastError = null;
                existing.ClientSecretId = clientSecretId; // what this sign-in used; null means the configured default
                existing.ClientId = clientId;
                existing.PublicClient = publicClient;
                existing.TrustedAuthorizationHost = trustedAuthorizationHost;
                connectionId = existing.Id;
            }
            await db.SaveChangesAsync(ct);
        }

        async Task Record(string? error, bool synced)
        {
            await using var db = await healthFactory.CreateDbContextAsync(ct);
            var row = await db.HealthConnections.FirstAsync(c => c.Id == connectionId, ct);
            row.LastError = Clip(error);
            if (synced)
                row.LastSyncedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        var smart = await SmartFhirSync.DiscoverDetailsAsync(
            http,
            fhirBase,
            ct,
            trustedAuthorizationHost
        );
        var fetched = await SmartFhirSync.FetchAsync(
            http,
            fhirBase,
            tokens.Access,
            patient,
            ct,
            smart.ScopesSupported
        );
        if (fetched.WhollyFailed)
        {
            var why =
                "Nothing could be read from the connected health system: "
                + Summarize(fetched.Notes);
            await Record(why, synced: false);
            throw new InvalidOperationException(
                why + " The connection is saved; run --health-sync-all to try again."
            );
        }
        var summary = await ImportAsync(householdId, subjectId, provider, fetched);
        await Record(
            fetched.Notes.Count > 0 ? "Partial sync: " + Summarize(fetched.Notes) : null,
            synced: true
        );
        return summary with
        {
            Warnings = [.. summary.Warnings, .. fetched.Notes.Select(n => "Health system: " + n)],
        };
    }

    /// <summary>
    /// Refreshes every connection that is still active. A failure on one never stops the others; each is recorded on its own row.
    /// When <paramref name="secretFor"/> is given, each connection's secret is read through it (given the connection's own secret id, or null for the configured default), so nothing is read until a connection needs it; otherwise <paramref name="clientSecret"/> is used. Public PKCE clients never read or send a client secret.
    /// </summary>
    public async Task<IReadOnlyList<SmartFhirSyncResult>> SyncAllAsync(
        HttpClient http,
        string clientId,
        string? clientSecret,
        CancellationToken ct,
        Func<string?, CancellationToken, Task<string?>>? secretFor = null
    )
    {
        List<Guid> ids;
        await using (var db = await healthFactory.CreateDbContextAsync(ct))
            ids = await db
                .HealthConnections.Where(c => c.Status == HealthConnection.Active)
                .OrderBy(c => c.ConnectedAt)
                .Select(c => c.Id)
                .ToListAsync(ct);

        var results = new List<SmartFhirSyncResult>();
        foreach (var id in ids)
            results.Add(await SyncOneAsync(http, id, clientId, clientSecret, secretFor, ct));
        return results;
    }

    private static string? Clip(string? error) =>
        error is null ? null
        : error.Length > MaxErrorLength ? error[..MaxErrorLength]
        : error;

    private static string Summarize(IReadOnlyList<string> notes) =>
        string.Join("; ", notes.Take(3)) + (notes.Count > 3 ? $" (+{notes.Count - 3} more)" : "");

    private async Task<SmartFhirSyncResult> SyncOneAsync(
        HttpClient http,
        Guid id,
        string clientId,
        string? defaultSecret,
        Func<string?, CancellationToken, Task<string?>>? secretFor,
        CancellationToken ct
    )
    {
        HealthConnection conn;
        string person,
            providerName;
        Provider provider;
        await using (var db = await healthFactory.CreateDbContextAsync(ct))
        {
            conn = await db.HealthConnections.AsNoTracking().FirstAsync(c => c.Id == id, ct);
            provider = await db
                .Providers.AsNoTracking()
                .FirstAsync(p => p.Id == conn.ProviderId, ct);
            providerName = provider.Name;
            person = (
                await db
                    .DataSubjects.AsNoTracking()
                    .Where(s => s.Id == conn.SubjectId)
                    .Select(s => s.DisplayName)
                    .FirstAsync(ct)
            );
        }

        async Task Record(string status, string? error, bool synced)
        {
            await using var db = await healthFactory.CreateDbContextAsync(ct);
            var row = await db.HealthConnections.FirstAsync(c => c.Id == id, ct);
            row.Status = status;
            row.LastError = Clip(error);
            if (synced)
                row.LastSyncedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        try
        {
            var smart = await SmartFhirSync.DiscoverDetailsAsync(
                http,
                conn.FhirBase,
                ct,
                conn.TrustedAuthorizationHost
            );
            var clientSecret =
                conn.PublicClient ? null
                : secretFor is null ? defaultSecret
                : await secretFor(conn.ClientSecretId is { Length: > 0 } own ? own : null, ct);
            var connectionClientId = conn.ClientId ?? clientId;
            if (string.IsNullOrWhiteSpace(connectionClientId))
                throw new InvalidOperationException(
                    $"No OAuth client id is configured for {providerName}; set it on the connection's health system or configure the default GuardianEye:HealthSystems:ClientId."
                );
            var saved = await store.ReadAsync(conn.RefreshTokenSecretId, ct);
            var tokens = await SmartFhirSync.RefreshAsync(
                http,
                smart.TokenEndpoint,
                connectionClientId,
                clientSecret,
                saved,
                ct
            );
            if (tokens.Refresh is { } next && next != saved)
            {
                try
                {
                    await store.WriteAsync(conn.RefreshTokenSecretId, next, ct);
                }
                catch (Exception ex)
                {
                    // Some servers retire the old token when rotating it, so a token that cannot be saved means signing in again.
                    throw new SmartFhirSync.HealthReconnectRequiredException(
                        $"The new sign-in could not be saved ({ex.Message}); connect again."
                    );
                }
            }

            var fetched = await SmartFhirSync.FetchAsync(
                http,
                conn.FhirBase,
                tokens.Access,
                tokens.Patient ?? conn.PatientFhirId,
                ct,
                smart.ScopesSupported
            );
            // Failed searches are noted, not thrown. If nothing at all could be read, this was not a refresh (and importing would
            // only add empty current lists), so report it as a failure; if only some searches failed, import and keep the notes.
            if (fetched.WhollyFailed)
                throw new InvalidOperationException(
                    "Nothing could be read from the connected health system: "
                        + Summarize(fetched.Notes)
                );
            var summary = await ImportAsync(conn.HouseholdId, conn.SubjectId, provider, fetched);
            var partial =
                fetched.Notes.Count > 0 ? "Partial sync: " + Summarize(fetched.Notes) : null;
            await Record(HealthConnection.Active, partial, synced: true);
            return new SmartFhirSyncResult(
                id,
                person,
                providerName,
                true,
                $"{summary.Added} added, {summary.Updated} updated, {summary.Skipped} unchanged"
                    + (
                        partial is null
                            ? ""
                            : $" ({fetched.Notes.Count} searches or downloads failed)"
                    )
            );
        }
        catch (SmartFhirSync.HealthReconnectRequiredException ex)
        {
            await Record(HealthConnection.NeedsReconnect, ex.Message, synced: false);
            return new SmartFhirSyncResult(
                id,
                person,
                providerName,
                false,
                ex.Message + " Run --health-connect again."
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        } // a timeout is an ordinary failure of this connection
        catch (Exception ex)
        {
            await Record(HealthConnection.Active, ex.Message, synced: false);
            return new SmartFhirSyncResult(id, person, providerName, false, ex.Message);
        }
    }
}
