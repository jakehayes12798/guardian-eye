using GuardianEye.Lens.Health.Models;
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
        Assert.Equal(
            new[] { realProvider.Name, referenced.Name }.OrderBy(n => n, StringComparer.Ordinal),
            remainingProviders.OrderBy(n => n, StringComparer.Ordinal)
        );
    }
}
