using System.Collections.Concurrent;
using GuardianEye.Core.Auditing;
using GuardianEye.Lens.Finance.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>
/// The safety net under Plaid's webhooks. A webhook is acknowledged before its sync runs, so a transient failure (Plaid, Secrets Manager or
/// the database being briefly unavailable) would otherwise leave an account stale until the next notification. Every
/// <see cref="Interval">Interval</see> this syncs each active item whose last sync failed, that has never synced, or that has not synced for
/// <see cref="StaleAfter">StaleAfter</see> (which also covers a webhook that never arrived or a restart that lost one). A failing item is
/// retried with growing gaps, up to <see cref="MaxBackoff">MaxBackoff</see>, so a persistent problem is not hammered.
/// </summary>
public sealed class PlaidSyncRetryService(
    PlaidWebLink link,
    IDbContextFactory<FinanceDbContext> factory,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>How often the service looks for items that need a sync.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    /// <summary>An active item that has not synced for this long is synced anyway.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);

    /// <summary>The longest gap between attempts for an item that keeps failing.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<
        Guid,
        (int Failures, DateTimeOffset NextAttempt)
    > _backoff = new();

    /// <summary>
    /// Syncs every item that is due, one after another, and returns how many it attempted. <paramref name="onlyItemId"/> limits the pass to
    /// one item (tests and manual runs).
    /// </summary>
    public async Task<int> RunOnceAsync(Guid? onlyItemId = null, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow();
        var staleBefore = now - StaleAfter;
        List<Guid> due;
        await using (var db = await factory.CreateDbContextAsync(ct))
            due = await db
                .PlaidItems.AsNoTracking()
                .Where(i =>
                    i.Status == PlaidItem.Active
                    && (onlyItemId == null || i.Id == onlyItemId)
                    && (
                        i.LastError != null
                        || i.LastSyncedAt == null
                        || i.LastSyncedAt < staleBefore
                    )
                )
                .Select(i => i.Id)
                .ToListAsync(ct);

        var attempted = 0;
        foreach (var id in due)
        {
            if (_backoff.TryGetValue(id, out var state) && state.NextAttempt > now)
                continue;
            attempted++;
            using var scope = AuditContext.Begin(
                "plaid-sync",
                "local",
                Guid.NewGuid().ToString("N")
            );
            try
            {
                await link.SyncAsync(id, ct);
                _backoff.TryRemove(id, out _);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var failures = state.Failures + 1;
                var wait = TimeSpan.FromTicks(
                    Math.Min(MaxBackoff.Ticks, Interval.Ticks * (1L << Math.Min(failures - 1, 10)))
                );
                _backoff[id] = (failures, now + wait);
                Log.Warning(
                    "Scheduled sync failed for item {PlaidItemId} (attempt {Failures}, next in {Wait}): {Reason}",
                    id,
                    failures,
                    wait,
                    PlaidWebLink.GetSafeSyncFailure(ex)
                );
            }
        }
        return attempted;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Let the gateway finish starting before the first pass.
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(null, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warning(
                        "Scheduled Plaid sync pass failed: {Reason}",
                        PlaidWebLink.GetSafeSyncFailure(ex)
                    );
                }
                await Task.Delay(Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }
}
