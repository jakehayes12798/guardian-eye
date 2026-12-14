using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Gateway;
using GuardianEye.Lens.Finance;
using GuardianEye.Lens.Finance.Interfaces;
using GuardianEye.Lens.Finance.Models;
using GuardianEye.Lens.Finance.Services;
using GuardianEye.Lens.Finance.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GuardianEye.Tests;

/// <summary>A scripted <see cref="IFinanceSource">IFinanceSource</see>: no test ever calls Plaid.</summary>
public sealed class FakeFinanceSource : IFinanceSource
{
    public List<SourceAccount> Accounts { get; } = [];

    /// <summary>When not empty, what <c>GetAccountsAsync</c> returns from its second call on (an account appearing mid-sync).</summary>
    public List<SourceAccount> LateAccounts { get; } = [];
    public int AccountCalls { get; set; }
    public Queue<SyncPage> Pages { get; } = new();
    public List<string?> CursorsSeen { get; } = [];
    public Exception? SyncFailure { get; set; }

    /// <summary>1-based number of the <c>SyncTransactionsAsync</c> call that throws <see cref="FailOnCallWith">FailOnCallWith</see>, once; 0 for none.</summary>
    public int FailOnCall { get; set; }
    public Exception? FailOnCallWith { get; set; }
    public int Calls { get; set; }

    /// <summary>Held open on each sync call so two overlapping syncs actually overlap.</summary>
    public TimeSpan Delay { get; set; }
    public WebhookKey? Key { get; set; }

    public Task<LinkTokenResult> CreateLinkTokenAsync(
        string clientUserId,
        string webhookUrl,
        string? updateModeAccessToken,
        CancellationToken ct
    ) =>
        Task.FromResult(
            new LinkTokenResult(
                "link-sandbox-" + Guid.NewGuid().ToString("N"),
                DateTimeOffset.UtcNow.AddMinutes(30)
            )
        );

    public Task<ExchangeResult> ExchangePublicTokenAsync(
        string publicToken,
        CancellationToken ct
    ) =>
        Task.FromResult(
            new ExchangeResult(
                "access-sandbox-" + Guid.NewGuid().ToString("N"),
                "item-" + Guid.NewGuid().ToString("N")[..10],
                null
            )
        );

    public Task<IReadOnlyList<SourceAccount>> GetAccountsAsync(
        string accessToken,
        CancellationToken ct
    )
    {
        AccountCalls++;
        var list = AccountCalls > 1 && LateAccounts.Count > 0 ? LateAccounts : Accounts;
        return Task.FromResult<IReadOnlyList<SourceAccount>>(list.ToList());
    }

    public async Task<SyncPage> SyncTransactionsAsync(
        string accessToken,
        string? cursor,
        CancellationToken ct
    )
    {
        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, ct);
        Calls++;
        CursorsSeen.Add(cursor);
        if (SyncFailure is { } failure)
            throw failure;
        if (FailOnCall == Calls && FailOnCallWith is { } once)
            throw once;
        return Pages.Dequeue();
    }

    /// <summary>Puts the fake back to a known state; the instance is shared by every test.</summary>
    public void Reset(params SourceAccount[] accounts)
    {
        Accounts.Clear();
        Accounts.AddRange(accounts);
        LateAccounts.Clear();
        AccountCalls = 0;
        Pages.Clear();
        CursorsSeen.Clear();
        SyncFailure = null;
        FailOnCall = 0;
        FailOnCallWith = null;
        Calls = 0;
        Delay = TimeSpan.Zero;
    }

    public Task<WebhookKey> GetWebhookKeyAsync(string keyId, CancellationToken ct) =>
        Task.FromResult(Key ?? throw new InvalidOperationException("no key"));
}

public sealed class FakeTokenStore : IPlaidTokenStore
{
    private readonly ConcurrentDictionary<string, string> _secrets = new();

    public Task<string> CreateAsync(string name, string value, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString();
        _secrets[id] = value;
        return Task.FromResult(id);
    }

    public Task<string> ReadAsync(string secretId, CancellationToken ct) =>
        Task.FromResult(_secrets[secretId]);
}

/// <summary>Finance Lens: idempotent sync (ADR-0009), cursor handling, access isolation (ADR-0017) and webhook verification. Fixtures are synthetic.</summary>
[Collection("db")]
public class FinanceTests(DbFixture fx)
{
    private static string Uid(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>
    /// Runs DDL whose only variable parts are identifiers and literals generated from a <see cref="Guid">Guid</see> inside the test.
    /// DDL cannot take query parameters, and no caller or stored value reaches this method.
    /// </summary>
    /// <param name="db">The Finance context whose connection runs the statement.</param>
    /// <param name="sql">The statement, built only from test-generated values.</param>
    private static Task ExecuteGeneratedSqlAsync(FinanceDbContext db, string sql) =>
        db.Database.ExecuteSqlRawAsync(sql);

    private static SourceTransaction Txn(
        string id,
        string accountId,
        decimal amount = 12.34m,
        string name = "Coffee",
        bool pending = false
    ) =>
        new(
            id,
            accountId,
            amount,
            "USD",
            new DateOnly(2026, 12, 1),
            null,
            name,
            name,
            "FOOD_AND_DRINK",
            "FOOD_AND_DRINK_COFFEE",
            pending
        );

    private static SourceAccount Account(string id) =>
        new(id, "Checking " + id, null, "0000", "depository", "checking", 100m, 90m, "USD");

    private static SyncPage Page(
        IEnumerable<SourceTransaction>? added = null,
        IEnumerable<SourceTransaction>? modified = null,
        IEnumerable<string>? removed = null,
        string next = "cursor-1",
        bool more = false
    ) =>
        new(
            (added ?? []).ToList(),
            (modified ?? []).ToList(),
            (removed ?? []).ToList(),
            next,
            more
        );

    /// <summary>A person with one linked item whose access token is in the fake vault.</summary>
    private async Task<(
        (Guid Id, string Login, string Name) Person,
        PlaidItem Item,
        string AccountId
    )> LinkedPerson()
    {
        var person = fx.NewPerson();
        var secretId = await fx.Get<FakeTokenStore>().CreateAsync("t", "access-token", default);
        await using var db = fx.Finance();
        var item = new PlaidItem
        {
            HouseholdId = fx.HouseholdId,
            SubjectId = person.Id,
            ItemId = Uid("item"),
            AccessTokenSecretId = secretId,
            InstitutionName = Uid("Bank"),
        };
        db.PlaidItems.Add(item);
        await db.SaveChangesAsync();
        return (person, item, Uid("acc"));
    }

    private async Task<IngestRun> Ingest(
        PlaidItem item,
        SyncPage page,
        params SourceAccount[] accounts
    ) =>
        await fx.Get<FinanceIngestor>()
            .RunAsync(item.HouseholdId, item.SubjectId, item.Id, page, accounts, "test", default);

    /// <summary>Checks spending filters, currency separation, merchant aggregation, and month boundaries.</summary>
    [DbFact]
    public async Task Spending_summary_uses_only_current_posted_outflows_in_the_requested_months()
    {
        var (person, item, acc) = await LinkedPerson();
        var corrected = Uid("corrected");
        var removed = Uid("removed");
        await Ingest(
            item,
            Page(
                added:
                [
                    Txn(corrected, acc, 99m, "Example Cafe"),
                    Txn(Uid("same-merchant"), acc, 5m, " example cafe "),
                    Txn(Uid("uncategorized"), acc, 2m) with
                    {
                        CategoryPrimary = null,
                        MerchantName = null,
                    },
                    Txn(removed, acc, 80m),
                    Txn(Uid("pending"), acc, 40m, pending: true),
                    Txn(Uid("refund"), acc, -2m),
                    Txn(Uid("transfer"), acc, 60m) with
                    {
                        CategoryPrimary = "TRANSFER_OUT",
                    },
                    Txn(Uid("card"), acc, 70m) with
                    {
                        CategoryDetailed = "LOAN_PAYMENTS_CREDIT_CARD_PAYMENT",
                    },
                    Txn(Uid("eur"), acc, 8m) with
                    {
                        IsoCurrencyCode = "EUR",
                    },
                    Txn(Uid("unknown"), acc, 90m) with
                    {
                        IsoCurrencyCode = null,
                    },
                    Txn(Uid("previous"), acc, 3m, "Example Cafe") with
                    {
                        Date = new DateOnly(2026, 11, 30),
                    },
                    Txn(Uid("after"), acc, 200m) with
                    {
                        Date = new DateOnly(2027, 1, 1),
                    },
                ]
            ),
            Account(acc)
        );
        await Ingest(
            item,
            Page(modified: [Txn(corrected, acc, 10m, "Example Cafe")], removed: [removed]),
            Account(acc)
        );
        var tools = fx.Get<FinanceTools>();

        using var who = DbFixture.As(person.Login);
        using var response = JsonDocument.Parse(
            await tools.GetSpendingSummary("2026-11", "2026-12")
        );
        var result = response.RootElement;
        var months = result.GetProperty("months");
        Assert.Equal(3, months.GetArrayLength());
        Assert.Equal(1, result.GetProperty("missingCurrencyCount").GetInt32());

        Assert.Equal("2026-11", months[0].GetProperty("month").GetString());
        Assert.Equal(3m, months[0].GetProperty("total").GetDecimal());
        Assert.Equal("EUR", months[1].GetProperty("currency").GetString());
        Assert.Equal(8m, months[1].GetProperty("total").GetDecimal());

        var december = months[2];
        Assert.Equal("2026-12", december.GetProperty("month").GetString());
        Assert.Equal("USD", december.GetProperty("currency").GetString());
        Assert.Equal(17m, december.GetProperty("total").GetDecimal());
        Assert.Equal(3, december.GetProperty("transactionCount").GetInt32());
        var merchant = Assert.Single(december.GetProperty("topMerchants").EnumerateArray());
        Assert.Equal(15m, merchant.GetProperty("amount").GetDecimal());
        Assert.Equal(2, merchant.GetProperty("count").GetInt32());
        var categories = december.GetProperty("categories");
        Assert.Equal("FOOD_AND_DRINK", categories[0].GetProperty("category").GetString());
        Assert.Equal("Uncategorized", categories[1].GetProperty("category").GetString());

        using var empty = JsonDocument.Parse(await tools.GetSpendingSummary("2026-10"));
        Assert.Empty(empty.RootElement.GetProperty("months").EnumerateArray());
    }

    /// <summary>Checks the public tool rejects invalid month formats and unsafe ranges before querying.</summary>
    [Theory]
    [InlineData("2026-00", null, "yyyy-MM")]
    [InlineData("2026-1", null, "yyyy-MM")]
    [InlineData("2026-01", "2026-01-02", "yyyy-MM")]
    [InlineData("2026-12", "2026-11", "12 months")]
    [InlineData("2026-01", "2027-01", "12 months")]
    public async Task Spending_summary_validates_range(
        string start,
        string? end,
        string expectedMessage
    )
    {
        var tools = new FinanceTools(null!, null!);
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            tools.GetSpendingSummary(start, end)
        );
        Assert.Contains(expectedMessage, error.Message);
    }

    /// <summary>Checks Gateway read-only approval and denies another person's summary without a grant.</summary>
    [DbFact]
    public async Task Spending_summary_respects_finance_access_and_gateway_policy()
    {
        Assert.True(GatewayPolicy.Allows("read", "get_spending_summary"));
        Assert.False(GatewayPolicy.Allows(null, "get_spending_summary"));
        var owner = fx.NewPerson();
        var stranger = fx.NewPerson();
        var tools = fx.Get<FinanceTools>();
        using var who = DbFixture.As(stranger.Login);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            tools.GetSpendingSummary("2026-12", person: owner.Id.ToString())
        );
    }

    [DbFact]
    public async Task Replaying_the_same_page_adds_nothing()
    {
        var (_, item, acc) = await LinkedPerson();
        var firstId = Uid("t1");
        var secondId = Uid("t2");
        var page = Page(added: [Txn(firstId, acc), Txn(secondId, acc)]);

        var first = await Ingest(item, page, Account(acc));
        var second = await Ingest(item, page, Account(acc));

        Assert.Equal(2, first.Added);
        Assert.Equal(0, second.Added);
        await using var db = fx.Finance();
        Assert.Equal(2, await db.Transactions.CountAsync(t => t.SubjectId == item.SubjectId));
        await using var core = fx.Core();
        Assert.Contains(core.FactClaims, c =>
            c.SubjectId == item.SubjectId && c.FactKey == $"transaction|{firstId}"
        );
        Assert.Contains(core.FactClaims, c =>
            c.SubjectId == item.SubjectId && c.FactKey == $"transaction|{secondId}"
        );
    }

    [DbFact]
    public async Task A_modified_transaction_keeps_its_old_version_and_a_replay_changes_nothing()
    {
        var (_, item, acc) = await LinkedPerson();
        var id = Uid("t");
        await Ingest(item, Page(added: [Txn(id, acc, 10m, pending: true)]), Account(acc));
        var modified = Page(modified: [Txn(id, acc, 10m, pending: false)]);

        var first = await Ingest(item, modified, Account(acc));
        var replay = await Ingest(item, modified, Account(acc));

        Assert.Equal(1, first.Modified);
        Assert.Equal(0, replay.Modified);
        await using var db = fx.Finance();
        var rows = await db
            .Transactions.Where(t => t.PlaidTransactionId == id)
            .OrderBy(t => t.Version)
            .ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.False(rows[0].IsCurrent);
        Assert.NotNull(rows[0].SupersededAt);
        Assert.True(rows[0].Pending);
        Assert.True(rows[1].IsCurrent);
        Assert.False(rows[1].Pending);
    }

    /// <summary>A reasserted historical account value becomes effective after a same-source change.</summary>
    [DbFact]
    public async Task A_same_source_value_that_returns_after_change_becomes_effective_again()
    {
        var person = fx.NewPerson("SyntheticFinanceClaimSubject");
        await using var core = fx.Core();
        const string key = "account|synthetic-account";
        var first = await FactClaims.AssertAsync(
            core,
            fx.HouseholdId,
            person.Id,
            "finance",
            key,
            "{\"balance\":100}",
            "portal",
            "portal:synthetic-account",
            assertedAt: DateTimeOffset.UtcNow.AddMinutes(-2)
        );
        await FactClaims.AssertAsync(
            core,
            fx.HouseholdId,
            person.Id,
            "finance",
            key,
            "{\"balance\":80}",
            "portal",
            "portal:synthetic-account",
            assertedAt: DateTimeOffset.UtcNow.AddMinutes(-1)
        );
        var returned = await FactClaims.AssertAsync(
            core,
            fx.HouseholdId,
            person.Id,
            "finance",
            key,
            "{\"balance\":100}",
            "portal",
            "portal:synthetic-account"
        );

        Assert.NotEqual(first.Claim.Id, returned.Claim.Id);
        Assert.True(returned.Claim.IsEffective);
        Assert.Null(returned.Conflict);
    }

    [DbFact]
    public async Task A_removed_transaction_is_no_longer_current_but_is_kept()
    {
        var (_, item, acc) = await LinkedPerson();
        var id = Uid("t");
        await Ingest(item, Page(added: [Txn(id, acc)]), Account(acc));
        var removal = Page(removed: [id]);

        var first = await Ingest(item, removal, Account(acc));
        var replay = await Ingest(item, removal, Account(acc));

        Assert.Equal(1, first.Removed);
        Assert.Equal(0, replay.Removed);
        await using var db = fx.Finance();
        var row = await db.Transactions.SingleAsync(t => t.PlaidTransactionId == id);
        Assert.False(row.IsCurrent);
        Assert.NotNull(row.SupersededAt);
        await using var core = fx.Core();
        var claims = await core
            .FactClaims.Where(c =>
                c.SubjectId == item.SubjectId && c.FactKey == $"transaction|{id}"
            )
            .ToListAsync();
        Assert.DoesNotContain(claims, c => c.IsEffective);
        Assert.Single(claims, c => c.ClaimStatus == "stopped");
    }

    /// <summary>Removing a modified transaction stops its latest claim while retaining earlier versions.</summary>
    [DbFact]
    public async Task Removing_a_modified_transaction_stops_its_effective_claim()
    {
        var (_, item, acc) = await LinkedPerson();
        var id = Uid("t");
        await Ingest(item, Page(added: [Txn(id, acc, 10m, pending: true)]), Account(acc));
        await Ingest(item, Page(modified: [Txn(id, acc, 15m, pending: false)]), Account(acc));

        Guid effectiveBeforeRemoval;
        await using (var core = fx.Core())
        {
            effectiveBeforeRemoval = await core
                .FactClaims.Where(c =>
                    c.SubjectId == item.SubjectId
                    && c.Lens == "finance"
                    && c.FactKey == $"transaction|{id}"
                    && c.IsEffective
                )
                .Select(c => c.Id)
                .SingleAsync();
        }

        var removal = await Ingest(item, Page(removed: [id]), Account(acc));

        Assert.Equal(1, removal.Removed);
        await using var db = fx.Finance();
        var transactionVersions = await db
            .Transactions.Where(t => t.PlaidTransactionId == id)
            .ToListAsync();
        Assert.NotEmpty(transactionVersions);
        Assert.DoesNotContain(transactionVersions, t => t.IsCurrent);
        await using var finalCore = fx.Core();
        var claims = await finalCore
            .FactClaims.Where(c =>
                c.SubjectId == item.SubjectId
                && c.Lens == "finance"
                && c.FactKey == $"transaction|{id}"
            )
            .ToListAsync();
        Assert.DoesNotContain(claims, c => c.IsEffective);
        Assert.Contains(claims, c =>
            c.ClaimStatus == "stopped" && c.SupersedesId == effectiveBeforeRemoval
        );
        Assert.Equal(2, claims.Count(c => c.ClaimStatus == "active"));
    }

    [DbFact]
    public async Task Sync_saves_the_cursor_only_after_every_page_and_resumes_from_it()
    {
        var (_, item, acc) = await LinkedPerson();
        var source = fx.Get<FakeFinanceSource>();
        source.Accounts.Clear();
        source.Accounts.Add(Account(acc));
        source.CursorsSeen.Clear();
        source.SyncFailure = null;
        source.Pages.Enqueue(Page(added: [Txn(Uid("t1"), acc)], next: "c1", more: true));
        source.Pages.Enqueue(Page(added: [Txn(Uid("t2"), acc)], next: "c2", more: false));

        using (DbFixture.As("local"))
        {
            var summary = await fx.Get<PlaidWebLink>().SyncAsync(item.Id);
            Assert.Equal(2, summary.Added);
        }

        await using (var db = fx.Finance())
        {
            var saved = await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id);
            Assert.Equal("c2", saved.Cursor);
            Assert.NotNull(saved.LastSyncedAt);
        }
        Assert.Equal(new string?[] { null, "c1" }, source.CursorsSeen);

        source.CursorsSeen.Clear();
        source.Pages.Enqueue(Page(next: "c3"));
        using (DbFixture.As("local"))
            await fx.Get<PlaidWebLink>().SyncAsync(item.Id);
        Assert.Equal(new string?[] { "c2" }, source.CursorsSeen);
    }

    [DbFact]
    public async Task A_sync_that_fails_on_a_later_page_merges_nothing_and_keeps_the_old_cursor()
    {
        var (person, item, acc) = await LinkedPerson();
        var source = fx.Get<FakeFinanceSource>();
        source.Reset(Account(acc));
        source.Pages.Enqueue(Page(added: [Txn(Uid("t1"), acc)], next: "c1", more: true));
        source.FailOnCall = 2;
        source.FailOnCallWith = new InvalidOperationException("the network dropped");

        using (DbFixture.As("local"))
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                fx.Get<PlaidWebLink>().SyncAsync(item.Id)
            );

        await using var db = fx.Finance();
        Assert.Equal(0, await db.Transactions.CountAsync(t => t.SubjectId == person.Id));
        var saved = await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id);
        Assert.Null(saved.Cursor);
        Assert.Equal(PlaidItem.Active, saved.Status);
        var failedRun = await db.IngestRuns.SingleAsync(r => r.PlaidItemId == item.Id);
        Assert.Equal("failed", failedRun.Outcome);
        Assert.NotNull(failedRun.FinishedAt);
        Assert.Equal(0, failedRun.Added);
        Assert.DoesNotContain("the network dropped", failedRun.Warnings);
        source.Reset();
    }

    [DbFact]
    public async Task FailedCursorWriteRollsBackTransactionsAndClaims()
    {
        var (person, item, account) = await LinkedPerson();
        var source = fx.Get<FakeFinanceSource>();
        var transactionId = Uid("rollback");
        var rejected = $"reject_{Guid.NewGuid():N}";
        source.Reset(Account(account));
        source.Pages.Enqueue(Page(added: [Txn(transactionId, account)], next: rejected));
        await using var db = fx.Finance();
        // The constraint name and value are both generated from one GUID and affect only this test.
        await ExecuteGeneratedSqlAsync(
            db,
            $"""ALTER TABLE finance.plaid_item ADD CONSTRAINT {rejected} CHECK ("Cursor" <> '{rejected}') NOT VALID"""
        );
        try
        {
            using (DbFixture.As("local"))
                await Assert.ThrowsAsync<DbUpdateException>(() =>
                    fx.Get<PlaidWebLink>().SyncAsync(item.Id)
                );
            Assert.False(await db.Transactions.AnyAsync(t => t.SubjectId == person.Id));
            Assert.False(await db.Accounts.AnyAsync(a => a.PlaidItemId == item.Id));
            Assert.Null(
                (await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id)).Cursor
            );
            var failed = await db.IngestRuns.SingleAsync(r => r.PlaidItemId == item.Id);
            Assert.Equal("failed", failed.Outcome);
            Assert.Contains("PostgreSQL 23514 constraint " + rejected, failed.Warnings);
            var savedItem = await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id);
            Assert.Contains(failed.Id.ToString("D"), savedItem.LastError);
            await using var core = fx.Core();
            Assert.False(
                await core.FactClaims.AnyAsync(c =>
                    c.SubjectId == person.Id && c.FactKey == $"transaction|{transactionId}"
                )
            );
        }
        finally
        {
            await ExecuteGeneratedSqlAsync(
                db,
                $"ALTER TABLE finance.plaid_item DROP CONSTRAINT {rejected}"
            );
            source.Reset();
        }
    }

    [DbFact]
    public async Task A_transaction_for_an_unlisted_account_fails_the_sync_without_moving_the_cursor()
    {
        var (person, item, acc) = await LinkedPerson();
        var source = fx.Get<FakeFinanceSource>();
        source.Reset(Account(acc));
        source.Pages.Enqueue(Page(added: [Txn(Uid("t"), Uid("other-acc"))], next: "c1"));

        using (DbFixture.As("local"))
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                fx.Get<PlaidWebLink>().SyncAsync(item.Id)
            );

        await using var db = fx.Finance();
        Assert.Equal(0, await db.Transactions.CountAsync(t => t.SubjectId == person.Id));
        Assert.Null((await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id)).Cursor);
        source.Reset();
    }

    [DbFact]
    public async Task An_account_that_appears_while_paging_is_picked_up_before_merging()
    {
        var (person, item, acc) = await LinkedPerson();
        var late = Uid("late-acc");
        var source = fx.Get<FakeFinanceSource>();
        source.Reset(Account(acc));
        source.LateAccounts.AddRange([Account(acc), Account(late)]);
        source.Pages.Enqueue(Page(added: [Txn(Uid("t"), late)], next: "c1"));

        using (DbFixture.As("local"))
            Assert.Equal(1, (await fx.Get<PlaidWebLink>().SyncAsync(item.Id)).Added);

        await using var db = fx.Finance();
        Assert.Equal(1, await db.Transactions.CountAsync(t => t.SubjectId == person.Id));
        Assert.Equal(
            "c1",
            (await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id)).Cursor
        );
        source.Reset();
    }

    [DbFact]
    public async Task Every_sync_and_balance_change_is_written_to_the_append_only_change_log()
    {
        var (person, item, acc) = await LinkedPerson();
        using (DbFixture.As("tester"))
        {
            await Ingest(item, Page(added: [Txn(Uid("t"), acc)]), Account(acc));
            var moved = new SourceAccount(
                acc,
                "Checking",
                null,
                "0000",
                "depository",
                "checking",
                55m,
                50m,
                "USD"
            );
            await Ingest(item, Page(), moved);
        }

        await using var db = fx.Finance();
        var log = await db
            .ChangeLog.AsNoTracking()
            .Where(c => c.SubjectId == person.Id)
            .OrderBy(c => c.At)
            .ToListAsync();
        Assert.Equal(2, log.Count(c => c.Action == "sync"));
        var balance = Assert.Single(log, c => c.Action == "balance");
        Assert.Contains("100", balance.Before);
        Assert.Contains("55", balance.After);
        Assert.All(log, c => Assert.Equal("test", c.Origin));
        // The table is append-only: the trigger refuses an edit.
        await Assert.ThrowsAnyAsync<Exception>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE finance.change_log SET \"Actor\" = 'x'")
        );
    }

    [DbFact]
    public async Task The_scheduled_pass_retries_a_failed_item_with_backoff_and_catches_a_stale_one()
    {
        var (person, item, acc) = await LinkedPerson();
        var source = fx.Get<FakeFinanceSource>();
        source.Reset(Account(acc));
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var retry = new PlaidSyncRetryService(
            fx.Get<PlaidWebLink>(),
            fx.Get<IDbContextFactory<FinanceDbContext>>(),
            clock
        );

        // Never synced: due. The first attempt fails, so the item is flagged and backed off.
        source.FailOnCall = 1;
        source.FailOnCallWith = new InvalidOperationException("the network dropped");
        using (DbFixture.As("local"))
        {
            Assert.Equal(1, await retry.RunOnceAsync(item.Id));
            Assert.Equal(0, await retry.RunOnceAsync(item.Id));
        }
        await using (var db = fx.Finance())
            Assert.NotNull(
                (await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id)).LastError
            );

        // After the backoff it is tried again and, succeeding, is healthy and not due.
        clock.Now += PlaidSyncRetryService.Interval + TimeSpan.FromSeconds(1);
        source.Pages.Enqueue(Page(added: [Txn(Uid("t"), acc)], next: "c1"));
        using (DbFixture.As("local"))
        {
            Assert.Equal(1, await retry.RunOnceAsync(item.Id));
            Assert.Equal(0, await retry.RunOnceAsync(item.Id));
        }
        await using (var db = fx.Finance())
        {
            var saved = await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id);
            Assert.Null(saved.LastError);
            Assert.Equal("c1", saved.Cursor);
            Assert.Equal(1, await db.Transactions.CountAsync(t => t.SubjectId == person.Id));
        }

        // A day later with no webhook in between it is synced anyway.
        clock.Now += PlaidSyncRetryService.StaleAfter + TimeSpan.FromMinutes(1);
        source.Pages.Enqueue(Page(next: "c2"));
        using (DbFixture.As("local"))
            Assert.Equal(1, await retry.RunOnceAsync(item.Id));
        source.Reset();
    }

    [DbFact]
    public async Task A_restart_Plaid_asks_for_ends_with_the_restarted_content_not_the_first_read()
    {
        var (person, item, acc) = await LinkedPerson();
        var id = Uid("t");
        var source = fx.Get<FakeFinanceSource>();
        source.Reset(Account(acc));
        // First read of the snapshot, then Plaid reports the data changed mid-run and the restart returns it corrected.
        source.Pages.Enqueue(Page(added: [Txn(id, acc, 5m, "Stale")], next: "c1", more: true));
        source.Pages.Enqueue(Page(added: [Txn(id, acc, 7m, "Fixed")], next: "c1", more: true));
        source.Pages.Enqueue(Page(next: "c2"));
        source.FailOnCall = 2;
        source.FailOnCallWith = new FinanceSourceException(
            FinanceSourceException.MutationDuringPagination,
            "Plaid returned TRANSACTIONS_SYNC_MUTATION_DURING_PAGINATION"
        );

        using (DbFixture.As("local"))
            await fx.Get<PlaidWebLink>().SyncAsync(item.Id);

        await using var db = fx.Finance();
        var row = await db.Transactions.SingleAsync(t => t.SubjectId == person.Id);
        Assert.Equal(7m, row.Amount);
        Assert.Equal("Fixed", row.Name);
        Assert.Equal(
            "c2",
            (await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id)).Cursor
        );
        Assert.Equal(new string?[] { null, "c1", null, "c1" }, source.CursorsSeen);
        source.Reset();
    }

    [DbFact]
    public async Task Two_overlapping_syncs_of_one_item_run_one_after_the_other()
    {
        var (_, item, acc) = await LinkedPerson();
        var source = fx.Get<FakeFinanceSource>();
        source.Reset(Account(acc));
        source.Delay = TimeSpan.FromMilliseconds(150);
        source.Pages.Enqueue(Page(added: [Txn(Uid("t1"), acc)], next: "c1"));
        source.Pages.Enqueue(Page(next: "c2"));

        using (DbFixture.As("local"))
        {
            var web = fx.Get<PlaidWebLink>();
            var both = await Task.WhenAll(web.SyncAsync(item.Id), web.SyncAsync(item.Id));
            Assert.Equal(1, both.Sum(b => b.Added));
        }

        // Without the lock both would have started from the same (empty) cursor.
        Assert.Equal(new string?[] { null, "c1" }, source.CursorsSeen);
        await using var db = fx.Finance();
        Assert.Equal(
            "c2",
            (await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id)).Cursor
        );
        source.Reset();
    }

    [Fact]
    public async Task Plaid_error_responses_become_exceptions_that_carry_Plaids_code()
    {
        var handler = new StubHandler(
            System.Net.HttpStatusCode.BadRequest,
            """{"error_type":"ITEM_ERROR","error_code":"ITEM_LOGIN_REQUIRED","error_message":"the login details of this item have changed","display_message":null,"request_id":"req-1"}"""
        );
        var client = new Going.Plaid.PlaidClient(
            Going.Plaid.Environment.Sandbox,
            "s",
            "c",
            null,
            new StubHttpClientFactory(handler)
        );
        var plaid = new PlaidFinanceSource(new Lazy<Going.Plaid.PlaidClient>(client));

        var ex = await Assert.ThrowsAsync<FinanceSourceException>(() =>
            plaid.SyncTransactionsAsync("access-token", null, default)
        );
        Assert.Equal(FinanceSourceException.LoginRequired, ex.ErrorCode);
        Assert.DoesNotContain("access-token", ex.Message);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler(System.Net.HttpStatusCode status, string body)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(status)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                }
            );
    }

    [DbFact]
    public async Task A_failed_sync_keeps_earlier_data_and_flags_a_login_that_needs_repair()
    {
        var (person, item, acc) = await LinkedPerson();
        await Ingest(item, Page(added: [Txn(Uid("t"), acc)]), Account(acc));
        var source = fx.Get<FakeFinanceSource>();
        source.Accounts.Clear();
        source.Accounts.Add(Account(acc));
        source.SyncFailure = new FinanceSourceException(
            FinanceSourceException.LoginRequired,
            "Plaid returned ITEM_LOGIN_REQUIRED: the login details of this item have changed"
        );

        try
        {
            using (DbFixture.As("local"))
                await Assert.ThrowsAsync<FinanceSourceException>(() =>
                    fx.Get<PlaidWebLink>().SyncAsync(item.Id)
                );
        }
        finally
        {
            source.SyncFailure = null;
        }

        await using var db = fx.Finance();
        Assert.Equal(
            1,
            await db.Transactions.CountAsync(t => t.SubjectId == person.Id && t.IsCurrent)
        );
        var saved = await db.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id);
        Assert.Equal(PlaidItem.NeedsReconnect, saved.Status);
        Assert.Contains("ITEM_LOGIN_REQUIRED", saved.LastError);
    }

    [DbFact]
    public async Task A_member_with_no_grant_is_refused_by_every_tool_that_names_another_person()
    {
        var (owner, item, acc) = await LinkedPerson();
        await Ingest(
            item,
            Page(added: [Txn(Uid("t"), acc, name: "Secret Merchant")]),
            Account(acc)
        );
        var stranger = fx.NewPerson();
        var tools = fx.Get<FinanceTools>();

        using (DbFixture.As(stranger.Login))
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.ListFinanceAccounts(owner.Name)
            );
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.GetAccountBalances(owner.Name)
            );
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.GetTransactions(owner.Name)
            );
            var deniedId = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.GetTransactions(owner.Id.ToString())
            );
            Assert.Equal(
                "The supplied person is not available for this Finance request. Check list_finance_shares and use one of its personId values.",
                deniedId.Message
            );
            Assert.DoesNotContain(owner.Id.ToString(), deniedId.Message);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.ListPlaidConnections(owner.Name)
            );
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.SyncFinanceItem(owner.Name)
            );
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.StartPlaidLink(owner.Name)
            );
            Assert.DoesNotContain("Secret Merchant", await tools.GetTransactions("me"));
        }

        await using var core = fx.Core();
        Assert.True(
            await core.AccessLog.CountAsync(l =>
                l.CallerPersonId == stranger.Id && l.Domain == "finance" && l.Outcome == "denied"
            ) >= 7
        );
        Assert.True(
            await core.AccessLog.AnyAsync(l =>
                l.CallerPersonId == stranger.Id
                && l.SubjectId == owner.Id
                && l.Tool == "get_transactions"
                && l.Domain == "finance"
                && l.Outcome == "denied"
            )
        );
    }

    /// <summary>Finance resolution accepts stable ids and rejects ambiguous accessible name prefixes.</summary>
    [DbFact]
    public async Task Finance_person_resolution_uses_ids_and_rejects_ambiguous_names()
    {
        Assert.True(GatewayPolicy.Allows("read", "list_finance_shares"));
        Assert.False(GatewayPolicy.Allows(null, "list_finance_shares"));
        var owner = fx.NewPerson("Shared");
        var grantee = fx.NewPerson("Shared");
        await using (var core = fx.Core())
        {
            core.AccessGrants.Add(
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = owner.Id,
                    GranteeId = grantee.Id,
                    Domain = "finance",
                    CreatedBy = owner.Id,
                }
            );
            await core.SaveChangesAsync();
        }

        var access = fx.Get<GuardianEye.Lens.Finance.Services.AccessService>();
        using (DbFixture.As(grantee.Login))
        {
            var ambiguous = await Assert.ThrowsAsync<ArgumentException>(async () =>
                await access.ResolveAsync("Shared-", "get_transactions")
            );
            Assert.Contains("list_finance_shares", ambiguous.Message);

            var (resolved, _) = await access.ResolveAsync(owner.Id.ToString(), "get_transactions");
            Assert.Equal(owner.Id, resolved.Id);

            var tools = fx.Get<FinanceTools>();
            using var shares = JsonDocument.Parse(await tools.ListFinanceShares());
            var personIds = shares
                .RootElement.GetProperty("people")
                .EnumerateArray()
                .Select(person => person.GetProperty("personId").GetGuid())
                .ToList();
            Assert.Contains(owner.Id, personIds);
            Assert.Contains(grantee.Id, personIds);
        }
    }

    [DbFact]
    public async Task A_finance_grant_or_an_active_guardian_can_read_but_a_health_grant_cannot()
    {
        var (owner, item, acc) = await LinkedPerson();
        await Ingest(
            item,
            Page(added: [Txn(Uid("t"), acc, name: "Shared Merchant")]),
            Account(acc)
        );
        var tools = fx.Get<FinanceTools>();
        var healthOnly = fx.NewPerson();
        var financeGrantee = fx.NewPerson();
        var guardian = fx.NewPerson();
        await using (var core = fx.Core())
        {
            core.AccessGrants.Add(
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = owner.Id,
                    GranteeId = healthOnly.Id,
                    Domain = "health",
                    CreatedBy = owner.Id,
                }
            );
            core.AccessGrants.Add(
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = owner.Id,
                    GranteeId = financeGrantee.Id,
                    Domain = "finance",
                    CreatedBy = owner.Id,
                }
            );
            core.Guardianships.Add(
                new Guardianship
                {
                    HouseholdId = fx.HouseholdId,
                    GuardianId = guardian.Id,
                    ChildId = owner.Id,
                    StartsOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1),
                }
            );
            await core.SaveChangesAsync();
        }

        using (DbFixture.As(healthOnly.Login))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.GetTransactions(owner.Name)
            );
        using (DbFixture.As(financeGrantee.Login))
            Assert.Contains("Shared Merchant", await tools.GetTransactions(owner.Name));
        using (DbFixture.As(guardian.Login))
            Assert.Contains("Shared Merchant", await tools.GetTransactions(owner.Name));
        // A grantee can read but cannot link or reconnect someone else's bank.
        using (DbFixture.As(financeGrantee.Login))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.StartPlaidLink(owner.Name)
            );
    }

    /// <summary>
    /// Verifies that Finance share discovery exposes only active authorized subjects and reports
    /// standard, sensitive, and guardianship access correctly.
    /// </summary>
    [DbFact]
    public async Task Finance_share_discovery_includes_only_active_access_and_reports_sensitivity()
    {
        var target = fx.NewPerson();
        var standard = fx.NewPerson();
        var sensitive = fx.NewPerson();
        var healthOnly = fx.NewPerson();
        var revoked = fx.NewPerson();
        var expired = fx.NewPerson();
        var guardian = fx.NewPerson();
        var unrelated = fx.NewPerson();
        var now = DateTimeOffset.UtcNow;

        await using (var core = fx.Core())
        {
            core.AccessGrants.AddRange(
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = target.Id,
                    GranteeId = standard.Id,
                    Domain = "finance",
                    CreatedBy = target.Id,
                },
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = target.Id,
                    GranteeId = sensitive.Id,
                    Domain = "finance",
                    IncludesSensitive = true,
                    CreatedBy = target.Id,
                },
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = target.Id,
                    GranteeId = healthOnly.Id,
                    Domain = "health",
                    CreatedBy = target.Id,
                },
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = target.Id,
                    GranteeId = revoked.Id,
                    Domain = "finance",
                    RevokedAt = now,
                    RevokedBy = target.Id,
                    CreatedBy = target.Id,
                },
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = target.Id,
                    GranteeId = expired.Id,
                    Domain = "finance",
                    ExpiresAt = now.AddSeconds(-1),
                    CreatedBy = target.Id,
                }
            );
            core.Guardianships.Add(
                new Guardianship
                {
                    HouseholdId = fx.HouseholdId,
                    GuardianId = guardian.Id,
                    ChildId = target.Id,
                    StartsOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1),
                }
            );
            await core.SaveChangesAsync();
        }

        var tools = fx.Get<FinanceTools>();

        async Task<Dictionary<Guid, bool>> Shares((Guid Id, string Login, string Name) caller)
        {
            using (DbFixture.As(caller.Login))
            using (var response = JsonDocument.Parse(await tools.ListFinanceShares()))
            {
                return response
                    .RootElement.GetProperty("people")
                    .EnumerateArray()
                    .ToDictionary(
                        person => person.GetProperty("personId").GetGuid(),
                        person => person.GetProperty("includesSensitiveAccounts").GetBoolean()
                    );
            }
        }

        void AssertShares(Dictionary<Guid, bool> expected, Dictionary<Guid, bool> actual) =>
            Assert.Equal(expected.OrderBy(pair => pair.Key), actual.OrderBy(pair => pair.Key));

        var standardShares = await Shares(standard);
        AssertShares(
            new Dictionary<Guid, bool> { [standard.Id] = true, [target.Id] = false },
            standardShares
        );

        var sensitiveShares = await Shares(sensitive);
        AssertShares(
            new Dictionary<Guid, bool> { [sensitive.Id] = true, [target.Id] = true },
            sensitiveShares
        );

        var guardianShares = await Shares(guardian);
        AssertShares(
            new Dictionary<Guid, bool> { [guardian.Id] = true, [target.Id] = true },
            guardianShares
        );

        AssertShares(
            new Dictionary<Guid, bool> { [healthOnly.Id] = true },
            await Shares(healthOnly)
        );
        AssertShares(new Dictionary<Guid, bool> { [revoked.Id] = true }, await Shares(revoked));
        AssertShares(new Dictionary<Guid, bool> { [expired.Id] = true }, await Shares(expired));
        AssertShares(new Dictionary<Guid, bool> { [unrelated.Id] = true }, await Shares(unrelated));
    }

    [DbFact]
    public async Task Starting_a_link_returns_only_a_hosted_page_address_and_the_state_works_once()
    {
        var person = fx.NewPerson();
        var plaid = fx.Get<PlaidWebLink>();
        string url;
        using (DbFixture.As(person.Login))
            (url, _, _) = await plaid.StartAsync("me", null);

        Assert.StartsWith("https://gateway.test.example/plaid/link?state=", url);
        Assert.DoesNotContain("link-sandbox", url);
        var state = url[(url.IndexOf("state=", StringComparison.Ordinal) + 6)..];
        Assert.NotNull(plaid.LinkTokenFor(state));

        var source = fx.Get<FakeFinanceSource>();
        source.Accounts.Clear();
        source.SyncFailure = null;
        source.Pages.Enqueue(Page(next: "c-link"));
        var first = await plaid.CompleteAsync(state, "public-sandbox-token", "Test Bank");
        Assert.Equal(PlaidCallbackKind.Connected, first.Kind);
        var second = await plaid.CompleteAsync(state, "public-sandbox-token", "Test Bank");
        Assert.Equal(PlaidCallbackKind.Expired, second.Kind);
        Assert.Null(plaid.LinkTokenFor(state));
    }

    [DbFact]
    public async Task A_reconnect_completes_without_a_public_token_and_puts_the_item_back_to_active()
    {
        var (person, item, acc) = await LinkedPerson();
        await using (var db = fx.Finance())
        {
            var broken = await db.PlaidItems.SingleAsync(i => i.Id == item.Id);
            broken.Status = PlaidItem.NeedsReconnect;
            broken.LastError = "ITEM_LOGIN_REQUIRED";
            await db.SaveChangesAsync();
        }
        var source = fx.Get<FakeFinanceSource>();
        source.Reset(Account(acc));
        source.Pages.Enqueue(Page(next: "c-fixed"));
        var plaid = fx.Get<PlaidWebLink>();
        string url;
        using (DbFixture.As(person.Login))
            (url, _, _) = await plaid.StartAsync("me", item.ItemId);
        var state = url[(url.IndexOf("state=", StringComparison.Ordinal) + 6)..];

        // Update mode gives nothing to exchange: the saved access token stays in use.
        PlaidCallbackResult done;
        using (DbFixture.As(person.Login))
            done = await plaid.CompleteAsync(state, null, null);

        Assert.Equal(PlaidCallbackKind.Connected, done.Kind);
        await using var check = fx.Finance();
        var saved = await check.PlaidItems.AsNoTracking().SingleAsync(i => i.Id == item.Id);
        Assert.Equal(PlaidItem.Active, saved.Status);
        Assert.Null(saved.LastError);
        Assert.Equal("c-fixed", saved.Cursor);
        Assert.Equal(1, await check.PlaidItems.CountAsync(i => i.SubjectId == person.Id));
        source.Reset();
    }

    [DbFact]
    public async Task Balances_are_labelled_as_cached_and_give_the_retrieval_time()
    {
        var (owner, item, acc) = await LinkedPerson();
        await Ingest(item, Page(), Account(acc));
        string json;
        using (DbFixture.As(owner.Login))
            json = await fx.Get<FinanceTools>().GetAccountBalances(owner.Name);

        Assert.Contains("retrievedAt", json);
        Assert.Contains("cached", json);
        Assert.DoesNotContain("asOf", json);
    }

    [Fact]
    public void A_link_state_is_good_for_one_use_and_expires()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var store = new PlaidLinkStore(clock);
        var subject = Guid.NewGuid();
        var pending = store.Add(
            "link-token",
            Guid.NewGuid(),
            "login",
            subject,
            clock.GetUtcNow() + PlaidLinkStore.Lifetime
        );

        Assert.NotNull(store.Peek(pending.State));
        Assert.NotNull(store.Take(pending.State));
        Assert.Null(store.Take(pending.State));

        var later = store.Add(
            "link-token",
            Guid.NewGuid(),
            "login",
            subject,
            clock.GetUtcNow() + PlaidLinkStore.Lifetime
        );
        clock.Now += PlaidLinkStore.Lifetime + TimeSpan.FromSeconds(1);
        Assert.Null(store.Take(later.State));
    }

    [Fact]
    public async Task A_webhook_is_accepted_only_with_a_fresh_signature_over_the_exact_body()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ecdsa.ExportParameters(false);
        var source = new FakeFinanceSource { Key = new WebhookKey(B64(p.Q.X!), B64(p.Q.Y!)) };
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var verifier = new PlaidWebhookVerifier(source, clock);
        const string body =
            "{\"webhook_type\":\"TRANSACTIONS\",\"webhook_code\":\"SYNC_UPDATES_AVAILABLE\",\"item_id\":\"x\"}";

        string Jwt(string payloadBody, DateTimeOffset issued)
        {
            var header = B64(
                Encoding.UTF8.GetBytes("{\"alg\":\"ES256\",\"kid\":\"key-1\",\"typ\":\"JWT\"}")
            );
            var hash = Convert
                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadBody)))
                .ToLowerInvariant();
            var claims = B64(
                Encoding.UTF8.GetBytes(
                    $"{{\"iat\":{issued.ToUnixTimeSeconds()},\"request_body_sha256\":\"{hash}\"}}"
                )
            );
            var sig = ecdsa.SignData(
                Encoding.ASCII.GetBytes(header + "." + claims),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation
            );
            return header + "." + claims + "." + B64(sig);
        }

        Assert.True(await verifier.VerifyAsync(Jwt(body, clock.GetUtcNow()), body, default));
        Assert.False(await verifier.VerifyAsync(Jwt(body, clock.GetUtcNow()), body + " ", default));
        Assert.False(
            await verifier.VerifyAsync(Jwt(body, clock.GetUtcNow().AddMinutes(-10)), body, default)
        );
        Assert.False(await verifier.VerifyAsync(null, body, default));
        Assert.False(await verifier.VerifyAsync("not.a.jwt", body, default));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = Jwt(body, clock.GetUtcNow()).Split('.');
        var forgedSig = other.SignData(
            Encoding.ASCII.GetBytes(forged[0] + "." + forged[1]),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation
        );
        Assert.False(
            await verifier.VerifyAsync(
                forged[0] + "." + forged[1] + "." + B64(forgedSig),
                body,
                default
            )
        );
    }

    private static string B64(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

/// <summary>Checks Finance Lens selection of Plaid's production and sandbox API environments.</summary>
public sealed class PlaidEnvironmentTests
{
    /// <summary>Accepts a public Plaid client id directly from application configuration.</summary>
    [Fact]
    public void Plaid_client_id_can_come_from_configuration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["GuardianEye:Plaid:ClientId"] = " synthetic-public-client-id ",
                    ["GuardianEye:Plaid:ClientSecretSecretId"] = "synthetic-secret-id",
                    ["GuardianEye:Plaid:TokenProjectId"] = "synthetic-project-id",
                    ["GuardianEye:Plaid:PublicUrl"] = "https://example.test",
                }
            )
            .Build();

        var options = PlaidLinkOptions.From(configuration);

        Assert.True(options.IsConfigured);
        Assert.Equal(
            "synthetic-public-client-id",
            PlaidSecrets.ReadClientId(options.ClientId, options.ClientIdSecretId)
        );
    }

    /// <summary>Explains the configuration keys to set when the Plaid client id is missing.</summary>
    [Fact]
    public void Plaid_client_id_reports_direct_and_legacy_configuration_keys_when_missing()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            PlaidSecrets.ReadClientId(null, null)
        );

        Assert.Contains("GuardianEye:Plaid:ClientId", exception.Message);
        Assert.Contains("GuardianEye:Plaid:ClientIdSecretId", exception.Message);
        Assert.Contains("BWS item id", exception.Message);
    }

    /// <summary>Uses Plaid Production when no environment setting is supplied.</summary>
    [Fact]
    public void Plaid_environment_defaults_to_production()
    {
        var options = PlaidLinkOptions.From(new ConfigurationBuilder().Build());

        Assert.Equal(Going.Plaid.Environment.Production, options.PlaidEnvironment);
    }

    /// <summary>Maps an explicitly configured supported environment to its Plaid API environment.</summary>
    /// <param name="configured">The environment name supplied in configuration.</param>
    /// <param name="expected">The Plaid API environment selected by the Finance Lens.</param>
    [Theory]
    [InlineData("Production", Going.Plaid.Environment.Production)]
    [InlineData("Sandbox", Going.Plaid.Environment.Sandbox)]
    [InlineData("production", Going.Plaid.Environment.Production)]
    public void Plaid_environment_maps_supported_configuration(
        string configured,
        Going.Plaid.Environment expected
    )
    {
        var options = PlaidLinkOptions.From(
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["GuardianEye:Plaid:Environment"] = configured,
                    }
                )
                .Build()
        );

        Assert.Equal(expected, options.PlaidEnvironment);
    }

    /// <summary>Rejects an unsupported environment with the setting name, value, and valid next steps.</summary>
    /// <param name="configured">The invalid environment value.</param>
    [Theory]
    [InlineData("Development")]
    [InlineData("")]
    public void Plaid_environment_rejects_unsupported_configuration(string configured)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["GuardianEye:Plaid:Environment"] = configured }
            )
            .Build();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            PlaidLinkOptions.From(configuration)
        );

        Assert.Contains("GuardianEye:Plaid:Environment", exception.Message);
        Assert.Contains(configured, exception.Message);
        Assert.Contains("Production", exception.Message);
        Assert.Contains("Sandbox", exception.Message);
    }
}
