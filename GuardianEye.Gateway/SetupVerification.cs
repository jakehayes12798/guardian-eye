using System.ComponentModel;
using System.Text.Json;
using GuardianEye.Core.Configuration;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Finance;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Pets;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;
using Npgsql;

namespace GuardianEye.Gateway;

/// <summary>One installation check with a result and a safe operator action.</summary>
public sealed record SetupCheck(string Check, bool Passed, string Message);

/// <summary>Reports installation readiness without writing configuration or household data.</summary>
[McpServerToolType]
public sealed class SetupVerification(
    IConfiguration configuration,
    GatewayOptions options,
    IReadOnlyList<ComponentVersion> components,
    IServiceProvider services
)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    /// <summary>Formats setup checks for the console and MCP tool.</summary>
    public static string FormatReport(IReadOnlyList<SetupCheck> checks) =>
        JsonSerializer.Serialize(checks, Json);

    /// <summary>Checks local prerequisites, database migrations, running components, and basic access setup.</summary>
    [McpServerTool(Name = "verify_guardianeye_setup", ReadOnly = true)]
    [Description(
        "Reports pass or fail and next steps for the GuardianEye installation, without including credentials or household records."
    )]
    public Task<string> VerifyAsync(CancellationToken cancellationToken = default) =>
        ToolErrors.RunAsync("verify_guardianeye_setup", async () =>
            FormatReport(await CheckAsync(cancellationToken))
        );

    /// <summary>Returns the individual setup results to the console entry point.</summary>
    public async Task<IReadOnlyList<SetupCheck>> CheckAsync(
        CancellationToken cancellationToken = default
    )
    {
        var checks = new List<SetupCheck> { CheckDatabaseSetting(configuration) };
        var documentRoot = configuration["GuardianEye:Documents:Root"]
            ?? "C:/Dev/guardianeye-documents";
        var hasDocuments = Directory.Exists(documentRoot);
        checks.Add(
            new(
                "Document folder",
                hasDocuments,
                hasDocuments
                    ? "The configured documents folder exists."
                    : "The documents folder is missing or inaccessible. Check GuardianEye:Documents:Root and the Gateway service's folder access."
            )
        );

        foreach (var component in components)
            checks.Add(new(component.Component + " build", true, component.Version));

        var coreReady = await RecordMigrationsAsync<CoreDbContext>("core");
        await RecordMigrationsAsync<PetsDbContext>("pets");
        await RecordMigrationsAsync<HealthDbContext>("health");
        await RecordMigrationsAsync<FinanceDbContext>("finance");

        if (coreReady)
        {
            try
            {
                await using var db = await services
                    .GetRequiredService<IDbContextFactory<CoreDbContext>>()
                    .CreateDbContextAsync(cancellationToken);
                var people = db.DataSubjects.Where(s => s.Kind == DataSubjectKind.Person);
                var accounts = db.Set<PersonAccount>();
                var logins = await accounts
                    .Where(a =>
                        people.Any(p => p.Id == a.PersonId && p.HouseholdId == a.HouseholdId)
                    )
                    .Select(a => a.Login)
                    .ToListAsync(cancellationToken);
                var configured = options
                    .Users.Select(u => u.Subject)
                    .ToHashSet(StringComparer.Ordinal);
                var allLinked = configured.Count > 0 && configured.IsSubsetOf(logins);
                checks.Add(
                    new(
                        "Person login links",
                        allLinked,
                        allLinked
                            ? "Configured Gateway users have household person login links."
                            : "A configured Gateway user is missing a login link, or Gateway:Users is empty. Check the approved member list and run the household member setup for missing links."
                    )
                );

                var grants = db.Set<AccessGrant>()
                    .Where(g =>
                        g.RevokedAt == null
                        && (g.ExpiresAt == null || g.ExpiresAt > DateTimeOffset.UtcNow)
                    );
                var invalidGrant = await grants.AnyAsync(
                    g =>
                        !people.Any(p => p.Id == g.GranteeId && p.HouseholdId == g.HouseholdId)
                        || !db.DataSubjects.Any(s =>
                            s.Id == g.SubjectId && s.HouseholdId == g.HouseholdId
                        ),
                    cancellationToken
                );
                checks.Add(
                    new(
                        "Access grant references",
                        !invalidGrant,
                        invalidGrant
                            ? "An active grant references a missing household subject or grantee. Compare active grants with the household's intended sharing and repair the affected grant."
                            : "Active grants reference existing household subjects and grantees. Confirm intended cross-person grants with the member who owns the data."
                    )
                );
            }
            catch (NpgsqlException ex)
            {
                checks.Add(
                    new(
                        "Household access data",
                        false,
                        $"PostgreSQL could not read the access setup ({ex.SqlState ?? ex.GetType().Name}). Check Gateway read grants on the core schema and run verification again."
                    )
                );
            }
        }
        else
        {
            checks.Add(
                new(
                    "Household access data",
                    false,
                    "The core schema check failed. Apply the pending core migrations or restore database access, then re-run verification."
                )
            );
        }

        return checks;

        async Task<bool> RecordMigrationsAsync<T>(string schema)
            where T : DbContext
        {
            try
            {
                await using var db = await services
                    .GetRequiredService<IDbContextFactory<T>>()
                    .CreateDbContextAsync(cancellationToken);
                var missing = (
                    await db.Database.GetPendingMigrationsAsync(cancellationToken)
                ).ToArray();
                checks.Add(
                    new(
                        schema + " migrations",
                        missing.Length == 0,
                        missing.Length == 0
                            ? "All migrations for this build are applied."
                            : $"Pending migrations for {schema}: {string.Join(", ", missing)}. Run Gateway --migrate with the database owner connection."
                    )
                );
                return missing.Length == 0;
            }
            catch (ArgumentException)
            {
                checks.Add(
                    new(
                        schema + " migrations",
                        false,
                        "The PostgreSQL connection string contains an unsupported setting or malformed value. Check the database connection configuration or Bitwarden secret and retry."
                    )
                );
                return false;
            }
            catch (NpgsqlException ex)
            {
                checks.Add(
                    new(
                        schema + " migrations",
                        false,
                        $"PostgreSQL could not read the migration history ({ex.SqlState ?? ex.GetType().Name}). Check database reachability, the configured credential, and read grants for the schema's migration history."
                    )
                );
                return false;
            }
        }
    }

    /// <summary>Checks whether the database connection setting is present without including its value.</summary>
    public static SetupCheck CheckDatabaseSetting(IConfiguration config)
    {
        var configured =
            !string.IsNullOrWhiteSpace(config[DatabaseConnection.ConnectionStringKey])
            || !string.IsNullOrWhiteSpace(config[DatabaseConnection.SecretIdKey]);
        return new(
            "Database connection setting",
            configured,
            configured
                ? "A database connection or Bitwarden reference is configured."
                : $"Configure {DatabaseConnection.SecretIdKey} using the host quickstart, then retry verification."
        );
    }
}
