using GuardianEye.Core.Logging;
using Serilog.Events;
using Serilog.Parsing;

namespace GuardianEye.Tests;

/// <summary>The request log lines that would carry a one-time health portal sign-in code are dropped; everything else is kept.</summary>
public class SerilogSetupTests
{
    private static LogEvent Event(string path, string? query)
    {
        var props = new List<LogEventProperty> { new("Path", new ScalarValue(path)) };
        if (query is not null)
            props.Add(new LogEventProperty("QueryString", new ScalarValue(query)));
        return new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Information,
            null,
            new MessageTemplateParser().Parse("Request starting"),
            props
        );
    }

    [Theory]
    [InlineData("/health-systems/callback", "?code=abc&state=xyz")]
    [InlineData("/Health-Systems/Callback", "?code=abc")]
    [InlineData("/plaid/link", "?state=abc123")]
    [InlineData("/Plaid/Link", "?state=abc123")]
    [InlineData("/plaid/callback", "?state=abc123")]
    public void Sign_in_request_lines_with_credentials_are_dropped(string path, string query) =>
        Assert.True(SerilogSetup.CarriesSignInSecrets(Event(path, query)));

    [Theory]
    [InlineData("/mcp", "")]
    [InlineData("/mcp", "?x=1")]
    [InlineData("/healthz", null)]
    [InlineData("/health-systems/callback", "")]
    [InlineData("/health-systems/callback", null)]
    [InlineData("/plaid/link", "")]
    [InlineData("/plaid/webhook", null)]
    public void Other_request_lines_are_kept(string path, string? query) =>
        Assert.False(SerilogSetup.CarriesSignInSecrets(Event(path, query)));

    [Fact]
    public void A_line_with_no_path_is_kept() =>
        Assert.False(
            SerilogSetup.CarriesSignInSecrets(
                new LogEvent(
                    DateTimeOffset.UtcNow,
                    LogEventLevel.Information,
                    null,
                    new MessageTemplateParser().Parse("hello"),
                    []
                )
            )
        );
}
