using GuardianEye.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GuardianEye.Tests;

/// <summary>Verifies PostgreSQL row-level security using the configured application database role.</summary>
[Collection("db")]
public sealed class RowLevelSecurityTests(DbFixture fx)
{
    private static readonly string[] AuditTables =
    [
        "core.access_log",
        "finance.change_log",
        "health.change_log",
        "pets.change_log",
    ];

    private static readonly string[] ProtectedTables =
    [
        "core.household",
        "core.data_subject",
        "core.source_document",
        "core.person_account",
        "core.guardianship",
        "core.access_grant",
        "core.grant_event",
        "core.access_log",
        "finance.plaid_item",
        "finance.account",
        "finance.finance_transaction",
        "finance.ingest_run",
        "finance.change_log",
        "health.provider",
        "health.epic_connection",
        "health.resource",
        "health.ingest_run",
        "health.change_log",
        "pets.pet",
        "pets.pet_alias",
        "pets.visit",
        "pets.vaccination",
        "pets.medication",
        "pets.condition",
        "pets.measurement",
        "pets.change_log",
    ];

    /// <summary>Verifies RLS coverage, runtime-role restrictions, household filtering, and pooled-session reset.</summary>
    [DbFact]
    public async Task RuntimeRoleScopesRowsAndResetsHouseholdOnPooledConnections()
    {
        var person = fx.NewPerson("Rls");
        var connectionString = new NpgsqlConnectionStringBuilder(fx.ConnectionString)
        {
            MaxPoolSize = 1,
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseGuardianEyePostgres(connectionString, CoreModel.Schema)
            .Options;
        await using var db = new CoreDbContext(options);
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();

        var expectedRole = new NpgsqlConnectionStringBuilder(connectionString).Username;
        await using (var roleCommand = connection.CreateCommand())
        {
            roleCommand.CommandText =
                "SELECT current_user, role.rolsuper, role.rolbypassrls "
                + "FROM pg_roles AS role WHERE role.rolname = current_user";
            await using var reader = await roleCommand.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(expectedRole, reader.GetString(0));
            Assert.False(reader.GetBoolean(1), "The test connection role must not be a superuser.");
            Assert.False(reader.GetBoolean(2), "The test connection role must not have BYPASSRLS.");
        }

        await using (var policyCommand = connection.CreateCommand())
        {
            policyCommand.CommandText =
                "SELECT namespace.nspname || '.' || table_info.relname, "
                + "table_info.relrowsecurity, table_info.relforcerowsecurity "
                + "FROM pg_class AS table_info "
                + "JOIN pg_namespace AS namespace ON namespace.oid = table_info.relnamespace "
                + "WHERE (namespace.nspname || '.' || table_info.relname) = ANY (@tables)";
            policyCommand.Parameters.Add(new NpgsqlParameter<string[]>("tables", ProtectedTables));
            await using var reader = await policyCommand.ExecuteReaderAsync();
            var found = new HashSet<string>(StringComparer.Ordinal);
            while (await reader.ReadAsync())
            {
                found.Add(reader.GetString(0));
                Assert.True(
                    reader.GetBoolean(1),
                    $"{reader.GetString(0)} must enable row-level security."
                );
                Assert.True(
                    reader.GetBoolean(2),
                    $"{reader.GetString(0)} must force row-level security for its table owner."
                );
            }
            Assert.Equal(ProtectedTables.Length, found.Count);
            Assert.All(ProtectedTables, table => Assert.Contains(table, found));
        }

        await using (var auditColumnCommand = connection.CreateCommand())
        {
            auditColumnCommand.CommandText =
                "SELECT table_schema || '.' || table_name FROM information_schema.columns "
                + "WHERE column_name = 'HouseholdId' "
                + "AND table_schema || '.' || table_name = ANY (@tables)";
            auditColumnCommand.Parameters.Add(new NpgsqlParameter<string[]>("tables", AuditTables));
            await using var reader = await auditColumnCommand.ExecuteReaderAsync();
            var found = new HashSet<string>(StringComparer.Ordinal);
            while (await reader.ReadAsync())
                found.Add(reader.GetString(0));
            Assert.Equal(AuditTables.Length, found.Count);
            Assert.All(AuditTables, table => Assert.Contains(table, found));
        }

        var auditId = Guid.NewGuid();
        await using (var auditInsertCommand = connection.CreateCommand())
        {
            auditInsertCommand.CommandText =
                "INSERT INTO core.access_log "
                + "(\"Id\", \"At\", \"CallerPersonId\", \"Actor\", \"SubjectId\", "
                + "\"Domain\", \"Tool\", \"Outcome\", \"Count\", \"Origin\", \"RequestId\") "
                + "VALUES (@id, now(), NULL, @actor, NULL, @domain, @tool, @outcome, 0, @origin, @request_id)";
            auditInsertCommand.Parameters.Add(new NpgsqlParameter<Guid>("id", auditId));
            auditInsertCommand.Parameters.Add(
                new NpgsqlParameter<string>("actor", "Synthetic audit actor")
            );
            auditInsertCommand.Parameters.Add(new NpgsqlParameter<string>("domain", "health"));
            auditInsertCommand.Parameters.Add(
                new NpgsqlParameter<string>("tool", "rls_null_reference")
            );
            auditInsertCommand.Parameters.Add(new NpgsqlParameter<string>("outcome", "denied"));
            auditInsertCommand.Parameters.Add(new NpgsqlParameter<string>("origin", "test"));
            auditInsertCommand.Parameters.Add(
                new NpgsqlParameter<string>("request_id", Guid.NewGuid().ToString("N"))
            );
            Assert.Equal(1, await auditInsertCommand.ExecuteNonQueryAsync());
        }

        var petAuditId = Guid.NewGuid();
        await using (var petAuditInsertCommand = connection.CreateCommand())
        {
            petAuditInsertCommand.CommandText =
                "INSERT INTO pets.change_log "
                + "(\"Id\", \"At\", \"Action\", \"Kind\", \"RecordId\", "
                + "\"PetId\", \"Before\", \"After\", \"Actor\", \"Origin\", \"RequestId\") "
                + "VALUES (@id, now(), @action, @kind, @record_id, NULL, '{}'::jsonb, NULL, @actor, @origin, @request_id)";
            petAuditInsertCommand.Parameters.Add(new NpgsqlParameter<Guid>("id", petAuditId));
            petAuditInsertCommand.Parameters.Add(new NpgsqlParameter<string>("action", "imported"));
            petAuditInsertCommand.Parameters.Add(
                new NpgsqlParameter<string>("kind", "source_document")
            );
            petAuditInsertCommand.Parameters.Add(
                new NpgsqlParameter<Guid>("record_id", Guid.NewGuid())
            );
            petAuditInsertCommand.Parameters.Add(
                new NpgsqlParameter<string>("actor", "Synthetic audit actor")
            );
            petAuditInsertCommand.Parameters.Add(new NpgsqlParameter<string>("origin", "test"));
            petAuditInsertCommand.Parameters.Add(
                new NpgsqlParameter<string>("request_id", Guid.NewGuid().ToString("N"))
            );
            Assert.Equal(1, await petAuditInsertCommand.ExecuteNonQueryAsync());
        }

        var backendId = await ScalarAsync<int>(connection, "SELECT pg_backend_pid()");
        Assert.True(await db.DataSubjects.AnyAsync(subject => subject.Id == person.Id));

        await using (var settingCommand = connection.CreateCommand())
        {
            settingCommand.CommandText =
                "SELECT set_config('guardianeye.household_id', @other_household, false)";
            settingCommand.Parameters.Add(
                new NpgsqlParameter<string>("other_household", Guid.NewGuid().ToString())
            );
            await settingCommand.ExecuteScalarAsync();
        }
        Assert.False(await db.DataSubjects.AnyAsync(subject => subject.Id == person.Id));
        Assert.False(await db.Households.AnyAsync());
        await using (var auditReadCommand = connection.CreateCommand())
        {
            auditReadCommand.CommandText =
                "SELECT EXISTS (SELECT 1 FROM core.access_log WHERE \"Id\" = @id)";
            auditReadCommand.Parameters.Add(new NpgsqlParameter<Guid>("id", auditId));
            Assert.False((bool)(await auditReadCommand.ExecuteScalarAsync())!);
        }
        await using (var petAuditReadCommand = connection.CreateCommand())
        {
            petAuditReadCommand.CommandText =
                "SELECT EXISTS (SELECT 1 FROM pets.change_log WHERE \"Id\" = @id)";
            petAuditReadCommand.Parameters.Add(new NpgsqlParameter<Guid>("id", petAuditId));
            Assert.False((bool)(await petAuditReadCommand.ExecuteScalarAsync())!);
        }

        db.DataSubjects.Add(
            new DataSubject
            {
                HouseholdId = Guid.NewGuid(),
                Kind = DataSubjectKind.Person,
                DisplayName = "Synthetic cross-household row",
            }
        );
        var rejected = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains(
            "row-level security policy",
            rejected.GetBaseException().Message,
            StringComparison.OrdinalIgnoreCase
        );
        db.ChangeTracker.Clear();

        await db.Database.CloseConnectionAsync();
        await db.Database.OpenConnectionAsync();
        Assert.True(await db.DataSubjects.AnyAsync(subject => subject.Id == person.Id));
        await using (var auditReadCommand = connection.CreateCommand())
        {
            auditReadCommand.CommandText =
                "SELECT EXISTS (SELECT 1 FROM core.access_log WHERE \"Id\" = @id)";
            auditReadCommand.Parameters.Add(new NpgsqlParameter<Guid>("id", auditId));
            Assert.True((bool)(await auditReadCommand.ExecuteScalarAsync())!);
        }
        await using (var petAuditReadCommand = connection.CreateCommand())
        {
            petAuditReadCommand.CommandText =
                "SELECT EXISTS (SELECT 1 FROM pets.change_log WHERE \"Id\" = @id)";
            petAuditReadCommand.Parameters.Add(new NpgsqlParameter<Guid>("id", petAuditId));
            Assert.True((bool)(await petAuditReadCommand.ExecuteScalarAsync())!);
        }
        Assert.Equal(backendId, await ScalarAsync<int>(connection, "SELECT pg_backend_pid()"));
    }

    private static async Task<T> ScalarAsync<T>(
        System.Data.Common.DbConnection connection,
        string sql
    )
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)(await command.ExecuteScalarAsync())!;
    }
}
