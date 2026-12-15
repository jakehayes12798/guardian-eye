using ModelContextProtocol;
using Serilog;

namespace GuardianEye.Core.Tools;

/// <summary>
/// A failure whose message was written for the person or assistant who made the call: it says what failed, why, and what to do
/// next, and holds no secret or personal data. The MCP library replaces the message of any other exception with a generic
/// "An error occurred invoking" text, so <see cref="ToolErrors">ToolErrors</see> turns this type into an error the caller can read.
/// </summary>
/// <param name="message">What failed, the specific cause, and the next step.</param>
/// <param name="inner">The underlying exception, kept for the log and never shown to the caller.</param>
public class ToolException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Marks an exception type whose message is always written for the caller, so <see cref="ToolErrors">ToolErrors</see> shows it as it
/// is. Implement it only on exceptions whose every message says what failed and what to do next and holds no secret or personal data.
/// </summary>
public interface ICallerFacingException;

/// <summary>Makes tool failures readable to the caller without exposing server internals.</summary>
public static class ToolErrors
{
    /// <summary>
    /// Runs a tool body and converts its failures into <see cref="McpException">McpException</see>, the only exception type whose message the MCP library
    /// returns to the caller. A <see cref="ToolException">ToolException</see>, <see cref="ICallerFacingException">ICallerFacingException</see>,
    /// <see cref="ArgumentException">ArgumentException</see> or <see cref="UnauthorizedAccessException">UnauthorizedAccessException</see> keeps its
    /// own message, because those are written for the caller. Any other exception is logged in full and reported with its type and a
    /// reference, so the caller knows it was a server fault and the operator can find the detail in the server log.
    /// </summary>
    /// <typeparam name="T">The tool's result type.</typeparam>
    /// <param name="tool">The tool name, used in the message and the log.</param>
    /// <param name="body">The tool's work.</param>
    /// <returns>The result of <paramref name="body">body</paramref>.</returns>
    /// <exception cref="McpException">The call failed; the message names the cause and the next step.</exception>
    public static async Task<T> RunAsync<T>(string tool, Func<Task<T>> body)
    {
        try
        {
            return await body();
        }
        catch (McpException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
            when (ex
                    is ToolException
                        or ICallerFacingException
                        or ArgumentException
                        or UnauthorizedAccessException
            )
        {
            throw new McpException(ex.Message, ex);
        }
        catch (Exception ex)
        {
            var reference = Guid.NewGuid().ToString("N")[..8];
            Log.Error(
                ex,
                "Tool {Tool} failed unexpectedly (reference {Reference})",
                tool,
                reference
            );
            throw new McpException(
                $"{tool} failed because of an unexpected server error ({ex.GetType().Name}). The full detail is in the server log under reference {reference}. Next step: try again; if it keeps failing, give the household administrator this reference and the time of the call.",
                ex
            );
        }
    }
}
