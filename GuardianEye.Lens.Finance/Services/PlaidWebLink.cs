using System.Collections.Concurrent;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Data;
using GuardianEye.Lens.Finance.Interfaces;
using GuardianEye.Lens.Finance.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Serilog;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>
/// Settings for linking a bank from chat, read from <c>GuardianEye:Plaid</c>. The public client id may be stored directly in
/// configuration; the confidential client secret and linked-bank access tokens are read from Secrets Manager.
/// </summary>
public sealed class PlaidLinkOptions
{
    /// <summary><c>Production</c> by default; use <c>Sandbox</c> only when explicitly configured.</summary>
    public string Environment { get; set; } = "Production";

    /// <summary>The Plaid API environment selected by <see cref="Environment">Environment</see>.</summary>
    /// <exception cref="InvalidOperationException">When <see cref="Environment">Environment</see> is not <c>Production</c> or <c>Sandbox</c>.</exception>
    public Going.Plaid.Environment PlaidEnvironment =>
        string.Equals(Environment, "Production", StringComparison.OrdinalIgnoreCase)
            ? Going.Plaid.Environment.Production
        : string.Equals(Environment, "Sandbox", StringComparison.OrdinalIgnoreCase)
            ? Going.Plaid.Environment.Sandbox
        : throw new InvalidOperationException(
            $"Unsupported GuardianEye:Plaid:Environment value '{Environment}'. Set it to 'Production' for live bank connections or 'Sandbox' for test data."
        );

    /// <summary>The public Plaid client id. Prefer configuration over storing this non-secret value in Secrets Manager.</summary>
    public string? ClientId { get; set; }

    /// <summary>Legacy Secrets Manager id for the public client id; used only when <see cref="ClientId">ClientId</see> is empty.</summary>
    public string? ClientIdSecretId { get; set; }
    public string? ClientSecretSecretId { get; set; }

    /// <summary>The Secrets Manager project new access-token secrets are created in.</summary>
    public string? TokenProjectId { get; set; }

    /// <summary>The gateway's public https address; the hosted link page and the webhook are served under it.</summary>
    public string? PublicUrl { get; set; }

    public static PlaidLinkOptions From(IConfiguration config)
    {
        var o = new PlaidLinkOptions();
        config.GetSection("GuardianEye:Plaid").Bind(o);
        o.PublicUrl ??= config["Gateway:PublicUrl"];
        _ = o.PlaidEnvironment;
        return o;
    }

    /// <summary>True when everything needed to link an account and receive webhooks is set.</summary>
    public bool IsConfigured =>
        (!string.IsNullOrWhiteSpace(ClientId) || !string.IsNullOrWhiteSpace(ClientIdSecretId))
        && !string.IsNullOrWhiteSpace(ClientSecretSecretId)
        && !string.IsNullOrWhiteSpace(TokenProjectId)
        && Uri.TryCreate(PublicUrl, UriKind.Absolute, out var u)
        && u.Scheme == Uri.UriSchemeHttps;
}

/// <summary>What the callback did, in terms the gateway turns into a response.</summary>
public enum PlaidCallbackKind
{
    Connected,
    Expired,
    Failed,
}

public sealed record PlaidCallbackResult(PlaidCallbackKind Kind, string Message);

/// <summary>What one sync did.</summary>
public sealed record SyncSummary(
    string Institution,
    int Added,
    int Modified,
    int Removed,
    string Status
);

/// <summary>
/// Linking a person's bank from chat and keeping it synced, mirroring ADR-0019. <see cref="StartAsync"/> (a tool call) checks the caller
/// may link that person and returns a link to the gateway's hosted page; <see cref="CompleteAsync"/> (the page's POST) consumes the state,
/// exchanges Plaid's one-time public token and stores the access token in Secrets Manager. The assistant never sees a token or secret.
/// </summary>
public sealed class PlaidWebLink(
    PlaidLinkOptions options,
    PlaidLinkStore store,
    AccessService access,
    IFinanceSource source,
    IPlaidTokenStore tokens,
    FinanceIngestor ingestor,
    PlaidWebhookVerifier verifier,
    IDbContextFactory<FinanceDbContext> financeFactory,
    IDbContextFactory<CoreDbContext> coreFactory
)
{
    public bool IsConfigured => options.IsConfigured;

    private string Base => options.PublicUrl!.TrimEnd('/');

    /// <summary>
    /// Starts linking (or, with <paramref name="reconnectItemId"/>, re-signing-in) for a person the caller may manage, and returns the address to open.
    /// </summary>
    public async Task<(string Url, string Person, DateTimeOffset ExpiresAt)> StartAsync(
        string? person,
        string? reconnectItemId,
        CancellationToken ct = default
    )
    {
        if (!options.IsConfigured)
            throw new InvalidOperationException(
                "Linking a bank from chat is not set up on this server (see docs/operations.md)."
            );
        var (subject, caller) = await access.ResolveAsync(person, "start_plaid_link");
        await using (var core = await coreFactory.CreateDbContextAsync(ct))
            if (
                caller.PersonId is not { } me
                || !await AccessService.CanManageAsync(core, me, subject.Id)
            )
            {
                await access.LogAsync(caller, subject.Id, "start_plaid_link", "denied", 0);
                throw new UnauthorizedAccessException(
                    "Only a person, or their guardian, can link their accounts."
                );
            }

        string? updateToken = null;
        if (reconnectItemId is { Length: > 0 })
        {
            await using var db = await financeFactory.CreateDbContextAsync(ct);
            var item =
                await db
                    .PlaidItems.AsNoTracking()
                    .FirstOrDefaultAsync(
                        i => i.SubjectId == subject.Id && i.ItemId == reconnectItemId,
                        ct
                    )
                ?? throw new InvalidOperationException(
                    "No such connection for that person. List connections with list_plaid_connections."
                );
            updateToken = await tokens.ReadAsync(item.AccessTokenSecretId, ct);
        }

        LinkTokenResult link;
        try
        {
            link = await source.CreateLinkTokenAsync(
                subject.Id.ToString(),
                Base + "/plaid/webhook",
                updateToken,
                ct
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning("Plaid link token could not be created: {Reason}", ex.Message);
            throw new InvalidOperationException(
                "Could not start linking with Plaid. Try again later."
            );
        }
        var pending = store.Add(
            link.LinkToken,
            caller.PersonId!.Value,
            caller.Login,
            subject.Id,
            DateTimeOffset.UtcNow + PlaidLinkStore.Lifetime,
            reconnectItemId is { Length: > 0 } ? reconnectItemId : null
        );
        await access.LogAsync(caller, subject.Id, "start_plaid_link", "allowed", 0);
        return ($"{Base}/plaid/link?state={pending.State}", subject.Name, pending.ExpiresAt);
    }

    /// <summary>The link token for the hosted page, by state; null when the state is unknown or expired. Does not consume the state.</summary>
    public string? LinkTokenFor(string? state) => store.PeekForPage(state)?.LinkToken;

    /// <summary>Finishes a Link session the browser reports as successful. Never puts a token or secret in the message.</summary>
    public async Task<PlaidCallbackResult> CompleteAsync(
        string? state,
        string? publicToken,
        string? institutionName,
        CancellationToken ct = default
    )
    {
        var pending = store.Take(state);
        if (pending is null)
            return new PlaidCallbackResult(
                PlaidCallbackKind.Expired,
                "This link has expired or was already used. Ask your assistant for a new one."
            );
        // Plaid's update mode (a reconnect) keeps the existing access token valid and needs no public-token exchange.
        var reconnecting = pending.ReconnectItemId is { Length: > 0 };
        if (!reconnecting && string.IsNullOrWhiteSpace(publicToken))
            return new PlaidCallbackResult(
                PlaidCallbackKind.Failed,
                "Linking did not complete. Ask your assistant to start again."
            );

        using var scope = AuditContext.Begin(pending.Login, "remote", Guid.NewGuid().ToString("N"));
        try
        {
            await using (var core = await coreFactory.CreateDbContextAsync(ct))
                if (
                    !await AccessService.CanManageAsync(
                        core,
                        pending.CallerPersonId,
                        pending.SubjectId
                    )
                )
                    return new PlaidCallbackResult(
                        PlaidCallbackKind.Failed,
                        "That link is no longer allowed. Ask your assistant to start again."
                    );

            if (reconnecting)
            {
                await using var existing = await financeFactory.CreateDbContextAsync(ct);
                var broken =
                    await existing
                        .PlaidItems.AsNoTracking()
                        .FirstOrDefaultAsync(
                            i =>
                                i.SubjectId == pending.SubjectId
                                && i.ItemId == pending.ReconnectItemId,
                            ct
                        )
                    ?? throw new InvalidOperationException(
                        "The connection being repaired no longer exists."
                    );
                // The sync sets the item back to active on success, and keeps it flagged if the login still does not work.
                await SyncAsync(broken.Id, ct);
                return new PlaidCallbackResult(
                    PlaidCallbackKind.Connected,
                    "Your bank is signed in again. You can close this tab."
                );
            }

            var exchanged = await source.ExchangePublicTokenAsync(publicToken!, ct);
            var householdId = await access.HouseholdIdAsync();
            await using var db = await financeFactory.CreateDbContextAsync(ct);
            var item = await db.PlaidItems.FirstOrDefaultAsync(
                i => i.ItemId == exchanged.ItemId,
                ct
            );
            if (item is null)
            {
                var secretId = await tokens.CreateAsync(
                    $"Plaid:Item:{exchanged.ItemId}",
                    exchanged.AccessToken,
                    ct
                );
                item = new PlaidItem
                {
                    HouseholdId = householdId,
                    SubjectId = pending.SubjectId,
                    ItemId = exchanged.ItemId,
                    AccessTokenSecretId = secretId,
                    InstitutionName = string.IsNullOrWhiteSpace(institutionName)
                        ? "Bank"
                        : institutionName.Trim(),
                };
                db.PlaidItems.Add(item);
            }
            else
            {
                item.Status = PlaidItem.Active;
                item.LastError = null;
            }
            await db.SaveChangesAsync(ct);
            await SyncAsync(item.Id, ct);
            return new PlaidCallbackResult(
                PlaidCallbackKind.Connected,
                "Your bank is linked. You can close this tab."
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning("Plaid link could not be completed: {Reason}", ex.Message);
            return new PlaidCallbackResult(
                PlaidCallbackKind.Failed,
                "Linking did not finish. Ask your assistant to check the connection."
            );
        }
    }

    // One sync per item at a time (webhooks, the sync tool and a fresh link can all arrive together). The gateway hosts the Finance Lens
    // in one process (ADR-0016), so an in-process lock is enough; the unique (transaction, version) index still guards the data itself.
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _syncLocks = new();

    /// <summary>
    /// Syncs one item to the end of its transactions. Safe to repeat and safe to overlap: calls for the same item run one at a time, every
    /// page is fetched before any transaction is merged (so a failure part-way leaves nothing half-applied), the merge is idempotent, and
    /// the cursor is saved only after the merge has been saved.
    /// </summary>
    public async Task<SyncSummary> SyncAsync(Guid plaidItemId, CancellationToken ct = default)
    {
        var gate = _syncLocks.GetOrAdd(plaidItemId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await SyncLockedAsync(plaidItemId, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<SyncSummary> SyncLockedAsync(Guid plaidItemId, CancellationToken ct)
    {
        await using var db = await financeFactory.CreateDbContextAsync(ct);
        var item = await db.PlaidItems.AsNoTracking().FirstAsync(i => i.Id == plaidItemId, ct);
        var startedAt = DateTimeOffset.UtcNow;
        var actor = AuditContext.Current.Actor;
        try
        {
            var accessToken = await tokens.ReadAsync(item.AccessTokenSecretId, ct);
            var accounts = await source.GetAccountsAsync(accessToken, ct);

            // Fetch every page first. Plaid's guidance is to take the whole run of updates before applying any of it, and a restart
            // (a page after the first failing, or Plaid asking to start over) must find nothing already merged from a half-read snapshot.
            var added = new List<SourceTransaction>();
            var modified = new List<SourceTransaction>();
            var removedIds = new List<string>();
            string? cursor;
            for (var attempt = 0; ; attempt++)
            {
                added.Clear();
                modified.Clear();
                removedIds.Clear();
                cursor = item.Cursor;
                try
                {
                    while (true)
                    {
                        var page = await source.SyncTransactionsAsync(accessToken, cursor, ct);
                        added.AddRange(page.Added);
                        modified.AddRange(page.Modified);
                        removedIds.AddRange(page.RemovedTransactionIds);
                        cursor = page.NextCursor;
                        if (!page.HasMore)
                            break;
                    }
                    break;
                }
                // Plaid asks for a restart from the cursor the run began with, once; nothing has been merged yet.
                catch (FinanceSourceException ex)
                    when (attempt == 0
                        && ex.ErrorCode == FinanceSourceException.MutationDuringPagination
                    ) { }
            }

            // A transaction for an account we have no record of would be skipped by the merge while the cursor moved past it, losing it for
            // good. Accounts can appear (or change id) while a run is paging, so look again once, and fail the run, cursor unmoved, if any
            // are still unknown: the next sync gets the same transactions again.
            if (UnknownAccounts(added, modified, accounts).Count > 0)
            {
                accounts = await source.GetAccountsAsync(accessToken, ct);
                var stillUnknown = UnknownAccounts(added, modified, accounts);
                if (stillUnknown.Count > 0)
                    throw new InvalidOperationException(
                        $"Plaid returned transactions for {stillUnknown.Count} account(s) it did not list. Nothing was merged and the sync will try again."
                    );
            }

            // The provider requests have finished. Take the row lock only while applying this snapshot.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var current = await LockItemAsync(db, plaidItemId, ct);
            if (current is null)
                throw new InvalidOperationException(
                    "The Plaid connection was removed while syncing. Reconnect it before syncing again."
                );
            if (current.Cursor != item.Cursor || current.LastSyncedAt != item.LastSyncedAt)
                return new SyncSummary(current.InstitutionName, 0, 0, 0, current.Status);

            var run = await ingestor.ApplyAsync(
                db,
                item.HouseholdId,
                item.SubjectId,
                item.Id,
                new SyncPage(added, modified, removedIds, cursor!, false),
                accounts,
                actor,
                startedAt,
                ct
            );
            current.Cursor = cursor;
            current.Status = PlaidItem.Active;
            current.LastError = null;
            current.LastSyncedAt = run.FinishedAt;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new SyncSummary(
                current.InstitutionName,
                run.Added,
                run.Modified,
                run.Removed,
                current.Status
            );
        }
        catch (Exception ex)
        {
            var cancelled = ex is OperationCanceledException && ct.IsCancellationRequested;
            var loginRequired =
                ex is FinanceSourceException { ErrorCode: FinanceSourceException.LoginRequired };
            var reason =
                cancelled
                    ? "The transaction sync was cancelled. Retry to continue from the last committed cursor."
                : loginRequired
                    ? "Plaid reported ITEM_LOGIN_REQUIRED. Reconnect this bank to resume sync."
                : $"Transaction sync failed ({ex.GetType().Name}). Check provider and database availability, then retry from the last committed cursor.";
            var attemptId = Guid.NewGuid();
            reason += $" Reference {attemptId:D} in the Gateway log.";
            ex.Data[SyncFailureMessageKey] = reason;
            Log.Warning(
                "Plaid sync attempt {SyncAttemptId} failed: {Reason}. Diagnostic: {Diagnostic}",
                attemptId,
                reason,
                DescribeSyncFailure(ex)
            );
            try
            {
                await using var failureDb = await financeFactory.CreateDbContextAsync();
                await using var failureTransaction =
                    await failureDb.Database.BeginTransactionAsync();
                var current = await LockItemAsync(failureDb, plaidItemId, CancellationToken.None);
                if (current is not null)
                {
                    // A later successful sync owns the current status, even if another attempt failed.
                    if (
                        !cancelled
                        && current.Cursor == item.Cursor
                        && current.LastSyncedAt == item.LastSyncedAt
                    )
                    {
                        current.LastError = reason;
                        if (loginRequired)
                            current.Status = PlaidItem.NeedsReconnect;
                    }
                    failureDb.IngestRuns.Add(
                        new IngestRun
                        {
                            Id = attemptId,
                            HouseholdId = current.HouseholdId,
                            SubjectId = current.SubjectId,
                            PlaidItemId = current.Id,
                            Actor = actor,
                            StartedAt = startedAt,
                            FinishedAt = DateTimeOffset.UtcNow,
                            Outcome = cancelled ? "cancelled" : "failed",
                            Warnings = JsonSerializer.Serialize(
                                new[] { reason, DescribeSyncFailure(ex) }
                            ),
                        }
                    );
                    await failureDb.SaveChangesAsync();
                    await failureTransaction.CommitAsync();
                }
            }
            catch (Exception historyError)
            {
                Log.Warning(
                    "Plaid sync attempt {SyncAttemptId} could not save failure history ({Diagnostic}). Check database connectivity and access.",
                    attemptId,
                    DescribeSyncFailure(historyError)
                );
            }
            throw;
        }
    }

    private const string SyncFailureMessageKey = "GuardianEye.Plaid.SyncFailureMessage";

    internal static bool HasRecordedSyncFailure(Exception ex) =>
        ex is not OperationCanceledException && ex.Data.Contains(SyncFailureMessageKey);

    internal static string GetSafeSyncFailure(Exception ex) =>
        ex.Data[SyncFailureMessageKey] as string
        ?? $"Transaction sync could not start ({DescribeSyncFailure(ex)}). Check the Gateway log and database access before retrying.";

    private static string DescribeSyncFailure(Exception ex)
    {
        if ((ex as PostgresException ?? ex.GetBaseException() as PostgresException) is { } pg)
        {
            var constraint = pg.ConstraintName;
            return SafeIdentifier(constraint)
                ? $"PostgreSQL {pg.SqlState} constraint {constraint}"
                : $"PostgreSQL {pg.SqlState}";
        }
        if (ex is FinanceSourceException source && SafeIdentifier(source.ErrorCode))
            return $"Plaid {source.ErrorCode}";
        return ex.GetType().Name;

        static bool SafeIdentifier(string? value) =>
            value is { Length: > 0 and <= 63 }
            && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    private static async Task<PlaidItem?> LockItemAsync(
        FinanceDbContext db,
        Guid itemId,
        CancellationToken ct
    )
    {
        var rows = await db
            .PlaidItems.FromSql(
                $"""SELECT * FROM finance.plaid_item WHERE "Id" = {itemId} FOR UPDATE"""
            )
            .ToListAsync(ct);
        return rows.SingleOrDefault();
    }

    private static List<string> UnknownAccounts(
        List<SourceTransaction> added,
        List<SourceTransaction> modified,
        IReadOnlyList<SourceAccount> accounts
    )
    {
        var known = accounts.Select(a => a.AccountId).ToHashSet();
        return added
            .Concat(modified)
            .Select(t => t.AccountId)
            .Where(id => !known.Contains(id))
            .Distinct()
            .ToList();
    }

    /// <summary>Syncs every active item belonging to a person the caller may read (the sync_finance_item tool).</summary>
    public async Task<List<SyncSummary>> SyncPersonAsync(
        string? person,
        string? institution,
        CancellationToken ct = default
    )
    {
        var (subject, caller) = await access.ResolveAsync(person, "sync_finance_item");
        await using var db = await financeFactory.CreateDbContextAsync(ct);
        var items = await db
            .PlaidItems.AsNoTracking()
            .Where(i => i.SubjectId == subject.Id)
            .ToListAsync(ct);
        if (institution is { Length: > 0 })
            items = items
                .Where(i =>
                    i.InstitutionName.Contains(institution, StringComparison.OrdinalIgnoreCase)
                )
                .ToList();
        var results = new List<SyncSummary>();
        foreach (var item in items)
            results.Add(await SyncAsync(item.Id, ct));
        await access.LogReadAsync(caller, subject.Id, "sync_finance_item", results.Count);
        return results;
    }

    /// <summary>
    /// Handles a Plaid webhook. Returns false (and does nothing) when the signature is not Plaid's. A SYNC_UPDATES_AVAILABLE starts a
    /// sync in the background so Plaid's request returns quickly; a login-required error marks the item for reconnecting.
    /// </summary>
    public async Task<bool> HandleWebhookAsync(
        string body,
        string? verificationJwt,
        CancellationToken ct = default
    )
    {
        if (!await verifier.VerifyAsync(verificationJwt, body, ct))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var type = root.TryGetProperty("webhook_type", out var t) ? t.GetString() : null;
            var code = root.TryGetProperty("webhook_code", out var c) ? c.GetString() : null;
            var itemId = root.TryGetProperty("item_id", out var i) ? i.GetString() : null;
            if (itemId is null)
                return true;

            await using var db = await financeFactory.CreateDbContextAsync(ct);
            var item = await db.PlaidItems.FirstOrDefaultAsync(x => x.ItemId == itemId, ct);
            if (item is null)
                return true;

            if (type == "TRANSACTIONS" && code == "SYNC_UPDATES_AVAILABLE")
            {
                var id = item.Id;
                _ = Task.Run(async () =>
                {
                    using var scope = AuditContext.Begin(
                        "plaid-webhook",
                        "remote",
                        Guid.NewGuid().ToString("N")
                    );
                    try
                    {
                        await SyncAsync(id, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        // The webhook is already acknowledged. The failure is on the item (LastError) and PlaidSyncRetryService retries it.
                        Log.Warning(
                            "Webhook-triggered sync failed for item {ItemId}: {Reason}",
                            id,
                            GetSafeSyncFailure(ex)
                        );
                    }
                });
            }
            else if (
                type == "ITEM"
                && (
                    code == "PENDING_EXPIRATION"
                    || code == "PENDING_DISCONNECT"
                    || code == "LOGIN_REPAIRED"
                    || code == "ERROR"
                )
            )
            {
                if (code == "LOGIN_REPAIRED")
                {
                    item.Status = PlaidItem.Active;
                    item.LastError = null;
                }
                else
                    item.Status = PlaidItem.NeedsReconnect;
                await db.SaveChangesAsync(ct);
            }
        }
        catch (JsonException ex)
        {
            Log.Warning("Plaid webhook body was not understood: {Reason}", ex.Message);
        }
        return true;
    }
}
