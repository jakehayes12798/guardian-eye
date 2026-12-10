using System.Net;
using System.Text;
using System.Text.Json;
using GuardianEye.Lens.Health.Services;

namespace GuardianEye.Tests;

/// <summary>Regression coverage for SMART discovery scope compatibility and endpoint trust.</summary>
public sealed class EpicSyncCompatibilityTests
{
    private const string Base = "https://fhir.example.org/r4";

    private sealed class SmartServer(
        string authorizationEndpoint,
        string tokenEndpoint,
        string[] scopes
    ) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);
            if (
                uri.AbsolutePath.EndsWith(
                    "/.well-known/smart-configuration",
                    StringComparison.Ordinal
                )
            )
            {
                var discovery = JsonSerializer.Serialize(
                    new
                    {
                        authorization_endpoint = authorizationEndpoint,
                        token_endpoint = tokenEndpoint,
                        scopes_supported = scopes,
                    }
                );
                return Task.FromResult(Json(discovery));
            }
            return Task.FromResult(Json("{\"resourceType\":\"Bundle\",\"entry\":[]}"));
        }
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

    /// <summary>Epic discovery without patient scopes keeps the existing authorization and fetch behavior.</summary>
    [Fact]
    public async Task Epic_style_discovery_falls_back_to_all_legacy_scopes_and_searches()
    {
        var server = new SmartServer(
            Base + "/auth",
            Base + "/oauth2/token",
            ["openid", "fhirUser", "launch", "profile", "epic/synthetic"]
        );
        using var http = new HttpClient(server);

        var smart = await EpicSync.DiscoverDetailsAsync(http, Base, default);

        Assert.Null(smart.ScopesSupported);
        Assert.Equal(
            EpicSync.Scopes.Append("offline_access"),
            EpicSync.RequestedScopes(smart.ScopesSupported, offlineAccess: true)
        );
        var fetched = await EpicSync.FetchAsync(
            http,
            Base,
            "synthetic-access-token",
            "synthetic-patient",
            default,
            smart.ScopesSupported
        );

        Assert.True(fetched.SearchesRun > 0);
        Assert.Contains(
            server.Requests,
            request =>
                request.AbsolutePath.EndsWith("/AllergyIntolerance", StringComparison.Ordinal)
        );
        Assert.Contains(
            server.Requests,
            request => request.AbsolutePath.EndsWith("/DocumentReference", StringComparison.Ordinal)
        );
    }

    /// <summary>Cerner discovery with patient scopes limits authorization and searches to advertised access.</summary>
    [Fact]
    public async Task Cerner_style_discovery_keeps_advertised_patient_scopes_authoritative()
    {
        var server = new SmartServer(
            Base + "/auth",
            Base + "/oauth2/token",
            [
                "openid",
                "fhirUser",
                "offline_access",
                "patient/MedicationRequest.read",
                "patient/DocumentReference.read",
            ]
        );
        using var http = new HttpClient(server);

        var smart = await EpicSync.DiscoverDetailsAsync(http, Base, default);

        Assert.NotNull(smart.ScopesSupported);
        Assert.Equal(
            [
                "openid",
                "fhirUser",
                "patient/MedicationRequest.read",
                "patient/DocumentReference.read",
                "offline_access",
            ],
            EpicSync.RequestedScopes(smart.ScopesSupported, offlineAccess: true)
        );
        var fetched = await EpicSync.FetchAsync(
            http,
            Base,
            "synthetic-access-token",
            "synthetic-patient",
            default,
            smart.ScopesSupported
        );

        Assert.Equal(3, fetched.SearchesRun);
        Assert.Contains(
            server.Requests,
            request => request.AbsolutePath.EndsWith("/MedicationRequest", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            server.Requests,
            request => request.AbsolutePath.EndsWith("/Condition", StringComparison.Ordinal)
        );
    }

    /// <summary>Partial patient scopes do not synthesize current lists for resources that were not searched.</summary>
    [Fact]
    public async Task A_partial_scope_list_does_not_synthesize_unsearched_current_lists()
    {
        var server = new SmartServer(
            Base + "/auth",
            Base + "/oauth2/token",
            ["offline_access", "patient/MedicationRequest.read", "patient/Procedure.read"]
        );
        using var http = new HttpClient(server);
        var smart = await EpicSync.DiscoverDetailsAsync(http, Base, default);

        var fetched = await EpicSync.FetchAsync(
            http,
            Base,
            "synthetic-access-token",
            "synthetic-patient",
            default,
            smart.ScopesSupported
        );

        Assert.Equal(2, fetched.SearchesRun);
        Assert.Contains(
            fetched.Resources,
            r => r.GetRawText().Contains("epic-current-medications", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            fetched.Resources,
            r => r.GetRawText().Contains("epic-current-problems", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            fetched.Resources,
            r => r.GetRawText().Contains("epic-current-allergies", StringComparison.Ordinal)
        );
    }

    /// <summary>An explicitly trusted HTTPS host is accepted for SMART authorization and token endpoints.</summary>
    [Fact]
    public async Task Discovery_accepts_authorization_endpoints_on_the_explicitly_trusted_host()
    {
        var server = new SmartServer(
            "https://auth.example.org/auth",
            "https://auth.example.org/token",
            ["openid"]
        );
        using var http = new HttpClient(server);

        var smart = await EpicSync.DiscoverDetailsAsync(
            http,
            Base,
            default,
            trustedAuthorizationHost: "auth.example.org"
        );

        Assert.Equal("https://auth.example.org/auth", smart.AuthorizationEndpoint);
        Assert.Equal("https://auth.example.org/token", smart.TokenEndpoint);
    }

    /// <summary>An untrusted host is rejected for SMART authorization and token endpoints.</summary>
    [Fact]
    public async Task Discovery_rejects_an_authorization_endpoint_on_an_untrusted_host()
    {
        var server = new SmartServer(
            "https://untrusted.example.net/auth",
            "https://untrusted.example.net/token",
            ["openid"]
        );
        using var http = new HttpClient(server);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EpicSync.DiscoverDetailsAsync(
                http,
                Base,
                default,
                trustedAuthorizationHost: "auth.example.org"
            )
        );

        Assert.Contains(
            "trusted authorization host",
            error.Message,
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Single(server.Requests);
    }
}
