using System.Threading.RateLimiting;
using GuardianEye.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace GuardianEye.Tests;

/// <summary>The rate-limit route comes from the endpoint routing resolved, so another spelling of the same URL gets the same limits.</summary>
public class GatewayRateLimitTests
{
    [Fact]
    public void A_request_with_no_resolved_endpoint_has_no_route()
    {
        Assert.Null(GatewayRateLimit.RouteName(new DefaultHttpContext()));
    }

    [Fact]
    public void An_endpoint_mapped_with_a_policy_reports_that_policy()
    {
        var context = new DefaultHttpContext();
        context.SetEndpoint(
            new Endpoint(
                _ => Task.CompletedTask,
                new EndpointMetadataCollection(new EnableRateLimitingAttribute("plaid-webhook")),
                "test"
            )
        );

        Assert.Equal("plaid-webhook", GatewayRateLimit.RouteName(context));
    }

    [Theory]
    [InlineData("/limited")]
    [InlineData("/limited/")]
    [InlineData("/LIMITED")]
    [InlineData("/Limited/")]
    public async Task Every_spelling_that_reaches_the_handler_resolves_to_the_same_route(
        string path
    )
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddRateLimiter(o =>
            o.AddPolicy("test-policy", _ => RateLimitPartition.GetNoLimiter("all"))
        );
        await using var app = builder.Build();
        string? seen = "not-run";
        app.UseRateLimiter();
        app.Use(
            async (context, next) =>
            {
                seen = GatewayRateLimit.RouteName(context);
                await next();
            }
        );
        app.MapGet("/limited", () => "ok").RequireRateLimiting("test-policy");
        await app.StartAsync();
        var address = app.Urls.First();

        using var http = new HttpClient();
        var response = await http.GetAsync(address + path);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("test-policy", seen);
        await app.StopAsync();
    }
}
