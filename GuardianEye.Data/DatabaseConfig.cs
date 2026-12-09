using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace GuardianEye.Data;

public static class DatabaseConfig
{
    public const string ConnectionStringKey = "GuardianEye:Database:ConnectionString";
    public const string DesignTimeEnvVar = "GUARDIANEYE_DB";

    /// <summary>Applies Npgsql with the standard per-context migrations history table.</summary>
    public static DbContextOptionsBuilder<T> UseGuardianEyePostgres<T>(
        this DbContextOptionsBuilder<T> options,
        string connectionString,
        string historySchema
    )
        where T : DbContext
    {
        options.UseNpgsql(
            connectionString,
            o => o.MigrationsHistoryTable("__ef_migrations_history", historySchema)
        );
        return options;
    }

    /// <summary>Connection string for design-time tooling only (<c>dotnet ef</c>); never contains real secrets in source.</summary>
    public static string DesignTimeConnectionString() =>
        Environment.GetEnvironmentVariable(DesignTimeEnvVar)
        ?? "Host=localhost;Database=guardianeye;Username=guardianeye;Password=design-time-only";
}

public class CoreDesignTimeFactory : IDesignTimeDbContextFactory<CoreDbContext>
{
    public CoreDbContext CreateDbContext(string[] args)
    {
        var o = new DbContextOptionsBuilder<CoreDbContext>().UseGuardianEyePostgres(
            DatabaseConfig.DesignTimeConnectionString(),
            CoreModel.Schema
        );
        return new CoreDbContext(o.Options);
    }
}

public static class DatabaseConfigNonGeneric
{
    /// <summary>Non-generic overload for <c>AddDbContextFactory</c> option lambdas.</summary>
    public static DbContextOptionsBuilder UseGuardianEyePostgres(
        this DbContextOptionsBuilder options,
        string connectionString,
        string historySchema
    )
    {
        options.UseNpgsql(
            connectionString,
            o => o.MigrationsHistoryTable("__ef_migrations_history", historySchema)
        );
        return options;
    }
}
