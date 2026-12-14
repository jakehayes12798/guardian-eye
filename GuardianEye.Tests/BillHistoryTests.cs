using GuardianEye.Lens.Bills.Models;
using GuardianEye.Lens.Bills.Services;
using Npgsql;

namespace GuardianEye.Tests;

public class BillHistoryTests
{
    [DbFact]
    public async Task RepeatedFetchesAreIdempotentAndOutageReturnsLatestStoredBill()
    {
        await using var dataSource = NpgsqlDataSource.Create(
            Environment.GetEnvironmentVariable(DbFactAttribute.Variable)!
        );
        var history = new BillHistory(dataSource);
        await history.MigrateAsync();
        await history.MigrateAsync();
        var source = Guid.NewGuid().ToString();
        var now = DateTime.UtcNow;
        BillReport Bill(decimal amount, DateTime fetched) =>
            new()
            {
                Name = "Synthetic utility",
                AmountDue = amount,
                FetchedAt = fetched,
                Success = true,
            };
        await Task.WhenAll(
            history.ApplyAsync(source, Bill(25m, now)),
            history.ApplyAsync(source, Bill(25m, now))
        );
        await history.ApplyAsync(source, Bill(29m, now.AddMinutes(1)));
        var unavailable = new BillReport { Message = "Synthetic outage" };
        var fallback = await history.ApplyAsync(source, unavailable);
        Assert.False(fallback.Success);
        Assert.True(fallback.IsCached);
        Assert.Equal(29m, fallback.AmountDue);
        Assert.Equal("Synthetic outage", fallback.Message);
        Assert.Equal(
            new[] { 29m, 25m },
            (await history.ReadAsync(10, source)).Select(r => r.AmountDue)
        );
        Assert.Same(unavailable, await history.ApplyAsync(Guid.NewGuid().ToString(), unavailable));
    }
}
