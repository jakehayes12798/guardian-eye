using GuardianEye.Core.Tools;
using ModelContextProtocol;

namespace GuardianEye.Tests;

/// <summary>
/// The MCP library hides the message of every exception except <see cref="McpException">McpException</see> behind "An error occurred invoking",
/// so a tool failure must be converted to one to be readable. Pure, no database.
/// </summary>
public class ToolErrorsTests
{
    [Fact]
    public async Task A_message_written_for_the_caller_reaches_the_caller()
    {
        foreach (
            Exception written in new Exception[]
            {
                new ToolException("No provider matches 'x'. Next step: retry with an id."),
                new CallerFacing("The file is too large. Next step: send a smaller file."),
                new ArgumentException("The slug is unknown. Next step: use a listed slug."),
                new UnauthorizedAccessException(
                    "Only the person can do this. Next step: sign in as them."
                ),
            }
        )
        {
            var error = await Assert.ThrowsAsync<McpException>(() =>
                ToolErrors.RunAsync<string>("a_tool", () => throw written)
            );

            Assert.Contains(written.Message, error.Message);
            Assert.Same(written, error.InnerException);
        }
    }

    [Fact]
    public async Task An_unexpected_fault_names_its_type_and_a_log_reference_but_not_its_message()
    {
        var error = await Assert.ThrowsAsync<McpException>(() =>
            ToolErrors.RunAsync<string>("a_tool", () =>
                throw new InvalidOperationException("relation \"health.provider\" does not exist")
            )
        );

        Assert.Contains("a_tool", error.Message);
        Assert.Contains("InvalidOperationException", error.Message);
        Assert.Contains("reference", error.Message);
        Assert.Contains("server log", error.Message);
        Assert.DoesNotContain("health.provider", error.Message);
    }

    [Fact]
    public async Task An_MCP_error_passes_through_and_cancellation_is_not_an_error()
    {
        var already = new McpException("Already readable. Next step: retry.");
        var same = await Assert.ThrowsAsync<McpException>(() =>
            ToolErrors.RunAsync<string>("a_tool", () => throw already)
        );
        Assert.Same(already, same);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ToolErrors.RunAsync<string>("a_tool", () => throw new OperationCanceledException())
        );
    }

    [Fact]
    public async Task A_successful_tool_returns_its_result()
    {
        Assert.Equal("done", await ToolErrors.RunAsync("a_tool", () => Task.FromResult("done")));
    }

    private sealed class CallerFacing(string message) : Exception(message), ICallerFacingException;
}
