using System.Collections.Concurrent;
using GuardianEye.Core.Auditing;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace GuardianEye.Lens.Health.Services;

/// <summary>One health system the household may connect from chat, including its OAuth client profile.</summary>
public sealed class EpicSystem
{
    public string FhirBase { get; set; } = "";

    /// <summary>A name an assistant can show the person, such as the health system's name. Optional; the address's host is used when empty.</summary>
    public string? Name { get; set; }

    /// <summary>The name to show for this system: <see cref="Name"/>, or the host of <see cref="FhirBase"/> when no name is set.</summary>
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name) ? Name.Trim()
        : Uri.TryCreate(FhirBase, UriKind.Absolute, out var u) ? u.Host
        : FhirBase;

    /// <summary>Secrets Manager id of this system's client secret; empty means <see cref="EpicWebOptions.ClientSecretId"/>.</summary>
    public string? ClientSecretId { get; set; }

    /// <summary>Optional BWS item id containing this system's public OAuth client id; takes precedence over the direct client id.</summary>
    public string? ClientIdSecretId { get; set; }

    /// <summary>Optional OAuth client id for this system; empty uses the configured default.</summary>
    public string? ClientId { get; set; }

    /// <summary>Set for a public client that uses PKCE and has no client secret.</summary>
    public bool PublicClient { get; set; }

    /// <summary>Explicit OAuth host allowed in addition to the FHIR host, for split-host SMART deployments.</summary>
    public string? TrustedAuthorizationHost { get; set; }
}

/// <summary>
/// Settings for connecting from chat, read from <c>GuardianEye:Epic</c>. Only health systems listed in <see cref="Systems"/> can be
/// connected. Confidential-client secrets are only sent to that system's token endpoint; the assistant never chooses where they go.
/// </summary>
public sealed class EpicWebOptions
{
    public string? ClientId { get; set; }

    /// <summary>
    /// Optional BWS item id whose value is the default public OAuth client id. Per-system client ID settings take precedence;
    /// this reference takes precedence over the direct default <see cref="ClientId">ClientId</see> value.
    /// </summary>
    public string? ClientIdSecretId { get; set; }
    public string? ClientSecretId { get; set; }

    /// <summary>The https address registered with Epic, served by the gateway (<c>/epic/callback</c>).</summary>
    public string? RedirectUri { get; set; }
    public string? TokenProjectId { get; set; }
    public List<EpicSystem> Systems { get; set; } = [];

    public static EpicWebOptions From(IConfiguration config)
    {
        var o = new EpicWebOptions();
        config.GetSection("GuardianEye:Epic").Bind(o);
        for (var i = 0; i < o.Systems.Count; i++)
        {
            var setting = $"GuardianEye:Epic:Systems:{i}:FhirBase";
            var value = o.Systems[i].FhirBase.Trim();
            if (
                !Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || string.IsNullOrWhiteSpace(uri.Host)
            )
                throw new InvalidOperationException($"{setting} must be an absolute HTTPS URL.");
        }
        return o;
    }

    /// <summary>True when everything needed to start and finish a sign-in is set.</summary>
    public bool IsConfigured =>
        (
            !string.IsNullOrWhiteSpace(ClientId)
            || !string.IsNullOrWhiteSpace(ClientIdSecretId)
            || Systems.Any(s =>
                !string.IsNullOrWhiteSpace(s.ClientId)
                || !string.IsNullOrWhiteSpace(s.ClientIdSecretId)
            )
        )
        && !string.IsNullOrWhiteSpace(TokenProjectId)
        && Systems.Count > 0
        && Uri.TryCreate(RedirectUri, UriKind.Absolute, out var u)
        && u.Scheme == Uri.UriSchemeHttps;

    /// <summary>The systems this server is set up to connect, so an assistant can pick one instead of guessing an address. Never includes a secret id.</summary>
    public IReadOnlyList<(string Name, string FhirBase)> ConnectableSystems() =>
        [.. Systems.Select(s => (s.DisplayName, s.FhirBase.Trim()))];

    public EpicSystem? Find(string fhirBase) =>
        Systems.FirstOrDefault(s =>
            string.Equals(
                s.FhirBase.Trim().TrimEnd('/'),
                fhirBase.Trim().TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase
            )
        );
}

/// <summary>A sign-in the server started and is waiting for Epic to return. Holds the PKCE verifier, so it never leaves the server.</summary>
public sealed record PendingEpicSignIn(
    string State,
    string Verifier,
    Guid CallerPersonId,
    string Login,
    Guid SubjectId,
    Guid ProviderId,
    string FhirBase,
    string? ClientSecretId,
    string ClientId,
    bool PublicClient,
    string? TrustedAuthorizationHost,
    DateTimeOffset ExpiresAt
);

/// <summary>What became of a state value that came back from Epic.</summary>
public enum StateLookup
{
    Unknown,
    Expired,
    Pending,
}

/// <summary>
/// Sign-ins waiting for Epic, held in memory (lost on a restart, which only means asking for a new link). A state is good for
/// one use: <see cref="Take"/> removes it, so a second return with the same value finds nothing. Spent and expired values are
/// remembered for a while so the person sees "expired or already used" instead of being sent on to the local sign-in.
/// </summary>
public sealed class EpicSignInStore(TimeProvider? clock = null, int capacity = 50)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Remembered = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, PendingEpicSignIn> _pending = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _spent = new();

    /// <summary>Starts a sign-in and returns it. Any earlier one for the same person and provider is dropped. Fails when too many are waiting.</summary>
    public PendingEpicSignIn Add(
        string verifier,
        Guid callerPersonId,
        string login,
        Guid subjectId,
        Guid providerId,
        string fhirBase,
        string? clientSecretId,
        string clientId = "",
        bool publicClient = false,
        string? trustedAuthorizationHost = null
    )
    {
        var now = _clock.GetUtcNow();
        Purge(now);
        foreach (
            var old in _pending.Values.Where(p =>
                p.SubjectId == subjectId && p.ProviderId == providerId
            )
        )
            Spend(old.State, now);
        if (_pending.Count >= capacity)
            throw new InvalidOperationException(
                "Too many sign-ins are waiting. Try again in a few minutes."
            );
        var entry = new PendingEpicSignIn(
            EpicSync.NewState(),
            verifier,
            callerPersonId,
            login,
            subjectId,
            providerId,
            fhirBase,
            clientSecretId,
            clientId,
            publicClient,
            trustedAuthorizationHost,
            now + Lifetime
        );
        _pending[entry.State] = entry;
        return entry;
    }

    /// <summary>Whether a value is a live sign-in, one that was used or timed out, or not ours. Does not consume it.</summary>
    public StateLookup Peek(string? state)
    {
        if (string.IsNullOrEmpty(state))
            return StateLookup.Unknown;
        if (_pending.TryGetValue(state, out var p))
            return p.ExpiresAt > _clock.GetUtcNow() ? StateLookup.Pending : StateLookup.Expired;
        return _spent.ContainsKey(state) ? StateLookup.Expired : StateLookup.Unknown;
    }

    /// <summary>Consumes a state once. Null when it is unknown, already used or expired.</summary>
    public PendingEpicSignIn? Take(string? state)
    {
        if (string.IsNullOrEmpty(state) || !_pending.TryRemove(state, out var entry))
            return null;
        var now = _clock.GetUtcNow();
        _spent[state] = now + Remembered;
        return entry.ExpiresAt > now ? entry : null;
    }

    private void Spend(string state, DateTimeOffset now)
    {
        if (_pending.TryRemove(state, out _))
            _spent[state] = now + Remembered;
    }

    private void Purge(DateTimeOffset now)
    {
        foreach (var (state, p) in _pending)
            if (p.ExpiresAt <= now)
                Spend(state, now);
        foreach (var (state, until) in _spent)
            if (until <= now)
                _spent.TryRemove(state, out _);
    }
}

/// <summary>
/// The same machine-wide lock <c>--epic-connect</c> and <c>--epic-sync-all</c> take, because two runs at once would race on a
/// rotating refresh token. A Windows mutex belongs to one thread, so a dedicated thread holds it until released.
/// </summary>
public class EpicSyncGate(string name = "Global\\GuardianEye.EpicSync")
{
    public virtual async Task<IDisposable?> TryEnterAsync(TimeSpan wait)
    {
        var entered = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var release = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            Mutex? mutex = null;
            var held = false;
            try
            {
                mutex = Open(name);
                try
                {
                    held = mutex.WaitOne(wait);
                }
                catch (AbandonedMutexException)
                {
                    held = true;
                }
                entered.TrySetResult(held);
                if (held)
                    release.Wait();
            }
            catch (Exception ex)
            {
                entered.TrySetException(ex);
            }
            finally
            {
                if (held)
                    try
                    {
                        mutex!.ReleaseMutex();
                    }
                    catch
                    { /* already released */
                    }
                mutex?.Dispose();
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        return await entered.Task ? new Releaser(release) : null;
    }

    /// <summary>
    /// The gateway (a virtual service account) and the scheduled refresh (the signed-in user) must open the same mutex, and a mutex's default
    /// security lets only its creator's identity in, so it is created with full control for authenticated local users (opening an existing mutex asks for it) (a home PC; the lock holds no data).
    /// </summary>
    private static Mutex Open(string name)
    {
        if (!OperatingSystem.IsWindows())
            return new Mutex(false, name);
        var security = new System.Security.AccessControl.MutexSecurity();
        security.AddAccessRule(
            new System.Security.AccessControl.MutexAccessRule(
                new System.Security.Principal.SecurityIdentifier(
                    System.Security.Principal.WellKnownSidType.AuthenticatedUserSid,
                    null
                ),
                System.Security.AccessControl.MutexRights.FullControl,
                System.Security.AccessControl.AccessControlType.Allow
            )
        );
        return System.Threading.MutexAcl.Create(false, name, out _, security);
    }

    private sealed class Releaser(ManualResetEventSlim release) : IDisposable
    {
        public void Dispose() => release.Set();
    }
}

/// <summary>What the callback did, in terms the gateway turns into a page. <see cref="NotOurs"/> means the state is not a server-side sign-in (the local <c>--epic-connect</c> listener's), so the caller forwards it as before.</summary>
public enum EpicCallbackKind
{
    NotOurs,
    Connected,
    Expired,
    Failed,
}

public sealed record EpicCallbackResult(EpicCallbackKind Kind, string Message);

/// <summary>
/// Connecting a person's Epic record from chat. <see cref="StartAsync"/> (a tool call) checks the caller may connect that person
/// and returns the health system's sign-in address; <see cref="CompleteAsync"/> (the gateway's /epic/callback) consumes the state,
/// exchanges the code with the client secret from Secrets Manager and runs <see cref="EpicConnector.CompleteConnectionAsync"/>.
/// The assistant never sees a code, token or secret (ADR-0019).
/// </summary>
public sealed class EpicWebSignIn(
    EpicWebOptions options,
    EpicSignInStore store,
    AccessService access,
    IDbContextFactory<HealthDbContext> healthFactory,
    IDbContextFactory<CoreDbContext> coreFactory,
    EpicConnector connector,
    HttpClient http,
    Func<string?, string, CancellationToken, Task<string?>> readSecret,
    EpicSyncGate gate
)
{
    public static readonly TimeSpan CompletionLimit = TimeSpan.FromMinutes(10);

    public bool IsConfigured => options.IsConfigured;

    public IReadOnlyList<(string Name, string FhirBase)> ConnectableSystems() =>
        options.ConnectableSystems();

    /// <summary>Starts a sign-in for a person the caller may connect (themself or a child they are an active guardian of) and returns the address to open.</summary>
    public async Task<(
        string Url,
        string Person,
        string Provider,
        DateTimeOffset ExpiresAt
    )> StartAsync(
        string? person,
        string providerName,
        string fhirBase,
        CancellationToken ct = default
    )
    {
        if (!options.IsConfigured)
            throw new InvalidOperationException(
                "Connecting a health record from chat is not set up on this server (see docs/operations.md)."
            );
        if (string.IsNullOrWhiteSpace(providerName))
            throw new ArgumentException(
                "Name the provider (add it first with add_health_provider)."
            );
        if (string.IsNullOrWhiteSpace(fhirBase))
            throw new ArgumentException("Give the health system's configured FHIR R4 address.");
        var system =
            options.Find(fhirBase)
            ?? throw new ArgumentException(
                "That health system is not set up for connecting from chat. Its address has to be added to the server's health-system settings first (see docs/operations.md)."
            );

        var (subject, caller) = await access.ResolveAsync(person, "start_epic_connection");
        // Full reach is not enough: a person who was only shared someone's records cannot connect them. The person or their active guardian can.
        await using (var core = await coreFactory.CreateDbContextAsync(ct))
            if (
                caller.PersonId is not { } me
                || !await AccessService.CanManageAsync(core, me, subject.Id)
            )
            {
                await access.LogAsync(caller, subject.Id, "start_epic_connection", "denied", 0);
                throw new UnauthorizedAccessException(
                    "Only a person, or their guardian, can connect their records."
                );
            }

        var householdId = await access.HouseholdIdAsync();
        Provider provider;
        await using (var db = await healthFactory.CreateDbContextAsync(ct))
            provider =
                await db
                    .Providers.AsNoTracking()
                    .FirstOrDefaultAsync(
                        p =>
                            p.HouseholdId == householdId
                            && p.Name.ToLower() == providerName.Trim().ToLower(),
                        ct
                    )
                ?? throw new InvalidOperationException(
                    $"Unknown provider '{providerName}'. Add it first with add_health_provider."
                );

        var origin = system.FhirBase.TrimEnd('/');
        string? clientId;
        string setting;
        if (!string.IsNullOrWhiteSpace(system.ClientIdSecretId))
        {
            clientId = await readSecret(
                system.ClientIdSecretId,
                $"OAuth client ID for {system.DisplayName}",
                ct
            );
            setting = "GuardianEye:Epic:Systems:<n>:ClientIdSecretId";
        }
        else if (!string.IsNullOrWhiteSpace(system.ClientId))
        {
            clientId = system.ClientId;
            setting = "GuardianEye:Epic:Systems:<n>:ClientId";
        }
        else if (!string.IsNullOrWhiteSpace(options.ClientIdSecretId))
        {
            clientId = await readSecret(
                options.ClientIdSecretId,
                $"OAuth client ID for {system.DisplayName}",
                ct
            );
            setting = "GuardianEye:Epic:ClientIdSecretId";
        }
        else
        {
            clientId = options.ClientId;
            setting = "GuardianEye:Epic:ClientId";
        }

        if (string.IsNullOrWhiteSpace(clientId))
            throw new InvalidOperationException(
                $"No OAuth client id is configured for {system.DisplayName}. Set {setting} to a valid value and confirm its BWS item is readable."
            );
        if (origin.Contains("fhir.epic.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Epic's sandbox holds made-up patients and cannot be connected to a real person."
            );
        EpicSync.SmartConfiguration smart;
        try
        {
            smart = await EpicSync.DiscoverDetailsAsync(
                http,
                origin,
                ct,
                system.TrustedAuthorizationHost
            );
        }
        catch (Exception ex)
            when (ex
                    is HttpRequestException
                        or InvalidOperationException
                        or ArgumentException
                        or System.Text.Json.JsonException
                        or TaskCanceledException
            )
        {
            Log.Warning(
                "Epic web sign-in could not read {Origin}'s sign-in endpoints: {Reason}",
                origin,
                ex.Message
            );
            throw new InvalidOperationException(
                "Could not reach that health system's sign-in. Try again later."
            );
        }

        var verifier = Pkce.NewVerifier();
        var secretId = system.ClientSecretId is { Length: > 0 } own ? own : null;
        var pending = store.Add(
            verifier,
            caller.PersonId!.Value,
            caller.Login,
            subject.Id,
            provider.Id,
            origin,
            system.PublicClient ? null : secretId,
            clientId,
            system.PublicClient,
            system.TrustedAuthorizationHost
        );
        var url = EpicSync.BuildAuthorizeUrl(
            smart.AuthorizationEndpoint,
            origin,
            pending.ClientId,
            options.RedirectUri!,
            pending.State,
            verifier,
            offlineAccess: true,
            supportedScopes: smart.ScopesSupported
        );
        await access.LogAsync(caller, subject.Id, "start_epic_connection", "allowed", 0);
        return (url, subject.Name, provider.Name, pending.ExpiresAt);
    }

    /// <summary>
    /// Finishes a sign-in Epic has returned. Never throws for a bad or unknown state and never puts a token, code or secret in the
    /// message: the messages are plain text for the person's browser, and details go to the log.
    /// </summary>
    public async Task<EpicCallbackResult> CompleteAsync(string? state, string? code, string? error)
    {
        var seen = store.Peek(state);
        if (seen == StateLookup.Unknown)
            return new EpicCallbackResult(EpicCallbackKind.NotOurs, "");
        var pending = store.Take(state);
        if (pending is null)
            return new EpicCallbackResult(
                EpicCallbackKind.Expired,
                "This sign-in link has expired or was already used. Ask your assistant for a new one."
            );
        if (error is not null || string.IsNullOrEmpty(code))
        {
            Log.Warning("Epic web sign-in was not completed by Epic ({Error})", error ?? "no code");
            return new EpicCallbackResult(
                EpicCallbackKind.Failed,
                "Sign-in did not complete. Ask your assistant to start again."
            );
        }

        using var scope = AuditContext.Begin(pending.Login, "remote", Guid.NewGuid().ToString("N"));
        using var limit = new CancellationTokenSource(CompletionLimit);
        var ct = limit.Token;
        EpicSync.EpicTokens tokens;
        Provider provider;
        Guid householdId;
        try
        {
            // The person or guardian must still be allowed to connect this person now, not only when the link was made.
            await using (var core = await coreFactory.CreateDbContextAsync(ct))
                if (
                    !await AccessService.CanManageAsync(
                        core,
                        pending.CallerPersonId,
                        pending.SubjectId
                    )
                )
                    return new EpicCallbackResult(
                        EpicCallbackKind.Failed,
                        "That sign-in is no longer allowed. Ask your assistant to start again."
                    );
            householdId = await access.HouseholdIdAsync();
            await using (var db = await healthFactory.CreateDbContextAsync(ct))
                provider = await db
                    .Providers.AsNoTracking()
                    .FirstAsync(p => p.Id == pending.ProviderId, ct);

            var (_, tokenUrl) = await EpicSync.DiscoverAsync(
                http,
                pending.FhirBase,
                ct,
                pending.TrustedAuthorizationHost
            );
            var secret = pending.PublicClient
                ? null
                : await readSecret(
                    pending.ClientSecretId ?? options.ClientSecretId,
                    $"OAuth client secret for {new Uri(pending.FhirBase).Host}",
                    ct
                );
            tokens = await EpicSync.ExchangeCodeAsync(
                http,
                tokenUrl,
                pending.ClientId,
                secret,
                code,
                options.RedirectUri!,
                pending.Verifier,
                ct
            );
        }
        catch (Exception ex)
        {
            Log.Warning("Epic web sign-in could not be exchanged: {Reason}", ex.Message);
            return new EpicCallbackResult(
                EpicCallbackKind.Failed,
                "Sign-in did not complete. Ask your assistant to start again."
            );
        }

        // Two runs at once would race on a rotating refresh token.
        IDisposable? held;
        try
        {
            held = await gate.TryEnterAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception ex)
        {
            Log.Warning("Epic web sign-in could not take the sync lock: {Reason}", ex.Message);
            held = null;
        }
        using var _ = held;
        if (held is null)
        {
            Log.Warning("Epic web sign-in found another Epic sync running");
            return new EpicCallbackResult(
                EpicCallbackKind.Failed,
                "Another refresh is running. Ask your assistant to start again in a minute."
            );
        }
        try
        {
            var secretId = pending.ClientSecretId;
            await connector.CompleteConnectionAsync(
                http,
                pending.FhirBase,
                tokens,
                householdId,
                pending.SubjectId,
                provider,
                ct,
                secretId,
                pending.ClientId,
                pending.PublicClient,
                pending.TrustedAuthorizationHost
            );
            return new EpicCallbackResult(
                EpicCallbackKind.Connected,
                "Signed in. Your record is connected. You can close this tab."
            );
        }
        catch (Exception ex)
        {
            Log.Warning("Epic web sign-in could not finish connecting: {Reason}", ex.Message);
            return new EpicCallbackResult(
                EpicCallbackKind.Failed,
                "Signed in, but connecting the record did not finish. Ask your assistant to check the connection."
            );
        }
    }
}
