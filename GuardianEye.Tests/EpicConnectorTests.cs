using System.Net;
using System.Text;
using System.Text.Json;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>Refreshing saved Epic sign-ins without a person present. The Epic server and Secrets Manager are stubbed; fixtures are synthetic.</summary>
[Collection("db")]
public class EpicConnectorTests(DbFixture fx)
{
    private const string Base = "https://fhir.example.org/api/FHIR/R4";

    private sealed class MemoryStore : IRefreshTokenStore
    {
        public Dictionary<string, string> Values { get; } = [];
        public bool FailWrites { get; set; }
        public Task<string> CreateAsync(string name, string value, CancellationToken ct) { var id = Guid.NewGuid().ToString(); Values[id] = value; return Task.FromResult(id); }
        public Task<string> ReadAsync(string secretId, CancellationToken ct) => Task.FromResult(Values[secretId]);
        public Task WriteAsync(string secretId, string value, CancellationToken ct)
        {
            if (FailWrites) throw new InvalidOperationException("vault unavailable");
            Values[secretId] = value;
            return Task.CompletedTask;
        }
    }

    /// <summary>A stand-in Epic: discovery, a token endpoint driven by <paramref name="token"/> (given the form), and a FHIR API that returns one active medication.</summary>
    private sealed class Epic(Func<Dictionary<string, string>, HttpResponseMessage> token, Func<Uri, HttpResponseMessage?>? fhir = null) : HttpMessageHandler
    {
        public List<Dictionary<string, string>> TokenRequests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/.well-known/smart-configuration"))
                return Json("{\"authorization_endpoint\":\"" + Base + "/auth\",\"token_endpoint\":\"https://fhir.example.org/oauth2/token\"}");
            if (path.EndsWith("/oauth2/token"))
            {
                var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                TokenRequests.Add(form);
                return token(form);
            }
            if (fhir?.Invoke(request.RequestUri!) is { } overridden) return overridden;
            // Each person's record differs, as real ones do (the importer refuses a byte-identical file for a second person).
            var who = request.Headers.Authorization?.Parameter;
            return Json(path.EndsWith("/MedicationRequest")
                ? "{\"resourceType\":\"Bundle\",\"entry\":[{\"resource\":{\"resourceType\":\"MedicationRequest\",\"id\":\"m-" + who + "\",\"status\":\"active\",\"intent\":\"order\",\"medicationCodeableConcept\":{\"text\":\"Amlodipine 5 MG\"},\"authoredOn\":\"2024-01-01\"}}]}"
                : "{\"resourceType\":\"Bundle\",\"entry\":[]}");
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Granted(string access, string? refresh) =>
        Json("{\"access_token\":\"" + access + "\",\"expires_in\":3600,\"patient\":\"pat1\"" + (refresh is null ? "" : ",\"refresh_token\":\"" + refresh + "\"") + "}");

    private async Task<(EpicConnection Conn, Guid Person)> Connection(MemoryStore store, string refresh)
    {
        var person = fx.NewPerson();
        await using var db = fx.Health();
        var provider = new Provider { HouseholdId = fx.HouseholdId, Name = "Epic-" + Guid.NewGuid().ToString("N")[..8], DefaultSensitivity = Sensitivity.Standard };
        db.Providers.Add(provider);
        var secret = await store.CreateAsync("t", refresh, default);
        var conn = new EpicConnection { HouseholdId = fx.HouseholdId, SubjectId = person.Id, ProviderId = provider.Id, FhirBase = Base, PatientFhirId = "pat1", RefreshTokenSecretId = secret };
        db.EpicConnections.Add(conn);
        await db.SaveChangesAsync();
        return (conn, person.Id);
    }

    private async Task Reset()
    {
        await using var db = fx.Health();
        await db.EpicConnections.ExecuteDeleteAsync();
    }

    private EpicConnector Connector(MemoryStore store) => new(fx.Get<IDbContextFactory<HealthDbContext>>(), fx.Get<HealthImporter>(), fx.DocumentRoot, store);

    private async Task<EpicConnection> Reload(Guid id) { await using var db = fx.Health(); return await db.EpicConnections.AsNoTracking().FirstAsync(c => c.Id == id); }

    [DbFact]
    public async Task A_refresh_saves_the_rotated_token_imports_the_record_and_marks_the_sync()
    {
        await Reset();
        var store = new MemoryStore();
        var (conn, person) = await Connection(store, "old-refresh");
        var epic = new Epic(_ => Granted("access-" + Guid.NewGuid().ToString("N"), "new-refresh"));

        var results = await Connector(store).SyncAllAsync(new HttpClient(epic), "client-1", "secret-1", default);

        var r = Assert.Single(results);
        Assert.True(r.Succeeded, r.Message);
        Assert.Equal("new-refresh", store.Values[conn.RefreshTokenSecretId]);
        var sent = Assert.Single(epic.TokenRequests);
        Assert.Equal("refresh_token", sent["grant_type"]);
        Assert.Equal("old-refresh", sent["refresh_token"]);
        Assert.Equal("client-1", sent["client_id"]);
        Assert.Equal("secret-1", sent["client_secret"]);
        var row = await Reload(conn.Id);
        Assert.Equal(EpicConnection.Active, row.Status);
        Assert.NotNull(row.LastSyncedAt);
        Assert.Null(row.LastError);
        await using var db = fx.Health();
        Assert.True(await db.Resources.AnyAsync(x => x.SubjectId == person && x.ResourceType == "MedicationRequest"));
    }

    [DbFact]
    public async Task A_token_epic_no_longer_accepts_marks_the_connection_for_a_new_sign_in_and_it_is_skipped_afterwards()
    {
        await Reset();
        var store = new MemoryStore();
        var (conn, _) = await Connection(store, "dead");
        var epic = new Epic(_ => Json("{\"error\":\"invalid_grant\"}", HttpStatusCode.BadRequest));
        var connector = Connector(store);

        var first = Assert.Single(await connector.SyncAllAsync(new HttpClient(epic), "c", null, default));
        Assert.False(first.Succeeded);
        Assert.Contains("--epic-connect", first.Message);
        var row = await Reload(conn.Id);
        Assert.Equal(EpicConnection.NeedsReconnect, row.Status);
        Assert.Contains("invalid_grant", row.LastError);
        Assert.Equal("dead", store.Values[conn.RefreshTokenSecretId]);

        Assert.Empty(await connector.SyncAllAsync(new HttpClient(epic), "c", null, default));
        Assert.Single(epic.TokenRequests);
    }

    [DbFact]
    public async Task A_temporary_failure_keeps_the_connection_active_and_the_token_unchanged()
    {
        await Reset();
        var store = new MemoryStore();
        var (conn, _) = await Connection(store, "keep");
        var epic = new Epic(_ => Json("{\"error\":\"server_error\"}", HttpStatusCode.InternalServerError));

        var r = Assert.Single(await Connector(store).SyncAllAsync(new HttpClient(epic), "c", null, default));

        Assert.False(r.Succeeded);
        var row = await Reload(conn.Id);
        Assert.Equal(EpicConnection.Active, row.Status);
        Assert.Contains("500", row.LastError);
        Assert.Null(row.LastSyncedAt);
        Assert.Equal("keep", store.Values[conn.RefreshTokenSecretId]);
    }

    [DbFact]
    public async Task A_new_token_that_cannot_be_saved_means_signing_in_again_and_nothing_is_fetched()
    {
        await Reset();
        var store = new MemoryStore();
        var (conn, person) = await Connection(store, "old");
        store.FailWrites = true;
        var epic = new Epic(_ => Granted("x-" + Guid.NewGuid().ToString("N"), "new"));

        var r = Assert.Single(await Connector(store).SyncAllAsync(new HttpClient(epic), "c", null, default));

        Assert.False(r.Succeeded);
        Assert.Equal(EpicConnection.NeedsReconnect, (await Reload(conn.Id)).Status);
        await using var db = fx.Health();
        Assert.False(await db.Resources.AnyAsync(x => x.SubjectId == person));
    }

    [DbFact]
    public async Task One_connection_failing_does_not_stop_the_others()
    {
        await Reset();
        var store = new MemoryStore();
        var (bad, _) = await Connection(store, "bad");
        await Task.Delay(20); // connections run oldest first
        var (good, _) = await Connection(store, "good");
        var epic = new Epic(form => form["refresh_token"] == "bad" ? Json("{\"error\":\"invalid_grant\"}", HttpStatusCode.BadRequest) : Granted("good-" + Guid.NewGuid().ToString("N"), "good-2"));

        var results = await Connector(store).SyncAllAsync(new HttpClient(epic), "c", null, default);

        Assert.Equal([false, true], results.Select(r => r.Succeeded));
        Assert.Equal(EpicConnection.NeedsReconnect, (await Reload(bad.Id)).Status);
        Assert.Equal("good-2", store.Values[good.RefreshTokenSecretId]);
    }

    [DbFact]
    public async Task A_response_with_no_new_refresh_token_keeps_the_saved_one()
    {
        await Reset();
        var store = new MemoryStore();
        var (conn, _) = await Connection(store, "same");
        var epic = new Epic(_ => Granted("n-" + Guid.NewGuid().ToString("N"), null));

        Assert.True(Assert.Single(await Connector(store).SyncAllAsync(new HttpClient(epic), "c", null, default)).Succeeded);
        Assert.Equal("same", store.Values[conn.RefreshTokenSecretId]);
    }

    [DbFact]
    public async Task A_timeout_fails_only_that_connection_and_the_others_still_sync()
    {
        await Reset();
        var store = new MemoryStore();
        var (slow, _) = await Connection(store, "slow");
        await Task.Delay(20);
        var (fine, _) = await Connection(store, "fine");
        var epic = new Epic(form => form["refresh_token"] == "slow" ? throw new TaskCanceledException("timed out") : Granted("t-" + Guid.NewGuid().ToString("N"), "fine-2"));

        var results = await Connector(store).SyncAllAsync(new HttpClient(epic), "c", null, default);

        Assert.Equal([false, true], results.Select(r => r.Succeeded));
        var row = await Reload(slow.Id);
        Assert.Equal(EpicConnection.Active, row.Status);
        Assert.False(string.IsNullOrEmpty(row.LastError));
        Assert.Equal("fine-2", store.Values[fine.RefreshTokenSecretId]);
    }

    [DbFact]
    public async Task A_caller_cancellation_still_stops_the_sync()
    {
        await Reset();
        var store = new MemoryStore();
        await Connection(store, "any");
        using var cts = new CancellationTokenSource();
        var epic = new Epic(_ => { cts.Cancel(); throw new TaskCanceledException(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Connector(store).SyncAllAsync(new HttpClient(epic), "c", null, cts.Token));
    }

    [DbFact]
    public async Task A_refresh_where_every_search_fails_is_a_failure_that_imports_nothing()
    {
        await Reset();
        var store = new MemoryStore();
        var (conn, person) = await Connection(store, "r");
        var epic = new Epic(_ => Granted("a-" + Guid.NewGuid().ToString("N"), "r2"),
            u => u.AbsolutePath.Contains("/api/FHIR/R4/") && !u.AbsolutePath.EndsWith("smart-configuration") ? Json("{}", HttpStatusCode.ServiceUnavailable) : null);

        var r = Assert.Single(await Connector(store).SyncAllAsync(new HttpClient(epic), "c", null, default));

        Assert.False(r.Succeeded);
        Assert.Contains("Nothing could be read", r.Message);
        var row = await Reload(conn.Id);
        Assert.Null(row.LastSyncedAt);
        Assert.Contains("Nothing could be read", row.LastError);
        Assert.Equal("r2", store.Values[conn.RefreshTokenSecretId]); // the rotated token is kept even so
        await using var db = fx.Health();
        Assert.False(await db.Resources.AnyAsync(x => x.SubjectId == person));
    }

    [DbFact]
    public async Task A_refresh_where_some_searches_fail_imports_and_records_the_gaps()
    {
        await Reset();
        var store = new MemoryStore();
        var (conn, person) = await Connection(store, "p");
        var epic = new Epic(_ => Granted("a-" + Guid.NewGuid().ToString("N"), "p2"),
            u => u.AbsolutePath.EndsWith("/Immunization") ? Json("{}", HttpStatusCode.Forbidden) : null);

        var r = Assert.Single(await Connector(store).SyncAllAsync(new HttpClient(epic), "c", null, default));

        Assert.True(r.Succeeded, r.Message);
        var row = await Reload(conn.Id);
        Assert.NotNull(row.LastSyncedAt);
        Assert.StartsWith("Partial sync:", row.LastError);
        Assert.Contains("Immunization", row.LastError);
        await using var db = fx.Health();
        Assert.True(await db.Resources.AnyAsync(x => x.SubjectId == person && x.ResourceType == "MedicationRequest"));
    }
}
