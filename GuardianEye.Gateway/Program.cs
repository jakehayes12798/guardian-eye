using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using GuardianEye.Core;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Configuration;
using GuardianEye.Core.Import;
using GuardianEye.Core.Logging;
using GuardianEye.Data;
using GuardianEye.Gateway;
using GuardianEye.Lens.Finance;
using GuardianEye.Lens.Finance.Services;
using GuardianEye.Lens.Finance.Tools;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Health.Tools;
using GuardianEye.Lens.Media;
using GuardianEye.Lens.Media.Tools;
using GuardianEye.Lens.Pets;
using GuardianEye.Lens.Pets.Services;
using GuardianEye.Lens.Pets.Tools;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Serilog;
using Serilog.Events;

static void LoadServiceConfiguration(IConfigurationBuilder configuration)
{
    // The installer points the Gateway at its locked-down settings file.
    if (Environment.GetEnvironmentVariable("GUARDIANEYE_GATEWAY_CONFIG") is { Length: > 0 } path)
        configuration.AddJsonFile(path, optional: false, reloadOnChange: false);
}

// --== Dev helper: mint a local test token (Development only, loopback only) ==-- //
if (args.Contains("--mint-dev-token"))
{
    var cfg = new ConfigurationBuilder()
        .AddUserSecrets<GatewayOptions>()
        .AddEnvironmentVariables()
        .Build();
    var opts = GatewayOptions.From(cfg);
    var subject = args.SkipWhile(a => a != "--mint-dev-token").Skip(1).FirstOrDefault()
        ?? "dev-user";
    Console.WriteLine(DevTokens.Mint(opts, subject));
    return;
}

if (args.Contains("--encrypt-document-store") || args.Contains("--verify-document-store"))
{
    var documentBuilder = Host.CreateApplicationBuilder();
    documentBuilder.Configuration.AddUserSecrets<GatewayOptions>(optional: true);
    LoadServiceConfiguration(documentBuilder.Configuration);
    var root = documentBuilder.Configuration["GuardianEye:Documents:Root"]
        ?? "C:/Dev/guardianeye-documents";
    var files = DocumentFiles.FromConfiguration(documentBuilder.Configuration);
    var encrypt = args.Contains("--encrypt-document-store");
    if (encrypt && !files.EncryptionEnabled)
        throw new InvalidOperationException(
            "Set GuardianEye:Documents:EncryptionKeySecretId before running --encrypt-document-store."
        );
    var connection = DatabaseConnection.Resolve(
        documentBuilder.Configuration,
        "GuardianEye.Gateway"
    );
    documentBuilder.Services.AddPetsLens(connection, root, files);
    documentBuilder.Services.AddHealthLens(connection, root, files);
    using var documentHost = documentBuilder.Build();
    await using var pets = await documentHost
        .Services.GetRequiredService<IDbContextFactory<PetsDbContext>>()
        .CreateDbContextAsync();
    await using var health = await documentHost
        .Services.GetRequiredService<IDbContextFactory<HealthDbContext>>()
        .CreateDbContextAsync();
    await using var core = await documentHost
        .Services.GetRequiredService<IDbContextFactory<CoreDbContext>>()
        .CreateDbContextAsync();
    var completed = 0;
    var failed = 0;
    await ProcessDocumentsAsync(pets.SourceDocuments.AsNoTracking());
    await ProcessDocumentsAsync(health.SourceDocuments.AsNoTracking());
    // Call recordings are stored encrypted from their first import, so this reads them to confirm the key still opens each one.
    await ProcessDocumentsAsync(
        core.CallRecordings.AsNoTracking()
            .Select(r => new SourceDocument
            {
                Id = r.Id,
                StoragePath = r.StoragePath,
                Sha256 = r.Sha256,
            })
    );
    Console.WriteLine($"Document store: {completed} verified, {failed} failed.");
    Environment.ExitCode = failed == 0 ? 0 : 1;
    return;

    async Task ProcessDocumentsAsync(IQueryable<SourceDocument> documents)
    {
        await foreach (var doc in documents.AsAsyncEnumerable())
        {
            try
            {
                var path = DocumentFiles.ResolveStoredPath(root, doc.StoragePath);
                if (encrypt)
                    await files.UpgradeAsync(path, doc.Sha256);
                else
                    await files.ReadAsync(path, doc.Sha256);
                completed++;
            }
            catch (Exception ex)
                when (ex
                        is IOException
                            or InvalidOperationException
                            or UnauthorizedAccessException
                            or FormatException
                )
            {
                failed++;
                var remedy = ex switch
                {
                    DocumentFileException safe => safe.Message,
                    FileNotFoundException or DirectoryNotFoundException =>
                        "The referenced payload is missing. Restore it from backup or reimport the original file.",
                    UnauthorizedAccessException =>
                        "The document file is inaccessible. Check the document store folder permissions and run verification again.",
                    InvalidOperationException =>
                        "The document key is unavailable. Configure the original Bitwarden document key and retry.",
                    FormatException =>
                        "The document digest is malformed. Check the database reference against the source backup.",
                    _ =>
                        $"The file read or replacement failed (I/O error 0x{ex.HResult:X8}). Check the document volume and permissions, then retry.",
                };
                Console.Error.WriteLine(
                    $"Stored document {doc.Id} could not be verified. {remedy}"
                );
            }
        }
    }
}

// --== Administrative: bring every schema up to date (run on the PC, like the Lenses' own --migrate) ==-- //
// Needs no gateway sign-in settings. Connects the way a local run does (the Secrets Manager id in GuardianEye__Database__ConnectionStringSecretId, or an
// explicit GuardianEye__Database__ConnectionString) and applies the core, pets, health and finance migrations, which are safe to repeat.
if (args.Contains("--migrate"))
{
    var migrateBuilder = Host.CreateApplicationBuilder();
    migrateBuilder.Configuration.AddUserSecrets<GatewayOptions>(optional: true);
    SerilogSetup.Configure(
        includeConsoleSink: true,
        path: migrateBuilder.Configuration["GuardianEye:Logging:FilePath"]
            ?? "C:/Dev/logs/guardianeye-gateway.log"
    );
    // The progress lines below are the output; EF Core's per-statement logging would bury them.
    migrateBuilder.Logging.ClearProviders();
    var migrateConnection = DatabaseConnection.Resolve(
        migrateBuilder.Configuration,
        "GuardianEye.Gateway"
    );
    var migrateDocuments = migrateBuilder.Configuration["GuardianEye:Documents:Root"]
        ?? "C:/Dev/guardianeye-documents";
    migrateBuilder.Services.AddPetsLens(migrateConnection, migrateDocuments);
    migrateBuilder.Services.AddHealthLens(migrateConnection, migrateDocuments);
    migrateBuilder.Services.AddFinanceLens(migrateConnection, migrateBuilder.Configuration);
    using var migrateHost = migrateBuilder.Build();

    // Core first: the other schemas refer to people and households in it.
    await MigrateAsync<CoreDbContext>("core");
    await MigrateAsync<PetsDbContext>("pets");
    await MigrateAsync<HealthDbContext>("health");
    await MigrateAsync<FinanceDbContext>("finance");
    Console.WriteLine("Database is up to date.");
    await Log.CloseAndFlushAsync();
    return;

    async Task MigrateAsync<TContext>(string name)
        where TContext : DbContext
    {
        await using var db = await migrateHost
            .Services.GetRequiredService<IDbContextFactory<TContext>>()
            .CreateDbContextAsync();
        await db.Database.MigrateAsync();
        Console.WriteLine($"  {name}: migrated");
    }
}

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddUserSecrets<GatewayOptions>(optional: true);

// Run as a Windows service when installed as one (a no-op when run from a console).
builder.Host.UseWindowsService();

LoadServiceConfiguration(builder.Configuration);

// --== Administrative: prove the gateway's own Secrets Manager token reaches only the gateway project (Issue #146) ==-- //
// Run elevated with GUARDIANEYE_GATEWAY_CONFIG pointing at the installed settings file, so it checks the token and ids the service really uses.
// Prints pass or fail per check and never a secret's value.
if (args.Contains("--verify-secrets-access"))
{
    GatewaySecretsAccessOptions accessOptions;
    try
    {
        accessOptions = GatewaySecretsAccessOptions.Parse(args);
    }
    catch (ArgumentException ex)
    {
        Console.WriteLine(ex.Message);
        Environment.ExitCode = 2;
        return;
    }

    var hostToken = Environment.GetEnvironmentVariable(BwsAccessToken.EnvironmentVariable);
    var gatewayToken = BwsAccessToken.FromConfiguration(builder.Configuration);
    var accessChecks = await new GatewaySecretsAccessVerification(
        builder.Configuration,
        new BwsSecretsProbe(gatewayToken ?? ""),
        hostToken is { Length: > 0 } && hostToken != gatewayToken
            ? new BwsSecretsProbe(hostToken)
            : null,
        hostToken
    ).CheckAsync(accessOptions);
    Console.WriteLine(SetupVerification.FormatReport(accessChecks));
    Environment.ExitCode = accessChecks.All(result => result.Passed) ? 0 : 1;
    return;
}

var options = GatewayOptions.From(builder.Configuration);
if (args.Contains("--verify-setup"))
{
    var check = SetupVerification.CheckDatabaseSetting(builder.Configuration);
    if (!check.Passed)
    {
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(check));
        Environment.ExitCode = 1;
        return;
    }

    string verifyConnection;
    try
    {
        verifyConnection = DatabaseConnection.Resolve(builder.Configuration, "GuardianEye.Gateway");
    }
    catch (InvalidOperationException)
    {
        Console.WriteLine(
            "The configured database connection could not be resolved. Check the Bitwarden machine credential, bws CLI, and database secret reference, then try --verify-setup again."
        );
        Environment.ExitCode = 1;
        return;
    }

    var verifyRoot = builder.Configuration["GuardianEye:Documents:Root"]
        ?? "C:/Dev/guardianeye-documents";
    builder.Services.AddPetsLens(verifyConnection, verifyRoot);
    builder.Services.AddHealthLens(verifyConnection, verifyRoot);
    builder.Services.AddFinanceLens(verifyConnection, builder.Configuration);
    await using var verificationHost = builder.Build();
    var report = new SetupVerification(
        builder.Configuration,
        options,
        [
            new("gateway", BuildInfo.VersionOf<VersionTools>()),
            new("pets", BuildInfo.VersionOf<PetsTools>()),
            new("health", BuildInfo.VersionOf<HealthTools>()),
            new("finance", BuildInfo.VersionOf<FinanceTools>()),
        ],
        verificationHost.Services
    );
    var checks = await report.CheckAsync();
    Console.WriteLine(SetupVerification.FormatReport(checks));
    Environment.ExitCode = checks.All(result => result.Passed) ? 0 : 1;
    return;
}

var minimumLevel = builder.Environment.IsProduction()
    ? LogEventLevel.Information
    : LogEventLevel.Debug;
var configuredMinimumLevel = builder.Configuration["GuardianEye:Logging:MinimumLevel"];
if (
    !string.IsNullOrWhiteSpace(configuredMinimumLevel)
    && (
        !Enum.TryParse(configuredMinimumLevel, true, out minimumLevel)
        || !Enum.IsDefined(minimumLevel)
    )
)
    throw new InvalidOperationException(
        "GuardianEye:Logging:MinimumLevel must be a Serilog level such as Information or Debug."
    );

SerilogSetup.Configure(
    includeConsoleSink: true,
    path: builder.Configuration["GuardianEye:Logging:FilePath"]
        ?? "C:/Dev/logs/guardianeye-gateway.log",
    minimumLevel: minimumLevel,
    quietFrameworkCategories: builder.Environment.IsProduction()
        && minimumLevel == LogEventLevel.Information
);
builder.Host.UseSerilog();

options.Validate(builder.Environment.IsDevelopment());
builder.WebHost.UseUrls(options.ListenUrl);

// The installed service carries its own least-privilege role as an explicit connection string in its protected settings file; a local run
// reads the shared connection string from Secrets Manager using the id in the GuardianEye__Database__ConnectionStringSecretId environment variable (or the gateway's User Secrets).
var connectionString = DatabaseConnection.Resolve(builder.Configuration, "GuardianEye.Gateway");
var documentRoot = builder.Configuration["GuardianEye:Documents:Root"]
    ?? "C:/Dev/guardianeye-documents";
var documentFiles = DocumentFiles.FromConfiguration(builder.Configuration);
builder.Services.AddPetsLens(connectionString, documentRoot, documentFiles);
builder.Services.AddHealthLens(connectionString, documentRoot, documentFiles);
builder.Services.AddHealthSystemSignIn(builder.Configuration, documentRoot);
builder.Services.AddFinanceLens(connectionString, builder.Configuration);
var mediaEnabled = builder.Services.AddMediaLens(builder.Configuration);

// Which build each part is (git version stamped at build time), reported by the get_guardianeye_version tool and logged at startup.
var componentVersions = new List<ComponentVersion>
{
    new("gateway", BuildInfo.VersionOf<VersionTools>()),
    new("pets", BuildInfo.VersionOf<PetsTools>()),
    new("health", BuildInfo.VersionOf<HealthTools>()),
    new("finance", BuildInfo.VersionOf<FinanceTools>()),
};
if (mediaEnabled)
    componentVersions.Add(new("media", BuildInfo.VersionOf<MediaTools>()));
builder.Services.AddSingleton<IReadOnlyList<ComponentVersion>>(componentVersions);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTransient<HealthTools>();
builder.Services.AddSingleton<SetupVerification>();

// The Gateway binds only to loopback. Trust one forwarded client address only when the direct peer is local; remote callers
// cannot choose their rate-limit partition by supplying X-Forwarded-For.
builder.Services.Configure<ForwardedHeadersOptions>(o => GatewayForwardedHeaders.Configure(o));

string CallerPartition(HttpContext context)
{
    if (
        GatewayRateLimit.RouteName(context) is "mcp" or HealthConnectImporter.ImportName
        && context.User.Identity?.IsAuthenticated == true
    )
    {
        var issuer = context.User.FindFirstValue("iss");
        var subject = context.User.FindFirstValue("sub");
        if (!string.IsNullOrWhiteSpace(issuer) && !string.IsNullOrWhiteSpace(subject))
            return $"{issuer}|{subject}";
    }
    return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (context, cancellationToken) =>
    {
        if (GatewayRateLimit.RouteName(context.HttpContext) == HealthConnectImporter.ImportName)
            await context.HttpContext.Response.WriteAsJsonAsync(
                new
                {
                    error = "Health Connect uploads reached the per-minute rate limit. Wait one minute and retry the same batch ID.",
                },
                cancellationToken
            );
    };
    // Each endpoint has an independent global backstop; link traffic cannot consume webhook capacity.
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var route = GatewayRateLimit.RouteName(context);
        if (route is null)
            return RateLimitPartition.GetNoLimiter("unlimited");
        var permits = route switch
        {
            "health-systems-callback" => 300,
            "plaid-link" or "plaid-callback" => 120,
            "plaid-webhook" => 600,
            "mcp" => 600,
            _ => 120,
        };
        return RateLimitPartition.GetFixedWindowLimiter(
            route,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        );
    });
    o.AddPolicy("health-systems-callback", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            CallerPartition(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        )
    );
    o.AddPolicy("plaid-link", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            CallerPartition(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        )
    );
    o.AddPolicy("plaid-webhook", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            CallerPartition(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        )
    );
    o.AddPolicy("plaid-callback", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            CallerPartition(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        )
    );
    o.AddPolicy("credit-report-import", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            CallerPartition(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        )
    );
    o.AddPolicy(PetCareShareEndpoint.Limit, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            CallerPartition(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        )
    );
    o.AddPolicy("mcp", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            CallerPartition(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        )
    );
    o.AddPolicy(HealthConnectImporter.ImportName, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            CallerPartition(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        )
    );
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IClaimsTransformation, HouseholdAccessClaims>();

builder
    .Services.AddAuthentication(o =>
    {
        o.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        o.DefaultChallengeScheme = McpAuthenticationDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        if (options.DevSigningKey is { Length: > 0 } devKey)
        {
            // Development only (Validate() refuses this outside Development): locally minted tokens.
            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = DevTokens.Issuer,
                ValidAudience = options.Audience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(devKey)),
                ValidateIssuerSigningKey = true,
                ValidateLifetime = true,
                NameClaimType = "sub",
            };
        }
        else
        {
            o.Authority = options.Authority;
            o.Audience = options.Audience;
            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                NameClaimType = "sub",
            };
        }
    })
    .AddMcp(o =>
    {
        o.ResourceMetadata = new ProtectedResourceMetadata
        {
            Resource = options.PublicUrl.TrimEnd('/') + "/mcp",
            AuthorizationServers = { options.Authority ?? options.PublicUrl },
            ScopesSupported = [GatewayPolicy.ReadScope, GatewayPolicy.WriteScope],
        };
    });

builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy(GatewayPolicy.KnownUser, p =>
        p.RequireAuthenticatedUser().RequireClaim(GatewayPolicy.AccessClaim)
    );

var mcpServer = builder
    .Services.AddMcpServer(o =>
    {
        o.ServerInfo = BrandAssets.ServerInfo(options.PublicUrl);
        o.ServerInstructions =
            PetsInstructions.Text
            + " "
            + HealthInstructions.Text
            + " "
            + FinanceInstructions.Text
            + (mediaEnabled ? " " + MediaInstructions.Text : "");
    })
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<PetsTools>()
    .WithTools<PetCareShareTools>()
    .WithTools<HealthTools>()
    .WithTools<FinanceTools>()
    .WithTools<LiabilityTools>()
    .WithTools<VersionTools>()
    .WithTools<CallRecordingTools>()
    .WithTools<MobileDevices>()
    .WithTools<MonitorTools>()
    .WithTools<SetupVerification>()
    .WithRequestFilters(f =>
    {
        f.AddListToolsFilter(next =>
            async (ctx, ct) =>
            {
                var result = await next(ctx, ct);
                var http = ctx.Services!.GetRequiredService<IHttpContextAccessor>().HttpContext;
                var access = GatewayPolicy.AccessOf(http?.User);
                result.Tools = result
                    .Tools.Where(t =>
                        GatewayPolicy.Allows(access, t.Name)
                        && PetCareShareTools.Available(options, http?.User, t.Name)
                        && MobileDevices.Available(http, t.Name)
                    )
                    .ToList();
                return result;
            }
        );
        f.AddCallToolFilter(next =>
            async (ctx, ct) =>
            {
                var http = ctx.Services!.GetRequiredService<IHttpContextAccessor>().HttpContext;
                var access = GatewayPolicy.AccessOf(http?.User);
                var tool = ctx.Params?.Name ?? "";
                var issuer = http?.User.FindFirstValue("iss");
                var subject = http?.User.FindFirstValue("sub");
                var who =
                    !string.IsNullOrWhiteSpace(issuer) && !string.IsNullOrWhiteSpace(subject)
                        ? $"{issuer}|{subject}"
                        : "unknown";
                if (
                    !GatewayPolicy.Allows(access, tool)
                    || !PetCareShareTools.Available(options, http?.User, tool)
                    || !MobileDevices.Available(http, tool)
                )
                {
                    Log.Warning(
                        "DENIED tool {Tool} for {Subject} (access {Access})",
                        tool,
                        who,
                        access ?? "none"
                    );
                    return new CallToolResult
                    {
                        IsError = true,
                        Content =
                        [
                            new TextContentBlock
                            {
                                Text =
                                    $"Not permitted: '{tool}' is not available to this account over the remote connection.",
                            },
                        ],
                    };
                }
                using var auditScope = AuditContext.Begin(
                    who,
                    "remote",
                    http?.TraceIdentifier ?? Guid.NewGuid().ToString("N")
                );
                var outcome = await next(ctx, ct);
                // Audit: who called what and whether it worked. Arguments and results are deliberately not logged.
                Log.Information(
                    "AUDIT tool {Tool} by {Subject} error={IsError}",
                    tool,
                    who,
                    outcome.IsError == true
                );
                if (outcome.IsError == true && http is not null && options.IsMobile(http.User))
                {
                    var diagnostic = MobileToolError.Redact(
                        outcome.Content.OfType<TextContentBlock>().Select(block => block.Text)
                    );
                    Log.Warning(
                        "Mobile tool {Tool} rejected request {Reference} with category {Category}. Inspect the gateway audit request {RequestId}.",
                        tool,
                        diagnostic.Reference,
                        diagnostic.Category,
                        http.TraceIdentifier
                    );
                    return new CallToolResult
                    {
                        IsError = true,
                        Content =
                        [
                            new TextContentBlock { Text = diagnostic.Category },
                            new TextContentBlock
                            {
                                Text = "GuardianEye reference " + diagnostic.Reference,
                            },
                        ],
                    };
                }
                return outcome;
            }
        );
    });

if (mediaEnabled)
    mcpServer.WithTools<MediaTools>();

var app = builder.Build();
Log.Information(
    "GuardianEye starting: {Components} on {Runtime}",
    string.Join(", ", componentVersions.Select(c => $"{c.Component} {c.Version}")),
    System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
);
var boundAddressesValidated = false;
app.Use(
    async (context, next) =>
    {
        if (!Volatile.Read(ref boundAddressesValidated))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        await next();
    }
);
app.UseForwardedHeaders();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.Use(
    async (http, next) =>
    {
        if (
            GatewayRateLimit.RouteName(http) is "mcp" or HealthConnectImporter.ImportName
            && options.IsMobile(http.User)
            && options.MobileSessionClaim is { Length: > 0 } claim
        )
        {
            var factory = http.RequestServices.GetRequiredService<
                IDbContextFactory<CoreDbContext>
            >();
            await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
            var reason = "unavailable-session";
            var session = await MobileSession.CheckAsync(
                db,
                http.User,
                claim,
                http.Request.Headers["GuardianEye-Platform"].FirstOrDefault(),
                http.RequestAborted,
                category => reason = category
            );
            if (session is null)
            {
                var reference = Guid.NewGuid().ToString("N");
                Log.Warning(
                    "Native session rejected {Reference} for {Category}. Check Gateway:MobileSessionClaim, issuer mapping and the login link. Revoked or relinked sessions require a fresh login.",
                    reference,
                    reason
                );
                http.Response.Headers["GuardianEye-Session-Reference"] = reference;
                if (GatewayRateLimit.RouteName(http) == HealthConnectImporter.ImportName)
                    await HealthConnectEndpoint
                        .Error(
                            401,
                            "Health Connect upload was refused because the native session is missing, revoked or unlinked. Sign in again on the phone and retry."
                        )
                        .ExecuteAsync(http);
                else
                    http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            http.Features.Set(session);
        }
        await next();
    }
);

const string cspNonceKey = "GuardianEye.CspNonce";
app.Use(
    async (context, next) =>
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        context.Items[cspNonceKey] = nonce;
        context.Response.OnStarting(() =>
        {
            if (
                context.Response.ContentType?.StartsWith(
                    "text/html",
                    StringComparison.OrdinalIgnoreCase
                ) == true
            )
            {
                context.Response.Headers["Content-Security-Policy"] =
                    "default-src 'none'; base-uri 'none'; object-src 'none'; form-action 'self'; frame-ancestors 'none'; "
                    + $"script-src 'self' https://cdn.plaid.com 'nonce-{nonce}'; "
                    + "style-src 'self' 'unsafe-inline'; img-src 'self' data:; "
                    + "connect-src 'self' https://production.plaid.com https://sandbox.plaid.com; "
                    + "frame-src https://cdn.plaid.com";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["X-Frame-Options"] = "DENY";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
            }
            return Task.CompletedTask;
        });
        await next();
    }
);

// Brand assets: public and static, so browsers and connector lists can show the mark.
var brandCache = "public, max-age=86400";
IResult Asset(string file, string mime) =>
    Results.Bytes(BrandAssets.Bytes(file), mime, null, false, null, null);
app.MapGet("/", () => Results.Content(BrandAssets.LandingPage, "text/html; charset=utf-8"))
    .AllowAnonymous();
foreach (
    var (route, file, mime) in new[]
    {
        ("/favicon.svg", "icon.svg", "image/svg+xml"),
        ("/favicon.ico", "favicon.ico", "image/x-icon"),
        ("/apple-touch-icon.png", "apple-touch-icon.png", "image/png"),
        ("/icon-512.png", "icon-512.png", "image/png"),
    }
)
    app.MapGet(route, (HttpContext c) =>
        {
            c.Response.Headers.CacheControl = brandCache;
            return Asset(file, mime);
        })
        .AllowAnonymous();

// The health system app registers an HTTPS redirect. A sign-in started from chat (start_health_connection) is finished here, and only when the
// state is one the server issued, once, before it expires. Anything else is the local --health-connect sign-in: the browser (on the same PC) is
// handed on to its listener. The target is fixed, so it cannot be used to redirect anywhere else; the code in the query is useless without the
// sign-in's PKCE verifier. Pages carry no token, code or secret, and an unknown state gets the same answer as before.
app.MapGet("/health-systems/callback", async (HttpContext c, HealthSystemSignIn healthSignIn) =>
    {
        var result = await healthSignIn.CompleteAsync(
            c.Request.Query["state"],
            c.Request.Query["code"],
            c.Request.Query["error"].FirstOrDefault()
        );
        if (result.Kind == HealthCallbackKind.NotOurs)
            return Results.Redirect("http://localhost:8765/callback" + c.Request.QueryString.Value);
        c.Response.Headers.CacheControl = "no-store";
        c.Response.Headers["Referrer-Policy"] = "no-referrer";
        return Results.Content(
            $"<!doctype html><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>GuardianEye</title><p style=\"font-family:sans-serif;font-size:1.1rem;margin:2rem\">{System.Net.WebUtility.HtmlEncode(result.Message)}</p>",
            "text/html; charset=utf-8",
            statusCode: result.Kind == HealthCallbackKind.Connected ? 200 : 400
        );
    })
    .AllowAnonymous()
    .RequireRateLimiting("health-systems-callback");

// Plaid Link: a link started from chat (start_plaid_link) is opened on this hosted page by a one-use state, and the page posts Plaid's
// one-time public token back to /plaid/callback. /plaid/webhook is Plaid's own call, accepted only with a valid signed Plaid-Verification
// header. All three are anonymous (the browser and Plaid carry no login) and rate limited; pages and replies carry no token, code or secret.
app.MapGet("/plaid/link", (HttpContext c, PlaidWebLink plaid) =>
    {
        c.Response.Headers.CacheControl = "no-store";
        c.Response.Headers["Referrer-Policy"] = "no-referrer";
        var state = c.Request.Query["state"].FirstOrDefault();
        return plaid.LinkTokenFor(state) is { } token
            ? Results.Content(
                PlaidLinkPage.Render(state!, token, (string)c.Items[cspNonceKey]!),
                "text/html; charset=utf-8"
            )
            : Results.Content(
                "<!doctype html><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>GuardianEye</title><p style=\"font-family:sans-serif;font-size:1.1rem;margin:2rem\">This link has expired or was already used. Ask your assistant for a new one.</p>",
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status400BadRequest
            );
    })
    .AllowAnonymous()
    .RequireRateLimiting("plaid-link");
app.MapPost("/plaid/callback", async (HttpContext c, PlaidWebLink plaid) =>
    {
        c.Response.Headers.CacheControl = "no-store";
        PlaidCallbackBody? body;
        try
        {
            body = await c.Request.ReadFromJsonAsync<PlaidCallbackBody>();
        }
        catch (System.Text.Json.JsonException)
        {
            body = null;
        }
        var result = await plaid.CompleteAsync(
            body?.State,
            body?.PublicToken,
            body?.InstitutionName
        );
        return Results.Json(
            new { message = result.Message },
            statusCode: result.Kind == PlaidCallbackKind.Connected ? 200 : 400
        );
    })
    .AllowAnonymous()
    .RequireRateLimiting("plaid-callback");
app.MapPost("/plaid/webhook", async (HttpContext c, PlaidWebLink plaid) =>
    {
        using var reader = new StreamReader(c.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        return await plaid.HandleWebhookAsync(
            body,
            c.Request.Headers["Plaid-Verification"].FirstOrDefault()
        )
            ? Results.Ok()
            : Results.Unauthorized();
    })
    .AllowAnonymous()
    .RequireRateLimiting("plaid-webhook");

app.MapGet("/finance/credit-report/import", (HttpContext c) =>
    {
        c.Response.Headers.CacheControl = "no-store";
        c.Response.Headers["Referrer-Policy"] = "no-referrer";
        return Results.Content(
            CreditReportImportPage.Upload((string)c.Items[cspNonceKey]!),
            "text/html; charset=utf-8"
        );
    })
    .AllowAnonymous()
    .RequireRateLimiting("credit-report-import");
app.MapPost("/finance/credit-report/preview", async (HttpContext c, CreditReportImportFlow flow) =>
    {
        c.Response.Headers.CacheControl = "no-store";
        c.Response.Headers["Referrer-Policy"] = "no-referrer";
        try
        {
            var (state, pdf) = await CreditReportUploadReader.ReadAsync(
                c.Request,
                c.RequestAborted
            );
            var preview = await flow.PreviewAsync(state, pdf);
            return Results.Content(
                CreditReportImportPage.Preview(preview),
                "text/html; charset=utf-8"
            );
        }
        catch (CreditReportImportException exception)
        {
            return Results.Content(
                CreditReportImportPage.Message("Report not imported", exception.Message),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status400BadRequest
            );
        }
    })
    .AllowAnonymous()
    .WithMetadata(
        new RequestSizeLimitAttribute(CreditReportImportFlow.MaximumPdfBytes + 256 * 1024)
    )
    .RequireRateLimiting("credit-report-import");
app.MapPost("/finance/credit-report/confirm", async (HttpContext c, CreditReportImportFlow flow) =>
    {
        c.Response.Headers.CacheControl = "no-store";
        c.Response.Headers["Referrer-Policy"] = "no-referrer";
        try
        {
            var form = await CreditReportConfirmationForm.ReadAsync(c.Request, c.RequestAborted);
            if (!string.Equals(form["reviewed"].FirstOrDefault(), "true", StringComparison.Ordinal))
                return Results.Content(
                    CreditReportImportPage.Message(
                        "Report not saved",
                        "Confirm that you reviewed the extracted text before saving."
                    ),
                    "text/html; charset=utf-8",
                    statusCode: StatusCodes.Status400BadRequest
                );
            if (
                !DateOnly.TryParseExact(
                    form["reportDate"].FirstOrDefault(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var reportDate
                )
            )
                return Results.Content(
                    CreditReportImportPage.Message(
                        "Report not saved",
                        "Enter the report's as-of date in the date field, then try again."
                    ),
                    "text/html; charset=utf-8",
                    statusCode: StatusCodes.Status400BadRequest
                );

            if (
                !int.TryParse(
                    form["pageCount"].FirstOrDefault(),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var pageCount
                ) || pageCount is < 1 or > CreditReportPdfParser.MaximumPages
            )
                throw new CreditReportImportException(
                    $"The review form must include between 1 and {CreditReportPdfParser.MaximumPages} report pages."
                );
            var pages = Enumerable
                .Range(0, pageCount)
                .Select(index => form[$"page_{index}"].FirstOrDefault() ?? "")
                .ToArray();
            var result = await flow.ConfirmAsync(
                form["draftToken"].FirstOrDefault(),
                form["bureau"].FirstOrDefault(),
                reportDate,
                pages
            );
            var message = result.WasDuplicate
                ? $"This report was already saved. No duplicate was created (report id: {result.ReportId})."
                : $"The reviewed report was saved (report id: {result.ReportId}). The source PDF was not retained.";
            return Results.Content(
                CreditReportImportPage.Message("Report saved", message),
                "text/html; charset=utf-8"
            );
        }
        catch (CreditReportImportException exception)
        {
            return Results.Content(
                CreditReportImportPage.Message("Report not saved", exception.Message),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status400BadRequest
            );
        }
    })
    .AllowAnonymous()
    .WithMetadata(
        new RequestSizeLimitAttribute(16 * 1024 * 1024),
        new RequestFormLimitsAttribute
        {
            ValueLengthLimit = CreditReportPdfParser.MaximumTextCharacters,
            ValueCountLimit = CreditReportPdfParser.MaximumPages + 8,
        }
    )
    .RequireRateLimiting("credit-report-import");

app.MapGet("/pet-care", (HttpContext http) =>
        PetCareShareEndpoint.Landing(http, (string)http.Items[cspNonceKey]!)
    )
    .AllowAnonymous()
    .RequireRateLimiting(PetCareShareEndpoint.Limit);
app.MapPost("/pet-care/read", PetCareShareEndpoint.ReadAsync)
    .AllowAnonymous()
    .WithMetadata(new RequestSizeLimitAttribute(PetCareShareEndpoint.MaxRequestBytes))
    .RequireRateLimiting(PetCareShareEndpoint.Limit);
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapPost("/health/connect/import", HealthConnectEndpoint.ImportAsync)
    .RequireAuthorization(GatewayPolicy.KnownUser)
    .WithMetadata(new RequestSizeLimitAttribute(HealthConnectImporter.MaximumBytes))
    .RequireRateLimiting(HealthConnectImporter.ImportName);
app.MapMcp("/mcp").RequireAuthorization(GatewayPolicy.KnownUser).RequireRateLimiting("mcp");

try
{
    await app.StartAsync();
    var addresses = app.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()
        ?.Addresses
        ?? throw new InvalidOperationException(
            "Kestrel did not expose its effective bound addresses."
        );
    GatewayOptions.ValidateBoundAddresses(
        addresses,
        options.PublicUrl,
        app.Environment.IsDevelopment()
    );
    Volatile.Write(ref boundAddressesValidated, true);
    await app.WaitForShutdownAsync();
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>The JSON the hosted Plaid Link page posts to /plaid/callback.</summary>
public sealed record PlaidCallbackBody(string? State, string? PublicToken, string? InstitutionName);

public partial class Program;
