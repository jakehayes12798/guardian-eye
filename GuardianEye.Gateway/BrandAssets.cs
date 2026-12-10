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
        """
        <!doctype html>
        <html lang="en">
        <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="description" content="GuardianEye is open-source, self-hosted software for household records and authenticated AI assistant tools.">
            <meta name="color-scheme" content="dark light">
            <title>GuardianEye — household records, on your terms</title>
            <link rel="icon" href="/favicon.svg" type="image/svg+xml">
            <link rel="icon" href="/favicon.ico" sizes="any">
            <link rel="apple-touch-icon" href="/apple-touch-icon.png">
            <style>
                :root {
                    color-scheme: dark light;
                    font-family: system-ui, "Segoe UI", sans-serif;
                    background: #101c2c;
                    color: #f2f6f8;
                }
                * { box-sizing: border-box; }
                body {
                    margin: 0;
                    min-height: 100vh;
                    background: #101c2c;
                    color: #f2f6f8;
                    font-size: 16px;
                    line-height: 1.6;
                }
                a { color: #63d2c5; }
                a:focus-visible { outline: 3px solid #63d2c5; outline-offset: 4px; }
                .page { width: min(100% - 2rem, 900px); margin: 0 auto; padding: 2rem 0; }
                .brand { display: flex; align-items: center; gap: .8rem; font-weight: 700; letter-spacing: .02em; }
                .brand img { width: 44px; height: 44px; }
                .hero { max-width: 760px; padding: 4.5rem 0 3rem; }
                .eyebrow { color: #63d2c5; font-size: .82rem; font-weight: 700; letter-spacing: .12em; text-transform: uppercase; }
                h1 { max-width: 700px; margin: .6rem 0 1rem; font-size: clamp(2.4rem, 7vw, 4.4rem); line-height: 1.05; letter-spacing: -.04em; }
                h2 { margin: 0 0 .6rem; font-size: 1.15rem; }
                .lead { max-width: 680px; color: #c5d1da; font-size: 1.15rem; }
                .button {
                    display: inline-block;
                    margin-top: 1rem;
                    padding: .7rem 1rem;
                    border: 1px solid #63d2c5;
                    border-radius: .45rem;
                    color: #101c2c;
                    background: #63d2c5;
                    font-weight: 700;
                    text-decoration: none;
                }
                .button:hover { background: #86e1d6; }
                .cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 220px), 1fr)); gap: 1rem; }
                .card, .note { padding: 1.2rem; border: 1px solid #354759; border-radius: .65rem; background: #162538; }
                .card p, .note p { margin: 0; color: #c5d1da; }
                .note { margin-top: 1rem; }
                footer { margin-top: 2rem; padding-top: 1rem; border-top: 1px solid #354759; color: #a9bac8; font-size: .9rem; }
                @media (prefers-color-scheme: light) {
                    :root, body { background: #f2f6f8; color: #101c2c; }
                    a { color: #087f80; }
                    a:focus-visible { outline-color: #087f80; }
                    .eyebrow { color: #087f80; }
                    .lead, .card p, .note p { color: #4b6072; }
                    .button { color: #fff; background: #087f80; border-color: #087f80; }
                    .button:hover { background: #066b6c; }
                    .card, .note { background: #fff; border-color: #cbd7df; }
                    footer { color: #5e7384; border-color: #cbd7df; }
                }
            </style>
        </head>
        <body>
            <main class="page">
                <header class="brand">
                    <img src="/favicon.svg" alt="">
                    <span>GuardianEye</span>
                </header>
                <section class="hero" aria-labelledby="page-title">
                    <p class="eyebrow">Open source · self-hosted</p>
                    <h1 id="page-title">Household records, on your terms.</h1>
                    <p class="lead">GuardianEye brings selected household records together on a computer you control and makes approved tools available to authenticated AI assistants through the Model Context Protocol (MCP).</p>
                    <a class="button" href="https://github.com/jakehayes12798/guardian-eye">Explore the project</a>
                </section>
                <div class="cards">
                    <section class="card">
                        <h2>Hosted by the household</h2>
                        <p>GuardianEye is designed to run in the household's own environment, with its data and integrations managed there.</p>
                    </section>
                    <section class="card">
                        <h2>Access stays protected</h2>
                        <p>The Gateway requires authentication and applies the household's access rules before an assistant can use its tools.</p>
                    </section>
                    <section class="card">
                        <h2>Built in the open</h2>
                        <p>GuardianEye is an independent open-source project. Its code, documentation, and license are available in the public repository.</p>
                    </section>
                </div>
                <section class="note" aria-labelledby="about-page">
                    <h2 id="about-page">About this page</h2>
                    <p>This is a static project page. It has no signup form and does not request or accept health records. GuardianEye is software for organizing household information; it is not a healthcare provider and does not provide medical advice.</p>
                </section>
                <footer>
                    <a href="https://github.com/jakehayes12798/guardian-eye">Source code and project details</a>
                </footer>
            </main>
        </body>
        </html>
        """;
}
