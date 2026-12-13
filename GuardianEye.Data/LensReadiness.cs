using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GuardianEye.Data;

/// <summary>Read-only database readiness checks used by local Lenses.</summary>
public static class LensReadiness
{
    /// <summary>Verifies the core and Lens schemas are reachable and have all expected migrations.</summary>
    /// <param name="services">The Lens service provider, including its database context factories.</param>
    /// <typeparam name="TLens">The Lens database context.</typeparam>
    /// <exception cref="InvalidOperationException">A schema has unapplied migrations.</exception>
    public static async Task VerifyAsync<TLens>(IServiceProvider services)
        where TLens : DbContext
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await VerifySchemaAsync<CoreDbContext>(services, budget.Token);
        await VerifySchemaAsync<TLens>(services, budget.Token);
    }

    private static async Task VerifySchemaAsync<TContext>(
        IServiceProvider services,
        CancellationToken cancellationToken
    )
        where TContext : DbContext
    {
        await using var db = await services
            .GetRequiredService<IDbContextFactory<TContext>>()
            .CreateDbContextAsync(cancellationToken);
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (pending.Count > 0)
            throw new InvalidOperationException(
                $"Database readiness failed for {typeof(TContext).Name}. Apply pending migrations with scripts/republish-all.ps1, then retry. Pending: {string.Join(", ", pending)}."
            );
    }
}
