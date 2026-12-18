using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace GuardianEye.Gateway;

/// <summary>A household member allowed through the gateway. The subject is issuer-qualified: "{iss}|{sub}".</summary>
public class GatewayUser
{
    public string Subject { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>"read" or "write".</summary>
    public string Access { get; set; } = "read";
}

/// <summary>Gateway settings, read from the "Gateway" configuration section (User Secrets in development).</summary>
public class GatewayOptions
{
    public string ListenUrl { get; set; } = "http://127.0.0.1:5180";

    /// <summary>The public HTTPS address clients will use (the Funnel URL), used in OAuth discovery metadata.</summary>
    public string PublicUrl { get; set; } = "http://127.0.0.1:5180";

    /// <summary>OIDC issuer (for example the Auth0 tenant URL).</summary>
    public string? Authority { get; set; }

    /// <summary>The API identifier tokens must be issued for.</summary>
    public string Audience { get; set; } = "guardianeye-mcp";

    /// <summary>Development only: signs locally minted test tokens. Never set outside Development.</summary>
    public string? DevSigningKey { get; set; }
    public List<GatewayUser> Users { get; set; } = [];

    /// <summary>Auth0 native client IDs whose access also requires explicit GuardianEye scopes.</summary>
    public string[] MobileClientIds { get; set; } = [];

    /// <summary>Signed session identifier stable over token renewals. Set only when issued for all native logins.</summary>
    public string? MobileSessionClaim { get; set; }

    /// <summary>The linked, issuer-qualified household owner allowed to manage pet care shares.</summary>
    public string? PetCareShareOwner { get; set; }

    internal bool IsMobile(ClaimsPrincipal principal) =>
        principal
            .FindAll("azp")
            .Concat(principal.FindAll("client_id"))
            .Any(c => MobileClientIds.Contains(c.Value, StringComparer.Ordinal));

    public static GatewayOptions From(IConfiguration config)
    {
        var o = new GatewayOptions();
        config.GetSection("Gateway").Bind(o);
        return o;
    }

    /// <summary>Fails closed: refuses to start without real token validation, or with the dev key outside Development.</summary>
    public void Validate(bool isDevelopment)
    {
        var configuredAddresses = ListenUrl.Split(
            ';',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        if (
            configuredAddresses.Length == 0
            || configuredAddresses.Any(address =>
                !Uri.TryCreate(address, UriKind.Absolute, out var uri)
                || !uri.IsLoopback
                || uri.Scheme != Uri.UriSchemeHttp
            )
        )
            throw new InvalidOperationException(
                "Every Gateway:ListenUrl address must be loopback; expose it with Tailscale Funnel instead of binding publicly."
            );
        if (
            !isDevelopment
            && (
                !Uri.TryCreate(PublicUrl, UriKind.Absolute, out var publicUri)
                || publicUri.Scheme != Uri.UriSchemeHttps
            )
        )
            throw new InvalidOperationException(
                "Gateway:PublicUrl must be an HTTPS URL outside Development."
            );
        if (!string.IsNullOrEmpty(DevSigningKey))
        {
            if (!isDevelopment)
                throw new InvalidOperationException(
                    "Gateway:DevSigningKey is only allowed when ASPNETCORE_ENVIRONMENT=Development."
                );
            if (DevSigningKey.Length < 32)
                throw new InvalidOperationException(
                    "Gateway:DevSigningKey must be at least 32 characters."
                );
        }
        else if (string.IsNullOrWhiteSpace(Authority))
        {
            throw new InvalidOperationException(
                "Set Gateway:Authority (OIDC issuer). The gateway does not run without token validation."
            );
        }
        if (Users.Count == 0)
            throw new InvalidOperationException(
                "Gateway:Users is empty; nobody could sign in. Add at least one user."
            );
        foreach (var user in Users)
            if (user.Access is not ("read" or "write"))
                throw new InvalidOperationException(
                    $"User '{user.Name}': Access must be 'read' or 'write'."
                );
    }

    /// <summary>Validates effective listener addresses after Kestrel has applied all configuration sources.</summary>
    public static void ValidateBoundAddresses(
        IEnumerable<string> addresses,
        string publicUrl,
        bool isDevelopment
    )
    {
        var bound = addresses.ToArray();
        if (
            bound.Length == 0
            || bound.Any(address =>
                !Uri.TryCreate(address, UriKind.Absolute, out var uri)
                || !uri.IsLoopback
                || uri.Scheme != Uri.UriSchemeHttp
            )
        )
            throw new InvalidOperationException(
                "The gateway bound a non-loopback or non-HTTP address. Only plain HTTP loopback listeners are allowed."
            );
        if (
            !isDevelopment
            && (
                !Uri.TryCreate(publicUrl, UriKind.Absolute, out var publicUri)
                || publicUri.Scheme != Uri.UriSchemeHttps
            )
        )
            throw new InvalidOperationException(
                "Gateway:PublicUrl must be an HTTPS URL outside Development."
            );
    }
}

/// <summary>Per-tool rules for the remote surface.</summary>
public static class GatewayPolicy
{
    public const string KnownUser = "known-user";
    public const string AccessClaim = "ge:access";
    public const string ReadScope = "guardianeye:read";
    public const string WriteScope = "guardianeye:write";

    // Anything not listed here is denied.
    private static readonly HashSet<string> ReadTools =
    [
        "list_pets",
        "get_pet_record",
        "export_pet_fhir",
        "get_measurement_history",
        "get_upcoming_due",
        "get_health_reminders",
        "list_documents",
        "list_health_people",
        "search_health_records",
        "get_health_record",
        "list_health_documents",
        "list_health_providers",
        "list_health_shares",
        "get_health_access_log",
        "get_current_health_list",
        "get_conflicts",
        "list_connectable_health_systems",
        "list_plaid_connections",
        "list_finance_accounts",
        "list_finance_shares",
        "get_account_balances",
        "get_transactions",
        "get_spending_summary",
        "list_credit_reports",
        "list_liabilities",
        "get_liability_history",
        "get_credit_report_data",
        "search_credit_report_data",
        "search_media",
        "get_media_link",
        "get_guardianeye_version",
        "list_mobile_devices",
        "get_mobile_authority",
        "list_call_recordings",
    ];
    private static readonly HashSet<string> WriteTools =
    [
        "revoke_mobile_device",
        "rename_mobile_device",
        "change_mobile_monitor",
        "run_mobile_monitor",
        "add_pet",
        "update_pet",
        "record_visit",
        "record_vaccination",
        "record_medication",
        "set_pet_care_reminder_opt_in",
        "complete_pet_care_reminder",
        "dismiss_pet_care_reminder",
        "set_health_reminder_due_date",
        "set_health_reminder_opt_in",
        "complete_health_reminder",
        "dismiss_health_reminder",
        "record_condition",
        "record_measurement",
        "revoke_health_share",
        "add_self_reported_health_fact",
        "correct_self_reported_health_fact",
        "stop_self_reported_health_fact",
        "resolve_conflict",
        "start_health_connection",
        "sync_finance_item",
        "start_plaid_link",
        "start_credit_report_import",
        "delete_credit_report",
        "resolve_liability_match",
        "delete_call_recording",
    ];

    // start_health_connection is remote by design (ADR-0019): it only hands back a sign-in link, for a person the caller may connect.
    // start_plaid_link is remote by the same reasoning: it only hands back a Plaid Link address for a person the caller may link, and sync_finance_item only refreshes data the caller may already read.
    // start_credit_report_import only returns a short-lived, single-use upload URL. Credit-report deletion is allowed only for the person or an active guardian.
    // list_call_recordings returns metadata only and delete_call_recording is limited to the person, their active guardians and the household for pets; neither returns or plays audio.
    // export_pet_fhir is remote by design: it is a read-only view of the same pet records that get_pet_record exposes.
    // Never remote: import_document, import_health_file and import_call_recording (they read files on the host PC), import_pet_portal_records (it writes a user-supplied portal snapshot locally), add_pet_clinic, update_pet_clinic and list_pet_clinics (a saved portal address is where the owner later types a password, so only someone at the host may change it), extract_pet_pdf_records, list_pet_extraction_candidates, approve_pet_extraction_candidate and reject_pet_extraction_candidate (extraction reads a file on the host PC and approval writes medical records, ADR-0026), share_health_data, add_health_provider, merge_health_providers and delete_health_provider (they widen access, add sources, or rewrite or remove household-wide provider records),
    // and every medical-record edit and delete tool. Reminder lifecycle tools only change the separate reminder state. Health tools only ever return what the caller's linked person may see (ADR-0017).

    public static string? AccessOf(ClaimsPrincipal? user) => user?.FindFirst(AccessClaim)?.Value;

    public static bool Allows(string? access, string tool) =>
        access switch
        {
            "write" => ReadTools.Contains(tool)
                || WriteTools.Contains(tool)
                || PetCareShareTools.IsManagementTool(tool)
                || tool == "verify_guardianeye_setup",
            "read" => ReadTools.Contains(tool),
            _ => false,
        };
}

/// <summary>Sets the proxy and network allow-list used for forwarded client addresses.</summary>
public static class GatewayForwardedHeaders
{
    /// <summary>Trusts forwarded addresses only when the direct peer is an IPv4 or IPv6 loopback proxy.</summary>
    /// <param name="options">The forwarded-header options to configure.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public static void Configure(ForwardedHeadersOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.ForwardedHeaders =
            ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.KnownProxies.Add(System.Net.IPAddress.Loopback);
        options.KnownProxies.Add(System.Net.IPAddress.IPv6Loopback);
    }
}

/// <summary>Adds the household access level to an authenticated caller if (and only if) they are on the allow-list.</summary>
public class HouseholdAccessClaims(GatewayOptions options) : IClaimsTransformation
{
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true)
            return Task.FromResult(principal);

        // Access is a local policy decision, never an identity-provider claim. Remove a claim
        // from every identity before consulting the allow-list, including on repeated transforms.
        var clone = principal.Clone();
        foreach (var identity in clone.Identities)
        {
            foreach (var claim in identity.FindAll(GatewayPolicy.AccessClaim).ToList())
                identity.RemoveClaim(claim);
        }

        var iss = clone.FindFirst("iss")?.Value ?? "";
        var sub = clone.FindFirst("sub")?.Value ?? "";
        var key = $"{iss}|{sub}";
        var user = options.Users.FirstOrDefault(u =>
            string.Equals(u.Subject, key, StringComparison.Ordinal)
        );
        if (user is null)
            return Task.FromResult(clone);

        var access = user.Access;
        if (options.IsMobile(clone))
        {
            var scopes = clone
                .FindAll("scope")
                .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .ToHashSet(StringComparer.Ordinal);
            if (!scopes.Contains(GatewayPolicy.ReadScope))
                return Task.FromResult(clone);
            if (!scopes.Contains(GatewayPolicy.WriteScope))
                access = "read";
        }
        ((ClaimsIdentity)clone.Identity!).AddClaim(new Claim(GatewayPolicy.AccessClaim, access));
        return Task.FromResult(clone);
    }
}

/// <summary>Locally minted tokens for testing the gateway without an identity provider.</summary>
public static class DevTokens
{
    public const string Issuer = "https://dev.guardianeye.local/";

    public static string Mint(GatewayOptions options, string subject)
    {
        if (string.IsNullOrEmpty(options.DevSigningKey) || options.DevSigningKey.Length < 32)
            throw new InvalidOperationException(
                "Set Gateway:DevSigningKey (32+ characters) in User Secrets first."
            );
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = options.Audience,
            Expires = DateTime.UtcNow.AddHours(1),
            Claims = new Dictionary<string, object> { ["sub"] = subject },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.DevSigningKey)),
                SecurityAlgorithms.HmacSha256
            ),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }
}
