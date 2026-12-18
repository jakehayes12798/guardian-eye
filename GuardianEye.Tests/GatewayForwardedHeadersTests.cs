using System.Net;
using GuardianEye.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;

namespace GuardianEye.Tests;

/// <summary>Verifies that forwarded client addresses remain trusted only through loopback proxies.</summary>
public class GatewayForwardedHeadersTests
{
    /// <summary>The configured trusted proxies stay limited to IPv4 and IPv6 loopback.</summary>
    [Fact]
    public void Forwarded_headers_trust_only_loopback_proxies_and_no_known_networks()
    {
        var options = new ForwardedHeadersOptions();
        options.KnownIPNetworks.Add(new(System.Net.IPAddress.Parse("10.0.0.0"), 8));
        options.KnownProxies.Add(IPAddress.Parse("203.0.113.5"));

        GatewayForwardedHeaders.Configure(options);

        Assert.Equal(
            ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            options.ForwardedHeaders
        );
        Assert.Equal(1, options.ForwardLimit);
        Assert.Empty(options.KnownIPNetworks);
        Assert.Equal(new[] { IPAddress.Loopback, IPAddress.IPv6Loopback }, options.KnownProxies);
    }
}
