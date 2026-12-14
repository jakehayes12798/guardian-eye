using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GuardianEye.Lens.Health.Services;

/// <summary>PKCE (RFC 7636) helpers for the SMART standalone launch.</summary>
public static class Pkce
{
    public static string NewVerifier() => Base64Url(RandomNumberGenerator.GetBytes(48));

    public static string Challenge(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>A clinical document (C-CDA XML) downloaded from a DocumentReference's Binary link.</summary>
public sealed record SmartFhirDocument(string Id, byte[] Bytes);

/// <param name="SearchesRun">How many record searches were made (document downloads are not counted).</param>
/// <param name="SearchesFailed">How many of those searches failed. A search that succeeded with nothing in it is not a failure.</param>
public sealed record SmartFhirFetch(
    IReadOnlyList<JsonElement> Resources,
    IReadOnlyList<string> Notes,
    IReadOnlyList<SmartFhirDocument>? Documents = null,
    int SearchesRun = 0,
    int SearchesFailed = 0
)
{
    /// <summary>True when every search failed, so nothing is known about the record (an empty record that was read fine is not this).</summary>
    public bool WhollyFailed => SearchesRun > 0 && SearchesFailed == SearchesRun;
}

/// <summary>
/// Reads a patient's own record from a health system�s FHIR R4 endpoint using the SMART standalone launch with PKCE (a public
/// client: no secret). The person signs in on the health system's own page; this code never sees their password. The
/// access token lives in memory for this one run and is never logged or written. Everything fetched is read-only.
/// </summary>
public static class SmartFhirSync
{
    /// <summary>SMART authorization metadata discovered for a FHIR system.</summary>
    /// <param name="AuthorizationEndpoint">The validated OAuth authorization endpoint.</param>
    /// <param name="TokenEndpoint">The validated OAuth token endpoint.</param>
    /// <param name="ScopesSupported">Advertised scopes when the server describes patient resource scopes; otherwise <see langword="null"/> to preserve legacy Epic behavior.</param>
    public sealed record SmartConfiguration(
        string AuthorizationEndpoint,
        string TokenEndpoint,
        IReadOnlySet<string>? ScopesSupported
    );

    public static readonly string[] Scopes =
    [
        "openid",
        "fhirUser",
        "patient/Patient.read",
        "patient/Condition.read",
        "patient/MedicationRequest.read",
        "patient/AllergyIntolerance.read",
        "patient/Observation.read",
        "patient/Immunization.read",
        "patient/Coverage.read",
        "patient/ExplanationOfBenefit.read",
        "patient/Appointment.read",
        "patient/DiagnosticReport.read",
        "patient/Encounter.read",
        "patient/Procedure.read",
        "patient/DocumentReference.read",
        "patient/List.read",
    ];

    // Epic requires a category on Condition and Observation searches.
    private static readonly string[] Searches =
    [
        "Condition?patient={p}&category=problem-list-item",
        "Condition?patient={p}&category=encounter-diagnosis",
        "AllergyIntolerance?patient={p}",
        "MedicationRequest?patient={p}",
        "Observation?patient={p}&category=laboratory",
        "Observation?patient={p}&category=vital-signs",
        "Observation?patient={p}&category=social-history",
        "Immunization?patient={p}",
        "Coverage?patient={p}",
        "ExplanationOfBenefit?patient={p}",
        "Appointment?patient={p}",
        "Encounter?patient={p}",
        "Procedure?patient={p}",
        "DiagnosticReport?patient={p}&category=LAB",
        "DocumentReference?patient={p}&category=clinical-note",
        "DocumentReference?patient={p}&type=http://loinc.org|34133-9",
        "List?patient={p}&code=medications",
        "List?patient={p}&code=allergies",
        "List?patient={p}&code=problems",
    ];

    /// <summary>One sign-in or refresh result. The refresh token is null when the server issued none.</summary>
    public sealed record SmartTokens(
        string Access,
        string? Refresh,
        string? Patient,
        JsonElement Raw
    );

    /// <summary>The server rejected a refresh token (revoked, expired or already used): the person has to sign in again.</summary>
    public sealed class HealthReconnectRequiredException(string message) : Exception(message);

    public static async Task<SmartFhirFetch> RunAsync(
        HttpClient http,
        string fhirBase,
        string clientId,
        int port,
        Action<string> say,
        CancellationToken ct,
        bool probeRefresh = false,
        string? clientSecret = null
    )
    {
        fhirBase = fhirBase.TrimEnd('/');
        var (_, tokenUrl) = await DiscoverAsync(http, fhirBase, ct);
        var tokens = await SignInAsync(
            http,
            fhirBase,
            clientId,
            port,
            say,
            ct,
            probeRefresh,
            clientSecret
        );
        if (probeRefresh)
            await ProbeRefreshAsync(http, tokenUrl, clientId, clientSecret, tokens.Raw, say, ct);
        return await FetchAsync(
            http,
            fhirBase,
            tokens.Access,
            tokens.Patient ?? throw new InvalidOperationException("The response had no 'patient'."),
            ct
        );
    }

    /// <summary>Reads SMART endpoints. Cross-host endpoints require an explicitly trusted host configured for that system.</summary>
    public static async Task<(string Authorize, string Token)> DiscoverAsync(
        HttpClient http,
        string fhirBase,
        CancellationToken ct,
        string? trustedAuthorizationHost = null
    )
    {
        var config = await DiscoverDetailsAsync(http, fhirBase, ct, trustedAuthorizationHost);
        return (config.AuthorizationEndpoint, config.TokenEndpoint);
    }

    /// <summary>Discovers and validates SMART endpoints and usable scope metadata for a FHIR system.</summary>
    /// <param name="http">HTTP client used to retrieve SMART discovery metadata.</param>
    /// <param name="fhirBase">The system's HTTPS FHIR base address.</param>
    /// <param name="ct">Cancellation token for the discovery request.</param>
    /// <param name="trustedAuthorizationHost">Optional additional hostname explicitly trusted for this system's authorization and token endpoints.</param>
    /// <returns>The validated SMART endpoints and supported patient scopes, or <see langword="null"/> scopes when the server does not advertise patient resource scopes.</returns>
    /// <exception cref="ArgumentException">The FHIR base is not HTTPS or the trusted host is malformed.</exception>
    /// <exception cref="InvalidOperationException">A discovered OAuth endpoint is not on the FHIR or explicitly trusted host.</exception>
    public static async Task<SmartConfiguration> DiscoverDetailsAsync(
        HttpClient http,
        string fhirBase,
        CancellationToken ct,
        string? trustedAuthorizationHost = null
    )
    {
        fhirBase = fhirBase.TrimEnd('/');
        var origin = new Uri(fhirBase);
        if (origin.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("The FHIR endpoint must be https.");
        using var cfg = JsonDocument.Parse(
            await GetStringAsync(http, fhirBase + "/.well-known/smart-configuration", null, ct)
        );
        var authorize = Required(cfg, "authorization_endpoint");
        var tokenUrl = Required(cfg, "token_endpoint");
        var trustedHost = NormalizeTrustedHost(trustedAuthorizationHost);
        var authorizeUri = ValidateSmartEndpoint(authorize, origin.Host, trustedHost);
        var tokenUri = ValidateSmartEndpoint(tokenUrl, origin.Host, trustedHost);
        if (
            (
                !string.Equals(authorizeUri.Host, origin.Host, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(tokenUri.Host, origin.Host, StringComparison.OrdinalIgnoreCase)
            )
            && (
                trustedHost is null
                || !string.Equals(
                    authorizeUri.Host,
                    trustedHost,
                    StringComparison.OrdinalIgnoreCase
                )
                || !string.Equals(tokenUri.Host, trustedHost, StringComparison.OrdinalIgnoreCase)
            )
        )
            throw new InvalidOperationException(
                "The authorization and token endpoints must use the FHIR host or the same explicitly trusted authorization host."
            );
        IReadOnlySet<string>? scopes = null;
        if (
            cfg.RootElement.TryGetProperty("scopes_supported", out var scopeArray)
            && scopeArray.ValueKind == JsonValueKind.Array
        )
            scopes = scopeArray
                .EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!)
                .ToHashSet(StringComparer.Ordinal);
        if (
            scopes is not null
            && !scopes.Any(scope => scope.StartsWith("patient/", StringComparison.Ordinal))
        )
            scopes = null;
        return new SmartConfiguration(authorize, tokenUrl, scopes);
    }

    private static string? NormalizeTrustedHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return null;
        if (
            host.Contains('/')
            || host.Contains(':')
            || host.Contains('@')
            || host.Contains('*')
            || Uri.CheckHostName(host.Trim()) == UriHostNameType.Unknown
        )
            throw new ArgumentException(
                "TrustedAuthorizationHost must be a hostname only (without a scheme, port, path, or wildcard)."
            );
        return host.Trim().TrimEnd('.').ToLowerInvariant();
    }

    private static Uri ValidateSmartEndpoint(string endpoint, string fhirHost, string? trustedHost)
    {
        if (
            !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || (
                !string.Equals(uri.Host, fhirHost, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Host, trustedHost, StringComparison.OrdinalIgnoreCase)
            )
        )
            throw new InvalidOperationException(
                "The discovered SMART endpoint is not an HTTPS URL on the FHIR host or its explicitly trusted authorization host."
            );
        return uri;
    }

    /// <summary>Signs in on the health system's own page and exchanges the code for tokens. <paramref name="offlineAccess"/> asks for a refresh token.</summary>
    public static async Task<SmartTokens> SignInAsync(
        HttpClient http,
        string fhirBase,
        string clientId,
        int port,
        Action<string> say,
        CancellationToken ct,
        bool offlineAccess = false,
        string? clientSecret = null,
        string? redirectUri = null
    )
    {
        fhirBase = fhirBase.TrimEnd('/');
        var (authorize, tokenUrl) = await DiscoverAsync(http, fhirBase, ct);

        // --== Sign in on the health system's own page ==-- //
        // A registered https address (the gateway's /health-systems/callback) can stand in for the local one: it forwards the browser to localhost.
        var redirect = redirectUri ?? $"http://localhost:{port}/callback";
        var verifier = Pkce.NewVerifier();
        var state = NewState();
        var url = BuildAuthorizeUrl(
            authorize,
            fhirBase,
            clientId,
            redirect,
            state,
            verifier,
            offlineAccess
        );

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        say("Opening the sign-in page. If it does not open, paste this address into your browser:");
        say(url);
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }
            );
        }
        catch
        { /* the address was printed */
        }

        var contextTask = listener.GetContextAsync();
        if (await Task.WhenAny(contextTask, Task.Delay(TimeSpan.FromMinutes(5), ct)) != contextTask)
            throw new TimeoutException("No sign-in within 5 minutes.");
        var context = await contextTask;
        var query = context.Request.QueryString;
        var ok =
            query["state"] == state && query["code"] is { Length: > 0 } && query["error"] is null;
        var page = Encoding.UTF8.GetBytes(
            ok
                ? "<p>Signed in. You can close this tab and return to the terminal.</p>"
                : "<p>Sign-in did not complete. You can close this tab.</p>"
        );
        context.Response.ContentType = "text/html";
        await context.Response.OutputStream.WriteAsync(page, ct);
        context.Response.Close();
        if (!ok)
            throw new InvalidOperationException(
                "Sign-in failed or the state did not match"
                    + (query["error"] is { } e ? $" ({e})." : ".")
            );

        return await ExchangeCodeAsync(
            http,
            tokenUrl,
            clientId,
            clientSecret,
            query["code"]!,
            redirect,
            verifier,
            ct
        );
    }

    /// <summary>A fresh unguessable one-time value that ties a sign-in's return to the request that started it.</summary>
    public static string NewState() => Pkce.Base64Url(RandomNumberGenerator.GetBytes(24));

    /// <summary>The address the person opens to sign in on the health system's own page. It carries no secret: the PKCE verifier stays with the caller.</summary>
    public static string BuildAuthorizeUrl(
        string authorizeEndpoint,
        string fhirBase,
        string clientId,
        string redirectUri,
        string state,
        string verifier,
        bool offlineAccess,
        IReadOnlySet<string>? supportedScopes = null
    ) =>
        authorizeEndpoint
        + "?"
        + string.Join(
            "&",
            new Dictionary<string, string>
            {
                ["response_type"] = "code",
                ["client_id"] = clientId,
                ["redirect_uri"] = redirectUri,
                ["scope"] = string.Join(' ', RequestedScopes(supportedScopes, offlineAccess)),
                ["state"] = state,
                ["aud"] = fhirBase.TrimEnd('/'),
                ["code_challenge"] = Pkce.Challenge(verifier),
                ["code_challenge_method"] = "S256",
            }.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value))
        );

    /// <summary>Returns scopes to request, honoring patient-scope metadata when the server advertises it.</summary>
    /// <param name="supportedScopes">The discovery scopes, or <see langword="null"/> when metadata is unavailable or omits patient resource scopes.</param>
    /// <param name="offlineAccess">Whether the connection needs a refresh token for scheduled sync.</param>
    /// <returns>The SMART scopes requested during authorization.</returns>
    /// <exception cref="InvalidOperationException">The server advertises patient scopes but omits required <c>offline_access</c>.</exception>
    public static IReadOnlyList<string> RequestedScopes(
        IReadOnlySet<string>? supportedScopes,
        bool offlineAccess
    )
    {
        var requested = supportedScopes is null
            ? Scopes.ToList()
            : Scopes.Where(supportedScopes.Contains).ToList();
        if (supportedScopes is null || supportedScopes.Contains("offline_access"))
        {
            if (offlineAccess)
                requested.Add("offline_access");
        }
        else if (offlineAccess)
            throw new InvalidOperationException(
                "The SMART server does not advertise offline_access, which is required for scheduled refresh."
            );
        if (requested.Count == 0)
            throw new InvalidOperationException(
                "The SMART server advertises none of the record scopes this app can use."
            );
        return requested;
    }

    /// <summary>Exchanges the authorization code from a sign-in for tokens, proving it with the PKCE verifier (and the client secret, for a confidential client).</summary>
    public static async Task<SmartTokens> ExchangeCodeAsync(
        HttpClient http,
        string tokenUrl,
        string clientId,
        string? clientSecret,
        string code,
        string redirectUri,
        string verifier,
        CancellationToken ct
    )
    {
        using var tokenResponse = await http.PostAsync(
            tokenUrl,
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["redirect_uri"] = redirectUri,
                    ["client_id"] = clientId,
                    ["code_verifier"] = verifier,
                }.WithSecret(clientSecret)
            ),
            ct
        );
        var tokenBody = await tokenResponse.Content.ReadAsStringAsync(ct);
        if (!tokenResponse.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Token request failed: HTTP {(int)tokenResponse.StatusCode}{OAuthError(tokenBody)}."
            );
        return ReadTokens(tokenBody);
    }

    /// <summary>
    /// Trades a refresh token for a new access token with no sign-in. A portal can rotate refresh tokens, so the caller must keep
    /// <see cref="SmartTokens.Refresh"/> from the result and discard the one it sent. An invalid_grant answer means the token
    /// is no longer good and raises <see cref="HealthReconnectRequiredException"/>; any other failure is transient.
    /// </summary>
    public static async Task<SmartTokens> RefreshAsync(
        HttpClient http,
        string tokenUrl,
        string clientId,
        string? clientSecret,
        string refreshToken,
        CancellationToken ct
    )
    {
        using var res = await http.PostAsync(
            tokenUrl,
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refreshToken,
                    ["client_id"] = clientId,
                }.WithSecret(clientSecret)
            ),
            ct
        );
        var body = await res.Content.ReadAsStringAsync(ct);
        if (res.IsSuccessStatusCode)
            return ReadTokens(body);
        var detail = OAuthError(body);
        if (detail.Contains("invalid_grant", StringComparison.Ordinal))
            throw new HealthReconnectRequiredException(
                $"The health system no longer accepts the saved sign-in{detail}."
            );
        throw new InvalidOperationException(
            $"Token refresh failed: HTTP {(int)res.StatusCode}{detail}."
        );
    }

    private static SmartTokens ReadTokens(string body)
    {
        using var token = JsonDocument.Parse(body);
        var raw = token.RootElement.Clone();
        string? Opt(string n) =>
            raw.TryGetProperty(n, out var v)
            && v.ValueKind == JsonValueKind.String
            && v.GetString() is { Length: > 0 } s
                ? s
                : null;
        return new SmartTokens(
            Opt("access_token")
                ?? throw new InvalidOperationException("The response had no 'access_token'."),
            Opt("refresh_token"),
            Opt("patient"),
            raw
        );
    }

    /// <summary>Reads the patient's record with an access token, read-only, including downloadable C-CDA documents.</summary>
    /// <param name="supportedScopes">Authoritative SMART patient scopes, or <see langword="null"/> to run the legacy full search set.</param>
    public static async Task<SmartFhirFetch> FetchAsync(
        HttpClient http,
        string fhirBase,
        string access,
        string patient,
        CancellationToken ct,
        IReadOnlySet<string>? supportedScopes = null
    )
    {
        fhirBase = fhirBase.TrimEnd('/');
        var origin = new Uri(fhirBase);
        if (origin.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("The FHIR endpoint must be https.");

        // --== Fetch, read-only ==-- //
        var resources = new List<JsonElement>();
        var notes = new List<string>();
        var failedSearches = 0;
        var searches = supportedScopes is null
            ? Searches
            : Searches
                .Where(search =>
                {
                    var resource = search[..search.IndexOf('?')];
                    return supportedScopes.Contains($"patient/{resource}.read");
                })
                .ToArray();
        foreach (var search in searches)
        {
            var next = $"{fhirBase}/{search.Replace("{p}", Uri.EscapeDataString(patient))}";
            for (var page2 = 0; next is not null && page2 < 20; page2++)
            {
                string body;
                try
                {
                    body = await GetStringAsync(http, next, access, ct);
                }
                catch (HttpRequestException ex)
                {
                    notes.Add(
                        $"{search.Replace("patient={p}&", "").Replace("?patient={p}", "")}: {ex.Message}"
                    );
                    failedSearches++;
                    break;
                }
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("entry", out var entries))
                    foreach (var entry in entries.EnumerateArray())
                        if (
                            entry.TryGetProperty("resource", out var r)
                            && r.TryGetProperty("resourceType", out var t)
                            && t.GetString() != "OperationOutcome"
                        )
                            resources.Add(r.Clone());
                next = null;
                if (doc.RootElement.TryGetProperty("link", out var links))
                    foreach (var l in links.EnumerateArray())
                        if (
                            l.TryGetProperty("relation", out var rel)
                            && rel.GetString() == "next"
                            && l.TryGetProperty("url", out var u)
                            && u.GetString() is { } nu
                            && Uri.TryCreate(nu, UriKind.Absolute, out var nuri)
                            && nuri.Host == origin.Host
                            && nuri.Scheme == Uri.UriSchemeHttps
                        )
                            next = nu;
            }
        }
        // Dedupe identical resources returned by overlapping searches (for example both Condition categories).
        var seen = new HashSet<string>();
        var unique = resources.Where(r => seen.Add(r.GetRawText())).ToList();
        var documents = await DownloadDocumentsAsync(
            http,
            fhirBase,
            origin,
            access,
            unique,
            notes,
            ct,
            supportedScopes: supportedScopes
        );
        return new SmartFhirFetch(
            WithCurrentLists(
                unique,
                notes,
                DateTimeOffset.UtcNow,
                searches
                    .Select(search => search[..search.IndexOf('?')])
                    .ToHashSet(StringComparer.Ordinal)
            ),
            notes,
            documents,
            searches.Length,
            failedSearches
        );
    }

    /// <summary>
    /// Turns Epic's lists into the dated snapshots the current-list tool reads. Epic's problem and allergy lists are already
    /// current; they only lack a date, so they get the time of this fetch and the standard section code. Epic has no current
    /// medication list (only retired per-encounter ones), so one is built from the active MedicationRequests, but only when
    /// that search succeeded, since an empty list built from a failed search would claim the person takes nothing.
    /// </summary>
    /// <param name="resources">FHIR resources returned by completed searches.</param>
    /// <param name="notes">Errors reported by searches or document downloads.</param>
    /// <param name="now">Timestamp used for synthesized current-list snapshots.</param>
    /// <param name="searchedResourceTypes">Resource types whose searches ran; <see langword="null"/> preserves the legacy assumption that all types were searched.</param>
    /// <returns>The source resources and only those synthesized lists backed by searches that ran successfully.</returns>
    public static List<JsonElement> WithCurrentLists(
        IReadOnlyList<JsonElement> resources,
        IReadOnlyList<string> notes,
        DateTimeOffset now,
        IReadOnlySet<string>? searchedResourceTypes = null
    )
    {
        var date = now.UtcDateTime.ToString(
            "yyyy-MM-dd'T'HH:mm:ss'Z'",
            CultureInfo.InvariantCulture
        );
        var result = new List<JsonElement>();
        foreach (var r in resources)
        {
            if (r.GetProperty("resourceType").GetString() != "List")
            {
                result.Add(r);
                continue;
            }
            var epicCode =
                r.TryGetProperty("code", out var c)
                && c.TryGetProperty("coding", out var cs)
                && cs.ValueKind == JsonValueKind.Array
                && cs.GetArrayLength() > 0
                && cs[0].TryGetProperty("code", out var cc)
                    ? cc.GetString()
                    : null;
            var current = r.TryGetProperty("status", out var st) && st.GetString() == "current";
            var loinc = epicCode switch
            {
                "problems" => ("11450-4", "Problem list"),
                "allergies" => ("48765-2", "Allergy list"),
                _ => default,
            };
            if (!current || loinc.Item1 is null)
                continue; // retired per-encounter and other lists are dropped
            var node = JsonNode.Parse(r.GetRawText())!.AsObject();
            node["code"] = new JsonObject
            {
                ["coding"] = new JsonArray(
                    new JsonObject
                    {
                        ["system"] = "http://loinc.org",
                        ["code"] = loinc.Item1,
                        ["display"] = loinc.Item2,
                    }
                ),
            };
            node["date"] = date;
            result.Add(JsonDocument.Parse(node.ToJsonString()).RootElement.Clone());
        }

        bool WasSearched(string resourceType) =>
            searchedResourceTypes is null || searchedResourceTypes.Contains(resourceType);

        if (WasSearched("MedicationRequest") && !notes.Any(n => n.StartsWith("MedicationRequest")))
            result.Add(
                SnapshotList(
                    "epic-current-medications",
                    "Current medications",
                    "10160-0",
                    "Medications",
                    "MedicationRequest",
                    resources.Where(r =>
                        Is(r, "MedicationRequest") && StatusIs(r, "status", "active")
                    ),
                    "No active medication orders",
                    date
                )
            );

        // Apps limited to the USCDI set cannot read Epic's List resource. When a list is missing, build it from the resources
        // behind it, but only if that search succeeded (an empty list from a failed search would claim the person has none).
        bool Have(string loinc) =>
            result.Any(r =>
                Is(r, "List")
                && r.TryGetProperty("code", out var c)
                && c.GetRawText().Contains(loinc)
            );
        if (
            !Have("11450-4")
            && WasSearched("Condition")
            && !notes.Any(n => n.StartsWith("Condition?category=problem-list-item"))
        )
            result.Add(
                SnapshotList(
                    "epic-current-problems",
                    "Problem list",
                    "11450-4",
                    "Problem list",
                    "Condition",
                    resources.Where(r =>
                        Is(r, "Condition") && HasCategory(r, "problem-list-item") && !IsInactive(r)
                    ),
                    "No active problems",
                    date
                )
            );
        if (
            !Have("48765-2")
            && WasSearched("AllergyIntolerance")
            && !notes.Any(n => n.StartsWith("AllergyIntolerance"))
        )
            result.Add(
                SnapshotList(
                    "epic-current-allergies",
                    "Allergy list",
                    "48765-2",
                    "Allergy list",
                    "AllergyIntolerance",
                    resources.Where(r => Is(r, "AllergyIntolerance") && !IsInactive(r)),
                    "No known active allergies recorded",
                    date
                )
            );
        return result;
    }

    private static bool Is(JsonElement r, string type) =>
        r.TryGetProperty("resourceType", out var t) && t.GetString() == type;

    private static bool StatusIs(JsonElement r, string property, string value) =>
        r.TryGetProperty(property, out var s) && s.GetString() == value;

    private static bool HasCategory(JsonElement r, string code) =>
        r.TryGetProperty("category", out var cats)
        && cats.ValueKind == JsonValueKind.Array
        && cats.EnumerateArray()
            .Any(c =>
                c.TryGetProperty("coding", out var cs)
                && cs.ValueKind == JsonValueKind.Array
                && cs.EnumerateArray()
                    .Any(x => x.TryGetProperty("code", out var v) && v.GetString() == code)
            );

    /// <summary>True for a Condition or allergy that is resolved, inactive, remission or entered in error; a missing status counts as active.</summary>
    private static bool IsInactive(JsonElement r)
    {
        if (
            r.TryGetProperty("verificationStatus", out var v)
            && v.TryGetProperty("coding", out var vc)
            && vc.ValueKind == JsonValueKind.Array
            && vc.EnumerateArray()
                .Any(x =>
                    x.TryGetProperty("code", out var c)
                    && c.GetString() is "entered-in-error" or "refuted"
                )
        )
            return true;
        if (
            r.TryGetProperty("clinicalStatus", out var s)
            && s.TryGetProperty("coding", out var sc)
            && sc.ValueKind == JsonValueKind.Array
        )
            return sc.EnumerateArray()
                .Any(x =>
                    x.TryGetProperty("code", out var c)
                    && c.GetString() is "inactive" or "resolved" or "remission"
                );
        return false;
    }

    private static JsonElement SnapshotList(
        string id,
        string title,
        string loinc,
        string display,
        string refType,
        IEnumerable<JsonElement> items,
        string emptyText,
        string date
    )
    {
        var entries = new JsonArray();
        foreach (var r in items.Where(r => r.TryGetProperty("id", out _)))
            entries.Add(
                new JsonObject
                {
                    ["item"] = new JsonObject
                    {
                        ["reference"] = refType + "/" + r.GetProperty("id").GetString(),
                    },
                }
            );
        var list = new JsonObject
        {
            ["resourceType"] = "List",
            ["id"] = id,
            ["status"] = "current",
            ["mode"] = "snapshot",
            ["title"] = title,
            ["code"] = new JsonObject
            {
                ["coding"] = new JsonArray(
                    new JsonObject
                    {
                        ["system"] = "http://loinc.org",
                        ["code"] = loinc,
                        ["display"] = display,
                    }
                ),
            },
            ["date"] = date,
        };
        if (entries.Count > 0)
            list["entry"] = entries;
        else
            list["emptyReason"] = new JsonObject { ["text"] = emptyText };
        return JsonDocument.Parse(list.ToJsonString()).RootElement.Clone();
    }

    /// <summary>A FHIR collection Bundle of the fetched resources, in the form the file importer already reads.</summary>
    public static string ToBundle(IEnumerable<JsonElement> resources)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("resourceType", "Bundle");
            w.WriteString("type", "collection");
            w.WriteStartArray("entry");
            foreach (var r in resources)
            {
                w.WriteStartObject();
                w.WritePropertyName("resource");
                r.WriteTo(w);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string Required(JsonDocument d, string name) =>
        d.RootElement.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String
        && v.GetString() is { Length: > 0 } s
            ? s
            : throw new InvalidOperationException($"The response had no '{name}'.");

    /// <summary>The server's own reason from an OperationOutcome (diagnostics or text), shortened; empty if there is none.</summary>
    private static string Reason(string body)
    {
        try
        {
            using var d = JsonDocument.Parse(body);
            if (
                d.RootElement.TryGetProperty("issue", out var issues)
                && issues.GetArrayLength() > 0
            )
            {
                var i = issues[0];
                string? text =
                    i.TryGetProperty("diagnostics", out var dg) ? dg.GetString()
                    : i.TryGetProperty("details", out var de)
                    && de.TryGetProperty("text", out var t)
                        ? t.GetString()
                    : null;
                if (!string.IsNullOrWhiteSpace(text))
                    return " (" + (text.Length > 200 ? text[..200] : text) + ")";
            }
        }
        catch (JsonException) { }
        return "";
    }

    /// <summary>The OAuth error code and description from a token error body (never anything that could hold a credential).</summary>
    private static string OAuthError(string body)
    {
        try
        {
            using var d = JsonDocument.Parse(body);
            string F(string n) =>
                d.RootElement.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString()!
                    : "";
            var e = F("error");
            var desc = F("error_description");
            return e.Length + desc.Length == 0
                ? ""
                : $" ({e}{(desc.Length > 0 ? ": " + desc : "")})";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>Confidential clients send their client secret in the token request body (client_secret_post).</summary>
    private static Dictionary<string, string> WithSecret(
        this Dictionary<string, string> form,
        string? clientSecret
    )
    {
        if (clientSecret is { Length: > 0 })
            form["client_secret"] = clientSecret;
        return form;
    }

    /// <summary>
    /// Sandbox experiment: reports whether the token response carried a refresh token, how long things last, and whether the
    /// refresh token can be exchanged without signing in again. Token values are never printed.
    /// </summary>
    private static async Task ProbeRefreshAsync(
        HttpClient http,
        string tokenUrl,
        string clientId,
        string? clientSecret,
        JsonElement token,
        Action<string> say,
        CancellationToken ct
    )
    {
        string Field(string n) => token.TryGetProperty(n, out var v) ? v.ToString() : "(absent)";
        say(
            $"Probe: token_type={Field("token_type")}, expires_in={Field("expires_in")}, scope granted={Field("scope")}"
        );
        say(
            $"Probe: refresh_token {(token.TryGetProperty("refresh_token", out _) ? "PRESENT" : "ABSENT")}"
        );
        if (
            !token.TryGetProperty("refresh_token", out var rt)
            || rt.GetString() is not { Length: > 0 } refresh
        )
            return;
        using var res = await http.PostAsync(
            tokenUrl,
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refresh,
                    ["client_id"] = clientId,
                }.WithSecret(clientSecret)
            ),
            ct
        );
        var body = await res.Content.ReadAsStringAsync(ct);
        say($"Probe: refresh exchange HTTP {(int)res.StatusCode}");
        if (!res.IsSuccessStatusCode)
        {
            say("Probe: refresh error: " + Reason(body));
            return;
        }
        using var again = JsonDocument.Parse(body);
        var next = again.RootElement.TryGetProperty("refresh_token", out var nrt)
            ? nrt.GetString()
            : null;
        var rotation =
            string.IsNullOrEmpty(next) ? "ABSENT (same token stays valid)"
            : next == refresh ? "PRESENT (same value, not rotated)"
            : "PRESENT (new value, rotated)";
        say(
            $"Probe: refreshed expires_in={(again.RootElement.TryGetProperty("expires_in", out var e) ? e.ToString() : "(absent)")}, new refresh_token {rotation}, access token {(again.RootElement.TryGetProperty("access_token", out _) ? "present" : "absent")}"
        );
    }

    private const int MaxDocuments = 20;
    private const int MaxDocumentBytes = 10 * 1024 * 1024;

    /// <summary>
    /// Downloads the XML attachments of the fetched DocumentReferences (Epic's generated C-CDA documents) so the file importer's
    /// converter can read them. HTML and PDF notes are left as DocumentReference records. Only Binary links on the health
    /// system's own host are followed, and anything that is not a C-CDA ClinicalDocument is dropped with a note.
    /// </summary>
    /// <param name="supportedScopes">Authoritative SMART patient scopes, or <see langword="null"/> to allow document retrieval as before.</param>
    public static async Task<List<SmartFhirDocument>> DownloadDocumentsAsync(
        HttpClient http,
        string fhirBase,
        Uri origin,
        string access,
        IReadOnlyList<JsonElement> resources,
        List<string> notes,
        CancellationToken ct,
        TimeSpan? perDocumentTimeout = null,
        IReadOnlySet<string>? supportedScopes = null
    )
    {
        if (
            supportedScopes is not null
            && !supportedScopes.Contains("patient/DocumentReference.read")
        )
            return [];
        // Relative and root-relative links resolve against the endpoint the way a browser would.
        var baseUri = new Uri(fhirBase.TrimEnd('/') + "/");
        var candidates = new List<(DateTimeOffset Date, Uri Target)>();
        var seen = new HashSet<string>();
        foreach (
            var r in resources.Where(r =>
                Is(r, "DocumentReference") && r.TryGetProperty("content", out _)
            )
        )
        {
            var date =
                r.TryGetProperty("date", out var d)
                && DateTimeOffset.TryParse(
                    d.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,
                    out var dt
                )
                    ? dt
                    : DateTimeOffset.MinValue;
            foreach (var c in r.GetProperty("content").EnumerateArray())
            {
                if (
                    !c.TryGetProperty("attachment", out var att)
                    || !att.TryGetProperty("url", out var u)
                    || u.GetString() is not { Length: > 0 } link
                )
                    continue;
                if (
                    !(
                        att.TryGetProperty("contentType", out var ct0)
                        && ct0.GetString() is { } type
                        && type.Contains("xml", StringComparison.OrdinalIgnoreCase)
                    )
                )
                    continue;
                if (!Uri.TryCreate(baseUri, link, out var target))
                    continue;
                if (
                    target.Host != origin.Host
                    || target.Scheme != Uri.UriSchemeHttps
                    || !seen.Add(target.AbsoluteUri)
                )
                    continue;
                candidates.Add((date, target));
            }
        }

        // Keep the newest documents when there are more than the limit.
        if (candidates.Count > MaxDocuments)
            notes.Add($"Documents: kept the newest {MaxDocuments} of {candidates.Count}.");
        var docs = new List<(DateTimeOffset Date, SmartFhirDocument Doc)>();
        foreach (var (date, target) in candidates.OrderByDescending(x => x.Date).Take(MaxDocuments))
        {
            // HttpClient.Timeout stops covering the body once the headers arrive, so each document gets its own deadline.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(perDocumentTimeout ?? TimeSpan.FromSeconds(60));
            try
            {
                var bytes = await GetBytesAsync(
                    http,
                    target.AbsoluteUri,
                    access,
                    "application/xml",
                    deadline.Token
                );
                if (CcdaConverter.IsClinicalDocument(bytes))
                    docs.Add(
                        (
                            date,
                            new SmartFhirDocument(
                                Pkce.Base64Url(SHA256.HashData(bytes))[..16],
                                bytes
                            )
                        )
                    );
                else
                    notes.Add(
                        "Document "
                            + target.AbsolutePath
                            + ": not a C-CDA clinical document, skipped."
                    );
            }
            catch (HttpRequestException ex)
            {
                notes.Add("Document " + target.AbsolutePath + ": " + ex.Message);
            }
            catch (IOException ex)
            {
                notes.Add(
                    "Document "
                        + target.AbsolutePath
                        + ": connection failed while reading ("
                        + ex.Message
                        + "), skipped."
                );
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                notes.Add("Document " + target.AbsolutePath + ": timed out, skipped.");
            }
        }
        // Oldest first: the same clinical entry repeats across documents with the same id, and the importer lets the last one
        // imported replace the earlier state, so a newer document must be imported after an older one.
        return docs.OrderBy(x => x.Date).Select(x => x.Doc).ToList();
    }

    private static async Task<byte[]> GetBytesAsync(
        HttpClient http,
        string url,
        string bearer,
        string accept,
        CancellationToken ct
    )
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.ParseAdd(accept);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer",
            bearer
        );
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)res.StatusCode}");
        if (res.Content.Headers.ContentLength > MaxDocumentBytes)
            throw new HttpRequestException("document too large");
        // Read in pieces and stop at the limit, since a chunked response carries no length to check up front.
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + n > MaxDocumentBytes)
                throw new HttpRequestException("document too large");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    private static async Task<string> GetStringAsync(
        HttpClient http,
        string url,
        string? bearer,
        CancellationToken ct
    )
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.ParseAdd("application/fhir+json");
        req.Headers.Accept.ParseAdd("application/json");
        if (bearer is not null)
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer",
                bearer
            );
        using var res = await http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)res.StatusCode}{Reason(body)}");
        return body;
    }
}
