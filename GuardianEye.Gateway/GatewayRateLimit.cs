using Microsoft.AspNetCore.RateLimiting;

namespace GuardianEye.Gateway;

/// <summary>
/// Which rate-limit policy an anonymous or MCP request falls under. It is read from the endpoint that routing resolved, not from
/// the URL text, so a trailing slash or other spelling that still reaches the same handler cannot slip past the limits.
/// </summary>
public static class GatewayRateLimit
{
    /// <summary>The policy name the resolved endpoint was mapped with (for example "plaid-webhook" or "mcp"); null when the endpoint has none.</summary>
    public static string? RouteName(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
}
