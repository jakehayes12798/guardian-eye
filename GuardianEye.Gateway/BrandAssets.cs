using System.Reflection;
using ModelContextProtocol.Protocol;

namespace GuardianEye.Gateway;

/// <summary>The GuardianEye mark, embedded in the gateway so nothing depends on a public URL. Regenerate with scripts/build-brand-icons.ps1.</summary>
public static class BrandAssets
{
    public const string ServerName = "GuardianEye";
    public const string Tagline = "A private MCP hub for household records.";

    public static byte[] Bytes(string name)
    {
        using var s =
            typeof(BrandAssets).Assembly.GetManifestResourceStream("Brand." + name)
            ?? throw new InvalidOperationException($"Missing embedded brand asset '{name}'.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static string DataUri(string name, string mime) =>
        $"data:{mime};base64,{Convert.ToBase64String(Bytes(name))}";

    /// <summary>Icons for MCP server info (spec 2025-11-25). The dark tile suits dark surfaces and the light tile suits light ones.</summary>
    public static List<Icon> McpIcons() =>
        [
            new()
            {
                Source = DataUri("icon.svg", "image/svg+xml"),
                MimeType = "image/svg+xml",
                Sizes = ["any"],
                Theme = "dark",
            },
            new()
            {
                Source = DataUri("icon-256.png", "image/png"),
                MimeType = "image/png",
                Sizes = ["256x256"],
                Theme = "dark",
            },
            new()
            {
                Source = DataUri("icon-light.svg", "image/svg+xml"),
                MimeType = "image/svg+xml",
                Sizes = ["any"],
                Theme = "light",
            },
            new()
            {
                Source = DataUri("icon-256-light.png", "image/png"),
                MimeType = "image/png",
                Sizes = ["256x256"],
                Theme = "light",
            },
        ];

    public static Implementation ServerInfo(string publicUrl) =>
        new()
        {
            Name = ServerName,
            Version = GuardianEye.Core.BuildInfo.VersionOf(typeof(BrandAssets).Assembly),
            Title = ServerName,
            WebsiteUrl = publicUrl,
            Icons = McpIcons(),
        };

    public static readonly string LandingPage =
        "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">"
        + "<title>GuardianEye</title><link rel=\"icon\" href=\"/favicon.svg\" type=\"image/svg+xml\"><link rel=\"icon\" href=\"/favicon.ico\" sizes=\"any\">"
        + "<link rel=\"apple-touch-icon\" href=\"/apple-touch-icon.png\"><meta name=\"color-scheme\" content=\"dark light\">"
        + "<style>body{margin:0;min-height:100vh;display:grid;place-items:center;background:#101C2C;color:#F2F6F8;font:16px/1.5 system-ui,Segoe UI,sans-serif}"
        + "main{text-align:center;padding:2rem}img{width:96px;height:96px}h1{margin:.75rem 0 .25rem;font-size:1.75rem;font-weight:650}"
        + "h1 span{color:#63D2C5}p{margin:0;color:#B8C6D2}@media(prefers-color-scheme:light){body{background:#F2F6F8;color:#101C2C}h1 span{color:#087F80}p{color:#71869A}}</style></head>"
        + "<body><main><img src=\"/favicon.svg\" alt=\"GuardianEye mark\"><h1>Guardian<span>Eye</span></h1><p>"
        + Tagline
        + "</p></main></body></html>";
}
