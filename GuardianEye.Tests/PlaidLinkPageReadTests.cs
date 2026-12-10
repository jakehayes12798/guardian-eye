using GuardianEye.Lens.Finance.Services;

namespace GuardianEye.Tests;

/// <summary>The hosted Plaid page may read a pending link a limited number of times, so a guessed or leaked state cannot be used to pull its link token repeatedly.</summary>
public class PlaidLinkPageReadTests
{
    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (PlaidLinkStore Store, ManualClock Clock) NewStore()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        return (new PlaidLinkStore(clock), clock);
    }

    private static PendingPlaidLink Add(
        PlaidLinkStore store,
        ManualClock clock,
        Guid? subject = null
    ) =>
        store.Add(
            "link-token",
            Guid.NewGuid(),
            "login",
            subject ?? Guid.NewGuid(),
            clock.GetUtcNow() + PlaidLinkStore.Lifetime
        );

    [Fact]
    public void A_pending_state_can_be_read_ten_times_and_then_stops_giving_the_link_token()
    {
        var (store, clock) = NewStore();
        var pending = Add(store, clock);

        for (var i = 1; i <= 10; i++)
            Assert.NotNull(store.PeekForPage(pending.State));

        Assert.Null(store.PeekForPage(pending.State));
        Assert.Null(store.PeekForPage(pending.State));
    }

    [Fact]
    public void Each_state_has_its_own_read_budget()
    {
        var (store, clock) = NewStore();
        var first = Add(store, clock);
        var second = Add(store, clock);

        for (var i = 0; i < 11; i++)
            store.PeekForPage(first.State);

        Assert.Null(store.PeekForPage(first.State));
        Assert.NotNull(store.PeekForPage(second.State));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-real-state")]
    public void An_unknown_state_gives_nothing_and_never_creates_a_budget(string? state)
    {
        var (store, clock) = NewStore();
        var real = Add(store, clock);

        for (var i = 0; i < 25; i++)
            Assert.Null(store.PeekForPage(state));

        Assert.NotNull(store.PeekForPage(real.State));
    }

    [Fact]
    public void An_expired_state_gives_nothing()
    {
        var (store, clock) = NewStore();
        var pending = Add(store, clock);

        clock.Now += PlaidLinkStore.Lifetime + TimeSpan.FromSeconds(1);

        Assert.Null(store.PeekForPage(pending.State));
    }

    [Fact]
    public void A_completed_link_consumes_the_state_and_its_reads()
    {
        var (store, clock) = NewStore();
        var pending = Add(store, clock);
        for (var i = 0; i < 5; i++)
            store.PeekForPage(pending.State);

        Assert.NotNull(store.Take(pending.State));

        Assert.Null(store.PeekForPage(pending.State));
        Assert.Null(store.Take(pending.State));
    }

    [Fact]
    public void Starting_a_new_link_for_the_same_person_replaces_the_old_state()
    {
        var (store, clock) = NewStore();
        var subject = Guid.NewGuid();
        var old = Add(store, clock, subject);
        for (var i = 0; i < 9; i++)
            store.PeekForPage(old.State);

        var replacement = Add(store, clock, subject);

        Assert.Null(store.PeekForPage(old.State));
        for (var i = 1; i <= 10; i++)
            Assert.NotNull(store.PeekForPage(replacement.State));
        Assert.Null(store.PeekForPage(replacement.State));
    }

    [Fact]
    public void Plain_peeks_do_not_use_up_the_page_read_budget()
    {
        var (store, clock) = NewStore();
        var pending = Add(store, clock);

        for (var i = 0; i < 25; i++)
            Assert.NotNull(store.Peek(pending.State));

        Assert.NotNull(store.PeekForPage(pending.State));
    }
}
