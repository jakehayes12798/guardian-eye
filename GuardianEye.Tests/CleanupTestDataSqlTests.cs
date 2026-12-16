using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Pets.Tools;
using Npgsql;

namespace GuardianEye.Tests;

/// <summary>
/// The cleanup script's SQL (scripts/sql/cleanup-test-data.sql, issue #323) removes machine-named test pets and providers, keeps real ones,
/// and keeps a provider that health records still refer to. Fixtures are synthetic; the run is rolled back so the scratch database is unchanged.
/// </summary>
[Collection("db")]
public sealed class CleanupTestDataSqlTests(DbFixture fx)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private static readonly string Sql = File.ReadAllText(
        Path.Combine(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")),
            "scripts",
            "sql",
            "cleanup-test-data.sql"
        )
    );

    private async Task<Provider> AddProvider(string name)
    {
        await using var db = fx.Health();
        var provider = new Provider { HouseholdId = fx.HouseholdId, Name = name };
        db.Providers.Add(provider);
        await db.SaveChangesAsync();
        return provider;
    }

    /// <summary>
    /// Runs the cleanup in a rolled-back transaction against synthetic pets and providers: machine-named ones are removed, real ones
    /// (including a real provider that merely starts with "Synthetic") are left alone, and a provider that health records still
    /// refer to is kept with the database's foreign-key reason.
    /// </summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [DbFact]
    public async Task Test_pets_and_providers_are_removed_and_real_and_referenced_ones_are_kept()
    {
        var person = fx.NewPerson("Cleanup");
        using var _ = DbFixture.As(person.Login);
        var tag = Tag();
        var tools = fx.Get<PetsTools>();
        var junkPet = "Portal-" + tag;
        var realPet = "Example Real Cat " + tag;
        await tools.AddPet(junkPet, "Cat");
        await tools.AddPet(realPet, "Cat");
        var realProvider = await AddProvider("Example Health " + tag);
        var syntheticSounding = await AddProvider("Synthetic Health Partners " + tag);
        await AddProvider("Example Health " + tag + "-0a1b2c3d");
        await AddProvider("Epic-" + tag);
        var referenced = await AddProvider("Provider-" + tag + "ab");
        await using (var db = fx.Health())
        {
            db.Resources.Add(
                new HealthResource
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = person.Id,
                    ProviderId = referenced.Id,
                    ResourceType = "Condition",
                    FhirId = "synthetic-condition",
                    Resource = "{\"resourceType\":\"Condition\",\"id\":\"synthetic-condition\"}",
                }
            );
            await db.SaveChangesAsync();
        }

        await using var connection = new NpgsqlConnection(fx.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var scope = connection.CreateCommand())
        {
            scope.Transaction = transaction;
            scope.CommandText = "SELECT set_config('guardianeye.household_id', @household, true)";
            scope.Parameters.AddWithValue("household", fx.HouseholdId.ToString());
            await scope.ExecuteScalarAsync();
        }
        await using (var run = connection.CreateCommand())
        {
            run.Transaction = transaction;
            run.CommandText = Sql;
            await run.ExecuteNonQueryAsync();
        }
        var outcomes = new Dictionary<string, (string Outcome, string? Reason)>();
        await using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT name, outcome, reason FROM cleanup_result";
            await using var reader = await read.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                outcomes[reader.GetString(0)] = (
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2)
                );
            }
        }
        var remainingPets = new List<string>();
        await using (var pets = connection.CreateCommand())
        {
            pets.Transaction = transaction;
            pets.CommandText =
                "SELECT \"DisplayName\" FROM core.data_subject WHERE \"DisplayName\" = ANY(@names)";
            pets.Parameters.AddWithValue("names", new[] { junkPet, realPet });
            await using var reader = await pets.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                remainingPets.Add(reader.GetString(0));
            }
        }
        var remainingProviders = new List<string>();
        await using (var providers = connection.CreateCommand())
        {
            providers.Transaction = transaction;
            providers.CommandText =
                "SELECT \"Name\" FROM health.provider WHERE \"Name\" LIKE @pattern";
            providers.Parameters.AddWithValue("pattern", "%" + tag + "%");
            await using var reader = await providers.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                remainingProviders.Add(reader.GetString(0));
            }
        }
        await transaction.RollbackAsync();

        Assert.Equal("removed", outcomes[junkPet].Outcome);
        Assert.DoesNotContain(realPet, outcomes.Keys);
        Assert.Equal([realPet], remainingPets);
        Assert.Equal("removed", outcomes["Epic-" + tag].Outcome);
        Assert.Equal("removed", outcomes["Example Health " + tag + "-0a1b2c3d"].Outcome);
        var kept = outcomes[referenced.Name];
        Assert.Equal("kept", kept.Outcome);
        Assert.Contains("foreign key", kept.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(realProvider.Name, outcomes.Keys);
        Assert.DoesNotContain(syntheticSounding.Name, outcomes.Keys);
        Assert.Equal(
            new[] { realProvider.Name, syntheticSounding.Name, referenced.Name }.OrderBy(
                n => n,
                StringComparer.Ordinal
            ),
            remainingProviders.OrderBy(n => n, StringComparer.Ordinal)
        );
    }

    /// <summary>
    /// The SQL's provider rule must give the same answer as <see cref="ProviderNameMatcher.IsTestEntry">ProviderNameMatcher.IsTestEntry</see>
    /// for machine-made names, real names and explicit test kinds, so the cleanup never deletes a provider the product treats as real.
    /// </summary>
    /// <returns>A task that completes when every name has been compared.</returns>
    [DbFact]
    public async Task The_sql_provider_rule_agrees_with_the_shared_classifier()
    {
        (string Name, string? Kind)[] cases =
        [
            ("Epic-1a2b3c4d", null),
            ("Prov-1a2b3c4d", ""),
            ("Provider-1A2B3C4D", null),
            ("Provider-6d040a4bfb", null),
            ("CcdaProv-54febf23", null),
            ("Synthetic provider 3f2504e0-4f89-11d3-9a0c-0305e82c3301", null),
            ("Synthetic 3f2504e04f8911d39a0c0305e82c3301", null),
            ("Synthetic long identity provider 3f2504e04f8911d39a0c0305e82c3301", " "),
            ("Anything at all", "test"),
            ("Anything at all", " TEST "),
            ("Aultman OneChart", null),
            ("Axess Pointe Community Health Inc.", "Community health center"),
            ("Epic Systems Clinic", null),
            ("Synthetic Health Partners", null),
            ("Synthetic other provider", null),
            ("Epic-1a2b3c4d", "Health system (Epic)"),
            ("Provider-6d040a4bfbc", null),
            ("CcdaProv Health", null),
        ];
        await using var connection = new NpgsqlConnection(fx.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var scope = connection.CreateCommand())
        {
            scope.Transaction = transaction;
            scope.CommandText = "SELECT set_config('guardianeye.household_id', @household, true)";
            scope.Parameters.AddWithValue("household", fx.HouseholdId.ToString());
            await scope.ExecuteScalarAsync();
        }
        await using (var run = connection.CreateCommand())
        {
            run.Transaction = transaction;
            run.CommandText = Sql;
            await run.ExecuteNonQueryAsync();
        }
        foreach (var (name, kind) in cases)
        {
            await using var ask = connection.CreateCommand();
            ask.Transaction = transaction;
            ask.CommandText = "SELECT pg_temp.is_test_provider(@name, @kind)";
            ask.Parameters.AddWithValue("name", name);
            ask.Parameters.AddWithValue("kind", (object?)kind ?? DBNull.Value);
            var sql = (bool)(await ask.ExecuteScalarAsync())!;
            Assert.True(
                sql == ProviderNameMatcher.IsTestEntry(name, kind),
                $"The cleanup SQL and ProviderNameMatcher.IsTestEntry disagree about '{name}' (kind '{kind}'): SQL says {sql}. Next step: keep the regexes in scripts/sql/cleanup-test-data.sql identical to the ones in ProviderNameMatcher."
            );
        }
        await transaction.RollbackAsync();
    }
}
