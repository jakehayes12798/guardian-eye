using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>
/// A Plaid Link session the server started and is waiting for the gateway's hosted page to pick up by state. Unlike
/// Epic's OAuth redirect, Plaid Link calls back to the browser directly (<c>onSuccess</c>), so the page needs the real
/// link token served to it; this is the one place it is held before that happens.
/// </summary>
public sealed record PendingPlaidLink(
    string State,
    string LinkToken,
    Guid CallerPersonId,
    string Login,
    Guid SubjectId,
    DateTimeOffset ExpiresAt,
    string? ReconnectItemId = null
);

/// <summary>
/// Plaid Link sessions waiting to be opened, held in memory (lost on a restart, which only means asking for a new link).
/// A state is good for one use: <see cref="Take"/> removes it, so a second fetch with the same value finds nothing.
/// Mirrors Health's <c>HealthSignInStore</c>.
/// </summary>
public sealed class PlaidLinkStore(TimeProvider? clock = null, int capacity = 50)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, PendingPlaidLink> _pending = new();
    private readonly ConcurrentDictionary<string, int> _pageAttempts = new();
    private const int MaxPageAttempts = 10;

    /// <summary>Starts a link session and returns it. Any earlier one for the same person is dropped. Fails when too many are waiting.</summary>
    public PendingPlaidLink Add(
        string linkToken,
        Guid callerPersonId,
        string login,
        Guid subjectId,
        DateTimeOffset expiresAt,
        string? reconnectItemId = null
    )
    {
        var now = _clock.GetUtcNow();
        Purge(now);
        foreach (var old in _pending.Values.Where(p => p.SubjectId == subjectId))
        {
            _pending.TryRemove(old.State, out _);
            _pageAttempts.TryRemove(old.State, out _);
        }
        if (_pending.Count >= capacity)
            throw new InvalidOperationException(
                "Too many links are waiting. Try again in a few minutes."
            );
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var entry = new PendingPlaidLink(
            state,
            linkToken,
            callerPersonId,
            login,
            subjectId,
            expiresAt,
            reconnectItemId
        );
        _pending[state] = entry;
        return entry;
    }

    /// <summary>Looks up a session by state without consuming it (the hosted page may be loaded more than once before Link completes).</summary>
    public PendingPlaidLink? Peek(string? state)
    {
        if (string.IsNullOrEmpty(state) || !_pending.TryGetValue(state, out var entry))
            return null;
        return entry.ExpiresAt > _clock.GetUtcNow() ? entry : null;
    }

    /// <summary>Looks up a pending page state while limiting repeated reads of its link token.</summary>
    public PendingPlaidLink? PeekForPage(string? state)
    {
        var entry = Peek(state);
        if (entry is null)
            return null;

        var attempts = _pageAttempts.AddOrUpdate(state!, 1, (_, count) => count + 1);
        return attempts <= MaxPageAttempts ? entry : null;
    }

    /// <summary>Consumes a state once, on a successful callback. Null when it is unknown, already used or expired.</summary>
    public PendingPlaidLink? Take(string? state)
    {
        if (!string.IsNullOrEmpty(state))
            _pageAttempts.TryRemove(state, out _);
        if (string.IsNullOrEmpty(state) || !_pending.TryRemove(state, out var entry))
            return null;
        return entry.ExpiresAt > _clock.GetUtcNow() ? entry : null;
    }

    private void Purge(DateTimeOffset now)
    {
        foreach (var (state, p) in _pending)
            if (p.ExpiresAt <= now)
            {
                _pending.TryRemove(state, out _);
                _pageAttempts.TryRemove(state, out _);
            }
    }
}
