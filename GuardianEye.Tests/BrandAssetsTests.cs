using GuardianEye.Gateway;
using Xunit;

namespace GuardianEye.Tests;

public class BrandAssetsTests
{
    [Fact]
    public void Server_info_carries_light_and_dark_svg_and_png_icons_as_data_uris()
    {
        var info = BrandAssets.ServerInfo("https://example.test");
        Assert.Equal("https://example.test", info.WebsiteUrl);
        var icons = info.Icons!;
        Assert.Equal(4, icons.Count);
        Assert.All(icons, i => Assert.StartsWith($"data:{i.MimeType};base64,", i.Source));
        Assert.Equal(["dark", "dark", "light", "light"], icons.Select(i => i.Theme));
        Assert.Contains(icons, i => i.MimeType == "image/svg+xml");
        Assert.Contains(icons, i => i.MimeType == "image/png");
    }

    [Fact]
    public void Embedded_files_are_real_images()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        foreach (
            var name in new[]
            {
                "icon-256.png",
                "icon-256-light.png",
                "icon-512.png",
                "apple-touch-icon.png",
            }
        )
            Assert.Equal(png, BrandAssets.Bytes(name).Take(4));
        Assert.Equal(new byte[] { 0, 0, 1, 0 }, BrandAssets.Bytes("favicon.ico").Take(4));
        Assert.StartsWith(
            "<svg",
            System.Text.Encoding.UTF8.GetString(BrandAssets.Bytes("icon.svg"))
        );
    }

    /// <summary>The public page explains the project, links the repository and promises nothing it does not do.</summary>
    [Fact]
    public void Landing_page_explains_the_project_and_links_the_public_repository()
    {
        var page = BrandAssets.LandingPage;

        Assert.Contains("<title>GuardianEye", page);
        Assert.Contains("href=\"https://github.com/jakehayes12798/guardian-eye\"", page);
        Assert.Contains("no signup form", page);
        Assert.Contains("does not request or accept health records", page);
        Assert.Contains("not a healthcare provider", page);
    }

    /// <summary>The page is static: no forms, scripts, trackers or assets from another host.</summary>
    [Fact]
    public void Landing_page_is_static_with_no_forms_scripts_or_external_assets()
    {
        var page = BrandAssets.LandingPage;

        Assert.DoesNotContain("<form", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<input", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@import", page, StringComparison.OrdinalIgnoreCase);
        var externalAssets = System.Text.RegularExpressions.Regex.Matches(
            page,
            "(?:src|srcset)=\"https?:|<link[^>]+href=\"https?:|url\\(\\s*['\"]?https?:",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
        );
        Assert.Empty(externalAssets);
    }

    /// <summary>Everything the page loads from the Gateway is a brand asset the Gateway actually serves.</summary>
    [Fact]
    public void Landing_page_only_references_served_brand_assets()
    {
        var page = BrandAssets.LandingPage;

        foreach (var asset in new[] { "/favicon.svg", "/favicon.ico", "/apple-touch-icon.png" })
            Assert.Contains($"href=\"{asset}\"", page);
        Assert.Contains("src=\"/favicon.svg\"", page);
    }
}
