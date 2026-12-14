using GuardianEye.Core.Configuration;
using GuardianEye.Core.Import;
using GuardianEye.Core.Logging;
using GuardianEye.Data;
using GuardianEye.Lens.Health;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

const string LogPath = "C:/Dev/logs/guardianeye-health.log";
const string DocumentRootKey = "GuardianEye:Documents:Root";

// Administrative commands (run on the PC; they are not MCP tools):
//   --migrate                                   apply core and health migrations, create the import folders
//   --reflag-medications                        raise existing psychiatric/ADHD/sleep medication records to sensitive
//   --reimport-documents                        re-run stored XML documents through the current mapper
//   --health-sync [--health-base <url>] [--dry-run] [--probe-refresh] [--person "Name" --provider "Name"]
//                                               sign in to a health system (SMART, PKCE) and import your own record;
//                                               the default endpoint is Epic's sandbox, which only allows --dry-run
//   --health-connect --health-base <url> --person "Name" --provider "Name" [--health-secret-id <Secrets Manager id of this health system's client secret>]
//                                               sign in once on this PC and save a refresh token (Secrets Manager) so the record can be refreshed
//                                               (a person can also connect from chat with the start_health_connection tool, served by the gateway)
//   --health-sync-all                             refresh every connected record with no sign-in (run this on a schedule; exits 1 if any fails)
//   --health-status                               list connections: last synced, and which need a new sign-in
//   --add-person "Name"                         add a person
//   --rename-person "Old name" --to "New name"  change how GuardianEye names a person (records follow the person, not the name)
//   --link-account "<login>" --person "Name"    link a login (issuer|sub, or "local") to a person
//   --add-guardian "Guardian" --child "Name"    record an active guardianship starting today
static string? Arg(string[] a, string name)
{
    var i = Array.IndexOf(a, name);
    return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
}

// A secret's value comes from Bitwarden Secrets Manager (BWS_ACCESS_TOKEN and the bws CLI); configuration holds only its id.
static string? ReadVaultSecret(string? secretId, string what) =>
    GuardianEye.Lens.Health.Services.VaultSecrets.Read(secretId, what);

var migrate = args.Contains("--migrate");
var checkHealth = args.Contains("--check-health");
var reflag = args.Contains("--reflag-medications");
var reimport = args.Contains("--reimport-documents");
var healthSync = args.Contains("--health-sync");
var healthConnect = args.Contains("--health-connect");
var healthSyncAll = args.Contains("--health-sync-all");
var healthStatus = args.Contains("--health-status");
var admin =
    migrate
    || reflag
    || reimport
    || healthSync
    || healthConnect
    || healthSyncAll
    || healthStatus
    || args.Contains("--add-person")
    || args.Contains("--rename-person")
    || args.Contains("--link-account")
    || args.Contains("--add-guardian");

// stdout is the MCP transport in server mode, so the console sink is only safe for administrative commands.
SerilogSetup.Configure(includeConsoleSink: admin && !checkHealth, path: LogPath);

try
{
    var builder = Host.CreateApplicationBuilder(Array.Empty<string>());
    builder.Configuration.AddUserSecrets<HealthDbContext>(optional: true).AddEnvironmentVariables();
    builder.Logging.ClearProviders();
    builder.Logging.AddSerilog();

    var connectionString = DatabaseConnection.Resolve(
        builder.Configuration,
        "GuardianEye.Lens.Health"
    );
    var documentRoot = builder.Configuration[DocumentRootKey] ?? "C:/Dev/guardianeye-documents";
    builder.Services.AddHealthLens(
        connectionString,
        documentRoot,
        DocumentFiles.FromConfiguration(builder.Configuration)
    );

    if (checkHealth)
    {
        using var host = builder.Build();
        await LensReadiness.VerifyAsync<HealthDbContext>(host.Services);
        Console.WriteLine("Lens is ready.");
        return;
    }

    if (admin)
    {
        using var host = builder.Build();
        var coreFactory = host.Services.GetRequiredService<IDbContextFactory<CoreDbContext>>();

        if (migrate)
        {
            await using (var core = await coreFactory.CreateDbContextAsync())
                await core.Database.MigrateAsync();
            await using (
                var health = await host
                    .Services.GetRequiredService<IDbContextFactory<HealthDbContext>>()
                    .CreateDbContextAsync()
            )
                await health.Database.MigrateAsync();
            Directory.CreateDirectory(Path.Combine(documentRoot, "Pending"));
            Directory.CreateDirectory(Path.Combine(documentRoot, "Processed"));
            Console.WriteLine("Database is up to date.");
            return;
        }

        if (healthStatus)
        {
            await using var health = await host
                .Services.GetRequiredService<
                    IDbContextFactory<GuardianEye.Lens.Health.HealthDbContext>
                >()
                .CreateDbContextAsync();
            var rows = await (
                from c in health.HealthConnections
                join p in health.Providers on c.ProviderId equals p.Id
                select new
                {
                    c.Id,
                    c.SubjectId,
                    Provider = p.Name,
                    c.Status,
                    c.LastSyncedAt,
                    c.LastError,
                }
            ).ToListAsync();
            if (rows.Count == 0)
            {
                Console.WriteLine("No health connections. Add one with --health-connect.");
                return;
            }
            await using var core = await coreFactory.CreateDbContextAsync();
            foreach (var r in rows)
            {
                var person = await core
                    .DataSubjects.Where(s => s.Id == r.SubjectId)
                    .Select(s => s.DisplayName)
                    .FirstAsync();
                Console.WriteLine(
                    $"{person} / {r.Provider}: {r.Status}, last synced {(r.LastSyncedAt is { } t ? t.ToString("u") : "never")}{(r.LastError is { Length: > 0 } e ? " (last error: " + e + ")" : "")}"
                );
            }
            return;
        }

        if (healthConnect || healthSyncAll)
        {
            // Two runs at once would race on the rotating refresh token, so only one may run.
            using var gate =
                await new GuardianEye.Lens.Health.Services.HealthSyncGate().TryEnterAsync(
                    TimeSpan.Zero
                ) ?? throw new InvalidOperationException("Another health sync is already running.");
            var clientId = builder.Configuration["GuardianEye:HealthSystems:ClientId"] ?? "";
            if (healthConnect && string.IsNullOrWhiteSpace(clientId))
                throw new InvalidOperationException(
                    "Missing 'GuardianEye:HealthSystems:ClientId' in user secrets for --health-connect."
                );
            var defaultSecretId = builder.Configuration["GuardianEye:HealthSystems:ClientSecretId"];
            var projectId = builder.Configuration["GuardianEye:HealthSystems:TokenProjectId"]
                ?? throw new InvalidOperationException(
                    "Missing 'GuardianEye:HealthSystems:TokenProjectId' (the Secrets Manager project that holds refresh tokens)."
                );
            var connector = new GuardianEye.Lens.Health.Services.HealthSystemConnector(
                host.Services.GetRequiredService<
                    IDbContextFactory<GuardianEye.Lens.Health.HealthDbContext>
                >(),
                host.Services.GetRequiredService<GuardianEye.Lens.Health.Services.HealthImporter>(),
                documentRoot,
                new GuardianEye.Lens.Health.Services.BwsRefreshTokenStore(projectId)
            );
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(60),
            };

            if (healthSyncAll)
            {
                var results = await connector.SyncAllAsync(
                    http,
                    clientId,
                    null,
                    CancellationToken.None,
                    (id, _) =>
                        Task.FromResult(
                            ReadVaultSecret(id ?? defaultSecretId, "health portal client secret")
                        )
                );
                foreach (var r in results)
                    Console.WriteLine(
                        $"{r.Person} / {r.Provider}: {(r.Succeeded ? "ok" : "FAILED")} - {r.Message}"
                    );
                Console.WriteLine(
                    results.Count == 0
                        ? "No active health connections."
                        : $"{results.Count(r => r.Succeeded)} of {results.Count} refreshed."
                );
                if (results.Any(r => !r.Succeeded))
                    Environment.ExitCode = 1;
                return;
            }

            var fhirBase = Arg(args, "--health-base")
                ?? throw new ArgumentException(
                    "--health-base <url> is required (the health system's FHIR R4 address)."
                );
            if (fhirBase.TrimEnd('/').Contains("fhir.epic.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Epic's sandbox holds made-up patients and cannot be connected to a real person."
                );
            await using var core = await coreFactory.CreateDbContextAsync();
            var personName = Arg(args, "--person")
                ?? throw new ArgumentException("--person \"Name\" is required.");
            var who = await core.DataSubjects.FirstOrDefaultAsync(s =>
                s.Kind == DataSubjectKind.Person && s.DisplayName == personName
            ) ?? throw new InvalidOperationException($"No person named '{personName}'.");
            var providerName = Arg(args, "--provider")
                ?? throw new ArgumentException(
                    "--provider \"Name\" is required (add it first with add_health_provider)."
                );
            await using var health = await host
                .Services.GetRequiredService<
                    IDbContextFactory<GuardianEye.Lens.Health.HealthDbContext>
                >()
                .CreateDbContextAsync();
            var provider = await health.Providers.FirstOrDefaultAsync(p =>
                p.Name.ToLower() == providerName.ToLower()
            )
                ?? throw new InvalidOperationException(
                    $"Unknown provider '{providerName}'. Add it first with add_health_provider."
                );
            var householdId = await core.Households.Select(h => h.Id).FirstAsync();
            var secretId = Arg(args, "--health-secret-id");
            var clientSecret = ReadVaultSecret(
                secretId ?? defaultSecretId,
                "health portal client secret"
            );
            var summary = await connector.ConnectAsync(
                http,
                fhirBase,
                clientId,
                clientSecret,
                8765,
                Console.WriteLine,
                householdId,
                who.Id,
                provider,
                CancellationToken.None,
                builder.Configuration["GuardianEye:HealthSystems:RedirectUri"],
                secretId
            );
            foreach (var w in summary.Warnings)
                Console.WriteLine("Warning: " + w);
            Console.WriteLine(
                $"Connected {who.DisplayName} to {provider.Name}. Imported {summary.Added} added, {summary.Updated} updated, {summary.Skipped} unchanged ({summary.Documents} C-CDA documents). Later refreshes need no sign-in: --health-sync-all."
            );
            return;
        }

        if (healthSync)
        {
            var sandbox = "https://fhir.epic.com/interconnect-fhir-oauth/api/FHIR/R4";
            var fhirBase = Arg(args, "--health-base") ?? sandbox;
            var isSandbox = fhirBase
                .TrimEnd('/')
                .Equals(sandbox, StringComparison.OrdinalIgnoreCase);
            var dryRun = args.Contains("--dry-run");
            if (isSandbox && !dryRun)
                throw new InvalidOperationException(
                    "The Epic sandbox holds made-up patients. Use --dry-run with it; nothing from it may be stored in a real person's record."
                );
            var clientId = builder.Configuration[
                isSandbox
                    ? "GuardianEye:HealthSystems:NonProdClientId"
                    : "GuardianEye:HealthSystems:ClientId"
            ]
                ?? throw new InvalidOperationException(
                    $"Missing 'GuardianEye:HealthSystems:{(isSandbox ? "NonProdClientId" : "ClientId")}' in user secrets."
                );
            // A confidential client's secret lives in Bitwarden Secrets Manager; the config holds only the secret's id.
            var clientSecret = ReadVaultSecret(
                builder.Configuration[
                    isSandbox
                        ? "GuardianEye:HealthSystems:SandboxClientSecretId"
                        : "GuardianEye:HealthSystems:ClientSecretId"
                ],
                "health portal client secret"
            );
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(60),
            };
            var probe = args.Contains("--probe-refresh");
            if (probe && !(isSandbox && dryRun))
                throw new InvalidOperationException(
                    "--probe-refresh is for the sandbox with --dry-run only."
                );
            var fetched = await GuardianEye.Lens.Health.Services.SmartFhirSync.RunAsync(
                http,
                fhirBase,
                clientId,
                8765,
                Console.WriteLine,
                CancellationToken.None,
                probe,
                clientSecret
            );
            foreach (var note in fetched.Notes)
                Console.WriteLine("Note: " + note);
            var byType = fetched
                .Resources.GroupBy(r => r.GetProperty("resourceType").GetString())
                .OrderByDescending(g => g.Count())
                .Select(g => $"{g.Key}: {g.Count()}");
            Console.WriteLine(
                $"Fetched {fetched.Resources.Count} resources ({string.Join(", ", byType)})."
            );
            var documents = fetched.Documents ?? [];
            if (documents.Count > 0)
            {
                var converted = documents
                    .Select(d => GuardianEye.Lens.Health.Services.CcdaConverter.Convert(d.Bytes))
                    .ToList();
                Console.WriteLine(
                    $"Downloaded {documents.Count} C-CDA documents; the converter read {converted.Sum(c => c.Resources.Count)} resources from them ({string.Join(", ", converted.SelectMany(c => c.Resources).GroupBy(r => r.Type).OrderByDescending(g => g.Count()).Select(g => $"{g.Key}: {g.Count()}"))})."
                );
            }
            if (dryRun)
            {
                // Sandbox samples are made-up patients, so saving one to a local file for inspection is safe; a real endpoint never is.
                if (isSandbox && Arg(args, "--save-sample") is { } samplePath)
                {
                    await File.WriteAllTextAsync(
                        samplePath,
                        GuardianEye.Lens.Health.Services.SmartFhirSync.ToBundle(fetched.Resources)
                    );
                    Console.WriteLine("Saved the sandbox sample to " + samplePath);
                }
                Console.WriteLine("Dry run: nothing was stored.");
                return;
            }

            await using var core = await coreFactory.CreateDbContextAsync();
            var personName = Arg(args, "--person")
                ?? throw new ArgumentException("--person \"Name\" is required.");
            var who = await core.DataSubjects.FirstOrDefaultAsync(s =>
                s.Kind == DataSubjectKind.Person && s.DisplayName == personName
            ) ?? throw new InvalidOperationException($"No person named '{personName}'.");
            var providerName = Arg(args, "--provider")
                ?? throw new ArgumentException(
                    "--provider \"Name\" is required (add it first with add_health_provider)."
                );
            await using var health = await host
                .Services.GetRequiredService<
                    IDbContextFactory<GuardianEye.Lens.Health.HealthDbContext>
                >()
                .CreateDbContextAsync();
            var provider = await health.Providers.FirstOrDefaultAsync(p =>
                p.Name.ToLower() == providerName.ToLower()
            )
                ?? throw new InvalidOperationException(
                    $"Unknown provider '{providerName}'. Add it first with add_health_provider."
                );
            var hh = await core.Households.Select(h => h.Id).FirstAsync();
            var oneOff = new GuardianEye.Lens.Health.Services.HealthSystemConnector(
                host.Services.GetRequiredService<
                    IDbContextFactory<GuardianEye.Lens.Health.HealthDbContext>
                >(),
                host.Services.GetRequiredService<GuardianEye.Lens.Health.Services.HealthImporter>(),
                documentRoot,
                new GuardianEye.Lens.Health.Services.BwsRefreshTokenStore("")
            );
            var imported = await oneOff.ImportAsync(hh, who.Id, provider, fetched);
            foreach (var w in imported.Warnings)
                Console.WriteLine("Warning: " + w);
            var (added, updated, skipped) = (imported.Added, imported.Updated, imported.Skipped);
            Console.WriteLine(
                $"Imported for {who.DisplayName}: {added} added, {updated} updated, {skipped} unchanged ({imported.Documents} C-CDA documents)."
            );
            return;
        }

        if (reimport)
        {
            var r = await host
                .Services.GetRequiredService<GuardianEye.Lens.Health.Services.HealthImporter>()
                .ReimportStoredXmlAsync();
            Console.WriteLine(
                $"Re-ran {r.Documents} stored documents: {r.Added} records added, {r.Updated} updated."
            );
            return;
        }

        if (reflag)
        {
            var n = await host
                .Services.GetRequiredService<GuardianEye.Lens.Health.Services.HealthImporter>()
                .ReflagMedicationsAsync();
            Console.WriteLine($"{n} medication records moved to the sensitive tier.");
            return;
        }

        // The household's people are defined in core (GuardianEye.Data.HouseholdPeople); these flags are only a front for it.
        await using var db = await coreFactory.CreateDbContextAsync();
        var people = new HouseholdPeople(db);

        if (Arg(args, "--add-person") is { } newName)
        {
            Console.WriteLine(
                await people.AddPersonAsync(newName) is null
                    ? $"'{newName}' already exists."
                    : $"Added person '{newName.Trim()}'."
            );
        }
        else if (Arg(args, "--rename-person") is { } oldName)
        {
            var renamed = await people.RenamePersonAsync(
                oldName,
                Arg(args, "--to") ?? throw new ArgumentException("--to \"New name\" is required.")
            );
            Console.WriteLine(
                $"Renamed '{oldName}' to '{renamed.DisplayName}'. Records, sign-in links and health connections follow the person."
            );
        }
        else if (Arg(args, "--link-account") is { } login)
        {
            var person = await people.LinkAccountAsync(
                login,
                Arg(args, "--person")
                    ?? throw new ArgumentException("--person \"Name\" is required.")
            );
            Console.WriteLine($"Linked a login to '{person.DisplayName}'.");
        }
        else if (Arg(args, "--add-guardian") is { } guardianName)
        {
            var (guardian, child) = await people.AddGuardianAsync(
                guardianName,
                Arg(args, "--child") ?? throw new ArgumentException("--child \"Name\" is required.")
            );
            Console.WriteLine(
                $"'{guardian.DisplayName}' is now guardian of '{child.DisplayName}'."
            );
        }
        return;
    }

    builder
        .Services.AddMcpServer(o => o.ServerInstructions = HealthInstructions.Text)
        .WithStdioServerTransport()
        .WithToolsFromAssembly();

    await builder.Build().RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Health Lens failed");
    if (checkHealth)
    {
        Console.Error.WriteLine(
            $"Lens readiness failed. See {LogPath} for the cause and next step."
        );
        Environment.ExitCode = 1;
        return;
    }
    if (admin)
        Console.Error.WriteLine(ex.Message);
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}
