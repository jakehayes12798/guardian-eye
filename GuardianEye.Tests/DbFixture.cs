using GuardianEye.Core.Auditing;
using GuardianEye.Data;
using GuardianEye.Lens.Finance;
using GuardianEye.Lens.Finance.Interfaces;
using GuardianEye.Lens.Finance.Services;
using GuardianEye.Lens.Finance.Tools;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Health.Tools;
using GuardianEye.Lens.Pets;
using GuardianEye.Lens.Pets.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GuardianEye.Tests;

/// <summary>
/// These tests run against a SCRATCH PostgreSQL database named by GUARDIANEYE_TEST_DB (a normal connection string).
/// Never point it at the real database: tests create people and grants, and the audit tables are append-only.
/// Without the variable, tests are skipped.
/// </summary>
public sealed class DbFactAttribute : FactAttribute
{
    public const string Variable = "GUARDIANEYE_TEST_DB";

    public DbFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Set {Variable} to a scratch database connection string to run this test.";
    }
}

public sealed class DbFixture : IDisposable
{
    public string? ConnectionString { get; } =
        Environment.GetEnvironmentVariable(DbFactAttribute.Variable);
    public string DocumentRoot { get; } =
        Path.Combine(Path.GetTempPath(), "ge-tests-" + Guid.NewGuid().ToString("N"));
    public ServiceProvider? Services { get; }
    public Guid HouseholdId { get; private set; }

    public DbFixture()
    {
        if (ConnectionString is null)
            return;
        EnsureScratchDatabase(ConnectionString);
        var services = new ServiceCollection();
        services.AddHealthLens(ConnectionString, DocumentRoot);
        services.AddSingleton<HealthTools>();
        var plaidConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["GuardianEye:Plaid:ClientIdSecretId"] = "test-id",
                    ["GuardianEye:Plaid:ClientSecretSecretId"] = "test-secret",
                    ["GuardianEye:Plaid:TokenProjectId"] = "test-project",
                    ["GuardianEye:Plaid:PublicUrl"] = "https://gateway.test.example",
                    ["Gateway:PublicUrl"] = "https://gateway.test.example",
                }
            )
            .Build();
        services.AddFinanceLens(ConnectionString, plaidConfig);
        // No call ever reaches Plaid or Secrets Manager in tests: later registrations replace the real source and token store.
        services.AddSingleton<FakeFinanceSource>();
        services.AddSingleton<IFinanceSource>(sp => sp.GetRequiredService<FakeFinanceSource>());
        services.AddSingleton<FakeTokenStore>();
        services.AddSingleton<IPlaidTokenStore>(sp => sp.GetRequiredService<FakeTokenStore>());
        services.AddSingleton<FinanceTools>();
        services.AddPetsLens(ConnectionString, DocumentRoot);
        services.AddSingleton<PetsTools>();
        Services = services.BuildServiceProvider();

        using var core = Services
            .GetRequiredService<IDbContextFactory<CoreDbContext>>()
            .CreateDbContext();
        core.Database.Migrate();
        using var health = Services
            .GetRequiredService<IDbContextFactory<HealthDbContext>>()
            .CreateDbContext();
        health.Database.Migrate();
        using var finance = Services
            .GetRequiredService<IDbContextFactory<FinanceDbContext>>()
            .CreateDbContext();
        finance.Database.Migrate();
        using var pets = Services
            .GetRequiredService<IDbContextFactory<PetsDbContext>>()
            .CreateDbContext();
        pets.Database.Migrate();
        var hh = core.Households.FirstOrDefault()
            ?? core.Households.Add(new Household { Name = "Test household" }).Entity;
        core.SaveChanges();
        HouseholdId = hh.Id;
        Directory.CreateDirectory(Path.Combine(DocumentRoot, "Pending"));
        Directory.CreateDirectory(Path.Combine(DocumentRoot, "Processed"));
    }

    public T Get<T>()
        where T : notnull => Services!.GetRequiredService<T>();

    public CoreDbContext Core() => Get<IDbContextFactory<CoreDbContext>>().CreateDbContext();

    public FinanceDbContext Finance() =>
        Get<IDbContextFactory<FinanceDbContext>>().CreateDbContext();

    public HealthDbContext Health() => Get<IDbContextFactory<HealthDbContext>>().CreateDbContext();

    public PetsDbContext Pets() => Get<IDbContextFactory<PetsDbContext>>().CreateDbContext();

    /// <summary>Builds a provider that can be saved repeatedly in a reusable scratch household.</summary>
    internal GuardianEye.Lens.Health.Models.Provider NewHealthProvider(string label) =>
        new() { HouseholdId = HouseholdId, Name = label + " " + Guid.NewGuid().ToString("N") };

    /// <summary>
    /// Refuses a connection string whose database is not clearly a scratch one. These tests create people, providers and grants and the audit
    /// tables are append-only, so running them against the real database leaves junk behind that cannot be cleaned up.
    /// </summary>
    /// <param name="connectionString">The connection string named by <see cref="DbFactAttribute.Variable">GUARDIANEYE_TEST_DB</see>.</param>
    /// <exception cref="InvalidOperationException">The database name does not contain "test".</exception>
    internal static void EnsureScratchDatabase(string connectionString)
    {
        var database = new Npgsql.NpgsqlConnectionStringBuilder(connectionString).Database;
        if (database is null || !database.Contains("test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"{DbFactAttribute.Variable} points at the database '{database ?? "(none)"}', which is not clearly a scratch database: its name must contain 'test'. Running these tests there would leave synthetic people and providers in it. Next step: run scripts/create-test-database.ps1 -Run, or point {DbFactAttribute.Variable} at a database such as 'guardianeye_test'."
            );
    }

    /// <summary>Creates a person and a login for them; returns both.</summary>
    public (Guid Id, string Login, string Name) NewPerson(string prefix = "P")
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        using var core = Core();
        var s = new DataSubject
        {
            HouseholdId = HouseholdId,
            Kind = DataSubjectKind.Person,
            DisplayName = $"{prefix}-{tag}",
        };
        core.DataSubjects.Add(s);
        var login = $"https://test.example/|test|{tag}";
        core.PersonAccounts.Add(
            new PersonAccount
            {
                HouseholdId = HouseholdId,
                Login = login,
                PersonId = s.Id,
            }
        );
        core.SaveChanges();
        return (s.Id, login, s.DisplayName);
    }

    public static IDisposable As(string login) =>
        AuditContext.Begin(login, "test", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Services?.Dispose();
        try
        {
            if (Directory.Exists(DocumentRoot))
                Directory.Delete(DocumentRoot, true);
        }
        catch
        { /* best effort */
        }
    }
}

[CollectionDefinition("db")]
public class DbCollection : ICollectionFixture<DbFixture>;
