using GuardianEye.Data;
using GuardianEye.Lens.Finance.Models;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Pets.Models;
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
        "core.monitor_event",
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
        "core.mobile_session",
        "core.guardianship",
        "core.access_grant",
        "core.grant_event",
        "core.access_log",
        "core.monitor_event",
        "core.fact_claim",
        "core.fact_conflict",
        "core.care_reminder",
        "finance.plaid_item",
        "finance.account",
        "finance.finance_transaction",
        "finance.ingest_run",
        "finance.credit_report",
        "finance.liability",
        "finance.liability_observation",
        "finance.change_log",
        "health.provider",
        "health.health_connection",
        "health.resource",
        "health.ingest_run",
        "health.change_log",
        "pets.pet",
        "pets.pet_alias",
        "pets.clinic",
        "pets.care_share",
        "pets.visit",
        "pets.vaccination",
        "pets.medication",
        "pets.condition",
        "pets.measurement",
        "pets.extraction_candidate",
        "pets.change_log",
    ];

    /// <summary>Verifies RLS coverage, runtime-role restrictions, household filtering, and pooled-session reset.</summary>
    [DbFact]
    public async Task RuntimeRoleScopesRowsAndResetsHouseholdOnPooledConnections()
    {
        var person = fx.NewPerson("Rls");
        var healthResourceId = Guid.NewGuid();
        await using (var health = fx.Health())
        {
            health.Resources.Add(
                new HealthResource
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = person.Id,
                    ResourceType = "Condition",
                    FhirId = "synthetic-condition",
                    Resource = "{\"resourceType\":\"Condition\",\"id\":\"synthetic-condition\"}",
                    ContentHash = Guid.NewGuid().ToString("N"),
                    MappingVersion = "test",
                }
            );
            await health.SaveChangesAsync();
            healthResourceId = await health
                .Resources.Where(r => r.SubjectId == person.Id)
                .Select(r => r.Id)
                .SingleAsync();
        }
        var item = new PlaidItem
        {
            HouseholdId = fx.HouseholdId,
            SubjectId = person.Id,
            ItemId = "synthetic-rls-item-" + Guid.NewGuid().ToString("N"),
            AccessTokenSecretId = "synthetic-secret",
            InstitutionName = "Synthetic bank",
        };
        await using (var finance = fx.Finance())
        {
            finance.PlaidItems.Add(item);
            finance.Accounts.Add(
                new FinanceAccount
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = person.Id,
                    PlaidItemId = item.Id,
                    PlaidAccountId = "synthetic-rls-account-" + Guid.NewGuid().ToString("N"),
                    Name = "Synthetic checking",
                    Type = "depository",
                }
            );
            await finance.SaveChangesAsync();
        }
        await using (var pets = fx.Pets())
        {
            pets.Pets.Add(new Pet { SubjectId = person.Id, Species = "dog" });
            await pets.SaveChangesAsync();
        }
        var aliasId = Guid.NewGuid();
        await using (var pets = fx.Pets())
        {
            pets.Set<PetAlias>()
                .Add(
                    new PetAlias
                    {
                        Id = aliasId,
                        PetId = person.Id,
                        Alias = "Synthetic RLS alias " + Guid.NewGuid().ToString("N"),
                    }
                );
            await pets.SaveChangesAsync();
        }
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
        Assert.False(
            await ScalarAsync<bool>(
                connection,
                $"SELECT EXISTS (SELECT 1 FROM health.resource WHERE \"Id\" = '{healthResourceId}')"
            )
        );
        Assert.False(
            await ScalarAsync<bool>(
                connection,
                $"SELECT EXISTS (SELECT 1 FROM finance.plaid_item WHERE \"Id\" = '{item.Id}')"
            )
        );
        Assert.False(
            await ScalarAsync<bool>(
                connection,
                $"SELECT EXISTS (SELECT 1 FROM pets.pet_alias WHERE \"Id\" = '{aliasId}')"
            )
        );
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

        foreach (var invalidScope in new[] { "", "not-a-household-id" })
        {
            await using (var settingCommand = connection.CreateCommand())
            {
                settingCommand.CommandText =
                    "SELECT set_config('guardianeye.household_id', @invalid_scope, false)";
                settingCommand.Parameters.Add(
                    new NpgsqlParameter<string>("invalid_scope", invalidScope)
                );
                await settingCommand.ExecuteScalarAsync();
            }
            Assert.False(await db.DataSubjects.AnyAsync(subject => subject.Id == person.Id));
            Assert.False(
                await ScalarAsync<bool>(
                    connection,
                    $"SELECT EXISTS (SELECT 1 FROM health.resource WHERE \"Id\" = '{healthResourceId}')"
                )
            );
            Assert.False(
                await ScalarAsync<bool>(
                    connection,
                    $"SELECT EXISTS (SELECT 1 FROM finance.plaid_item WHERE \"Id\" = '{item.Id}')"
                )
            );
            Assert.False(
                await ScalarAsync<bool>(
                    connection,
                    $"SELECT EXISTS (SELECT 1 FROM pets.pet_alias WHERE \"Id\" = '{aliasId}')"
                )
            );
            var deniedInvalidScopeWrite = await Assert.ThrowsAsync<Npgsql.PostgresException>(
                async () =>
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText =
                        $"INSERT INTO health.provider (\"Id\", \"HouseholdId\", \"Name\", \"CreatedAt\") VALUES ('{Guid.NewGuid()}', '{fx.HouseholdId}', 'Synthetic invalid-scope provider', now())";
                    await command.ExecuteNonQueryAsync();
                }
            );
            Assert.Contains(
                "row-level security policy",
                deniedInvalidScopeWrite.Message,
                StringComparison.OrdinalIgnoreCase
            );
        }

        await using (var settingCommand = connection.CreateCommand())
        {
            settingCommand.CommandText =
                "SELECT set_config('guardianeye.household_id', @other_household, false)";
            settingCommand.Parameters.Add(
                new NpgsqlParameter<string>("other_household", Guid.NewGuid().ToString())
            );
            await settingCommand.ExecuteScalarAsync();
        }
        var deniedProviderInsert = await Assert.ThrowsAsync<Npgsql.PostgresException>(async () =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"INSERT INTO health.provider (\"Id\", \"HouseholdId\", \"Name\", \"CreatedAt\") VALUES ('{Guid.NewGuid()}', '{fx.HouseholdId}', 'Synthetic denied provider', now())";
            await command.ExecuteNonQueryAsync();
        });
        Assert.Contains(
            "row-level security policy",
            deniedProviderInsert.Message,
            StringComparison.OrdinalIgnoreCase
        );

        var deniedItemInsert = await Assert.ThrowsAsync<Npgsql.PostgresException>(async () =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"INSERT INTO finance.plaid_item (\"Id\", \"HouseholdId\", \"SubjectId\", \"ItemId\", \"AccessTokenSecretId\", \"InstitutionName\", \"ConnectedAt\") VALUES ('{Guid.NewGuid()}', '{fx.HouseholdId}', '{person.Id}', 'synthetic-denied-item', 'synthetic-secret', 'Synthetic bank', now())";
            await command.ExecuteNonQueryAsync();
        });
        Assert.Contains(
            "row-level security policy",
            deniedItemInsert.Message,
            StringComparison.OrdinalIgnoreCase
        );

        var deniedAliasInsert = await Assert.ThrowsAsync<Npgsql.PostgresException>(async () =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"INSERT INTO pets.pet_alias (\"Id\", \"PetId\", \"Alias\") VALUES ('{Guid.NewGuid()}', '{person.Id}', 'Synthetic denied alias')";
            await command.ExecuteNonQueryAsync();
        });
        Assert.Contains(
            "row-level security policy",
            deniedAliasInsert.Message,
            StringComparison.OrdinalIgnoreCase
        );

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

    /// <summary>Fact claims, their conflicts and care reminders are invisible and unwritable from another household's scope.</summary>
    [DbFact]
    public async Task FactClaimsConflictsAndRemindersAreScopedToTheirHousehold()
    {
        var person = fx.NewPerson("RlsFacts");
        var existing = new FactClaim
        {
            HouseholdId = fx.HouseholdId,
            SubjectId = person.Id,
            Lens = "health",
            FactKey = "synthetic-existing",
            Value = "{\"v\":1}",
            Source = "synthetic",
            IsEffective = true,
        };
        var incoming = new FactClaim
        {
            HouseholdId = fx.HouseholdId,
            SubjectId = person.Id,
            Lens = "health",
            FactKey = "synthetic-existing",
            Value = "{\"v\":2}",
            Source = "synthetic",
            ClaimStatus = "pending",
        };
        var conflict = new FactConflict
        {
            HouseholdId = fx.HouseholdId,
            SubjectId = person.Id,
            Lens = "health",
            FactKey = "synthetic-existing",
            ExistingClaimId = existing.Id,
            IncomingClaimId = incoming.Id,
        };
        var reminder = new CareReminder
        {
            HouseholdId = fx.HouseholdId,
            SubjectId = person.Id,
            Domain = "health",
            EventKey = "synthetic-" + Guid.NewGuid().ToString("N"),
            ItemKind = "test",
            ItemDisplay = "Synthetic reminder",
        };
        await using (var seed = fx.Core())
        {
            seed.FactClaims.AddRange(existing, incoming);
            await seed.SaveChangesAsync();
            seed.FactConflicts.Add(conflict);
            seed.CareReminders.Add(reminder);
            await seed.SaveChangesAsync();
        }
        var connectionString = new NpgsqlConnectionStringBuilder(fx.ConnectionString)
        {
            MaxPoolSize = 1,
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseGuardianEyePostgres(connectionString, CoreModel.Schema)
            .Options;
        await using var db = new CoreDbContext(options);
        // Keep the same session open so the manual scope change survives the EF reads and write.
        await db.Database.OpenConnectionAsync();
        Assert.True(await db.FactClaims.AnyAsync(c => c.Id == existing.Id));
        Assert.True(await db.FactConflicts.AnyAsync(c => c.Id == conflict.Id));
        Assert.True(await db.CareReminders.AnyAsync(r => r.Id == reminder.Id));

        var connection = db.Database.GetDbConnection();
        await using (var settingCommand = connection.CreateCommand())
        {
            settingCommand.CommandText =
                "SELECT set_config('guardianeye.household_id', @other_household, false)";
            settingCommand.Parameters.Add(
                new NpgsqlParameter<string>("other_household", Guid.NewGuid().ToString())
            );
            await settingCommand.ExecuteScalarAsync();
        }
        Assert.False(await db.FactClaims.AnyAsync(c => c.Id == existing.Id));
        Assert.False(await db.FactConflicts.AnyAsync(c => c.Id == conflict.Id));
        Assert.False(await db.CareReminders.AnyAsync(r => r.Id == reminder.Id));

        db.CareReminders.Add(
            new CareReminder
            {
                HouseholdId = Guid.NewGuid(),
                SubjectId = person.Id,
                Domain = "health",
                EventKey = "synthetic-cross-" + Guid.NewGuid().ToString("N"),
                ItemKind = "test",
                ItemDisplay = "Synthetic cross-household reminder",
            }
        );
        var rejected = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains(
            "row-level security policy",
            rejected.GetBaseException().Message,
            StringComparison.OrdinalIgnoreCase
        );
    }

    /// <summary>
    /// A clinic belongs to one household: another household's scope cannot list it, match it by name, update it by id or insert one for
    /// itself, and a refused update leaves the original row unchanged.
    /// </summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [DbFact]
    public async Task ClinicsAreScopedToTheirHousehold()
    {
        var name = "Example Clinic " + Guid.NewGuid().ToString("N")[..8];
        var clinic = new Clinic
        {
            HouseholdId = fx.HouseholdId,
            Name = name,
            NameKey = GuardianEye.Core.Text.NameKey.Normalize(name),
            PortalAddress = "https://portal.example.org/original",
            PortalKind = "Shepherd",
        };
        await using (var seed = fx.Pets())
        {
            seed.Clinics.Add(clinic);
            await seed.SaveChangesAsync();
        }
        var connectionString = new NpgsqlConnectionStringBuilder(fx.ConnectionString)
        {
            MaxPoolSize = 1,
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<GuardianEye.Lens.Pets.PetsDbContext>()
            .UseGuardianEyePostgres(connectionString, GuardianEye.Lens.Pets.PetsDbContext.Schema)
            .Options;
        await using var db = new GuardianEye.Lens.Pets.PetsDbContext(options);
        // Keep the same session open so the manual scope changes apply to every read and write below.
        await db.Database.OpenConnectionAsync();
        var connection = db.Database.GetDbConnection();
        Assert.True(await db.Clinics.AnyAsync(c => c.Id == clinic.Id));

        await SetScopeAsync(connection, Guid.NewGuid().ToString());
        Assert.False(await db.Clinics.AnyAsync(c => c.Id == clinic.Id));
        Assert.False(await db.Clinics.AnyAsync(c => c.NameKey == clinic.NameKey));
        Assert.Equal(
            0,
            await db
                .Clinics.Where(c => c.Id == clinic.Id)
                .ExecuteUpdateAsync(set =>
                    set.SetProperty(c => c.PortalAddress, "https://portal.example.org/hijacked")
                )
        );

        db.Clinics.Add(
            new Clinic
            {
                HouseholdId = fx.HouseholdId,
                Name = "Example Clinic cross " + Guid.NewGuid().ToString("N")[..8],
                NameKey = "examplecliniccross" + Guid.NewGuid().ToString("N")[..8],
                PortalAddress = "https://portal.example.org/cross",
            }
        );
        var rejected = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains(
            "row-level security policy",
            rejected.GetBaseException().Message,
            StringComparison.OrdinalIgnoreCase
        );
        db.ChangeTracker.Clear();

        await SetScopeAsync(connection, fx.HouseholdId.ToString());
        var after = await db.Clinics.SingleAsync(c => c.Id == clinic.Id);
        Assert.Equal("https://portal.example.org/original", after.PortalAddress);
        Assert.Equal("Shepherd", after.PortalKind);
    }

    private static async Task SetScopeAsync(
        System.Data.Common.DbConnection connection,
        string household
    )
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT set_config('guardianeye.household_id', @household, false)";
        command.Parameters.Add(new NpgsqlParameter<string>("household", household));
        await command.ExecuteScalarAsync();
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
