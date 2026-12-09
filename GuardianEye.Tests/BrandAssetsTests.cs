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
}
