using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
        options
            .UseNpgsql(
                connectionString,
                o => o.MigrationsHistoryTable("__ef_migrations_history", historySchema)
            )
            .AddInterceptors(HouseholdSessionInterceptor.Instance);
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
        options
            .UseNpgsql(
                connectionString,
                o => o.MigrationsHistoryTable("__ef_migrations_history", historySchema)
            )
            .AddInterceptors(HouseholdSessionInterceptor.Instance);
        return options;
    }
}

/// <summary>
/// Sets the database's single household id on each logical connection open. PostgreSQL resets pooled
/// session state when a connection is returned, so this interceptor re-establishes the scope on checkout.
/// </summary>
internal sealed class HouseholdSessionInterceptor : DbConnectionInterceptor
{
    /// <summary>The shared interceptor applied to every GuardianEye PostgreSQL context.</summary>
    public static HouseholdSessionInterceptor Instance { get; } = new();

    private const string HasHouseholdTableSql = "SELECT to_regclass('core.household') IS NOT NULL";
    private const string ReadHouseholdIdSql =
        "SELECT COALESCE((SELECT \"Id\"::text FROM core.household ORDER BY \"Id\" LIMIT 1), '')";
    private const string SetHouseholdIdSql =
        "SELECT set_config('guardianeye.household_id', @household_id, false)";

    /// <inheritdoc />
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        SetHouseholdId(connection, "");
        var householdId = ReadHouseholdId(connection);
        SetHouseholdId(connection, householdId);
    }

    /// <inheritdoc />
    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        await SetHouseholdIdAsync(connection, "", cancellationToken);
        var householdId = await ReadHouseholdIdAsync(connection, cancellationToken);
        await SetHouseholdIdAsync(connection, householdId, cancellationToken);
    }

    private static string ReadHouseholdId(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = HasHouseholdTableSql;
        if (command.ExecuteScalar() is not true)
            return "";
        command.CommandText = ReadHouseholdIdSql;
        return (string?)command.ExecuteScalar() ?? "";
    }

    private static async Task<string> ReadHouseholdIdAsync(
        DbConnection connection,
        CancellationToken cancellationToken
    )
    {
        await using var command = connection.CreateCommand();
        command.CommandText = HasHouseholdTableSql;
        if (await command.ExecuteScalarAsync(cancellationToken) is not true)
            return "";
        command.CommandText = ReadHouseholdIdSql;
        return (string?)await command.ExecuteScalarAsync(cancellationToken) ?? "";
    }

    private static void SetHouseholdId(DbConnection connection, string householdId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = SetHouseholdIdSql;
        AddHouseholdId(command, householdId);
        command.ExecuteNonQuery();
    }

    private static async Task SetHouseholdIdAsync(
        DbConnection connection,
        string householdId,
        CancellationToken cancellationToken
    )
    {
        await using var command = connection.CreateCommand();
        command.CommandText = SetHouseholdIdSql;
        AddHouseholdId(command, householdId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddHouseholdId(DbCommand command, string householdId)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = "household_id";
        parameter.Value = householdId;
        command.Parameters.Add(parameter);
    }
}
