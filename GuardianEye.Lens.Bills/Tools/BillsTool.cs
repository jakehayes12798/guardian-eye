using System.ComponentModel;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Lens.Bills.Services;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Bills.Tools;

/// <summary>
/// Exposes the Bills Lens's <c>get_all_bills</c> MCP tool.
/// </summary>
[McpServerToolType]
public class BillsTool(BillsOrchestrator orchestrator)
{
    /// <summary>
    /// Runs every configured bill source and returns a consolidated, JSON-encoded list of bills: name, amount
    /// due, due date, payment URL, and success/error status for each.
    /// </summary>
    [
        McpServerTool(Name = "get_all_bills", ReadOnly = true),
        Description(
            "Runs every configured bill source and returns a consolidated, JSON-encoded list of bills: name, amount due, due date, payment URL, and success/error status for each. If a refresh fails, the last stored values are marked IsCached and FetchedAt gives their age."
        )
    ]
    public Task<string> GetAllBillsAsync() => ToolErrors.RunAsync("get_all_bills", async () =>
        {
            var results = await orchestrator.RunAllAsync();
            var ordered = results.OrderBy(r => r.DueDate).ToList();
            return JsonSerializer.Serialize(
                ordered,
                new JsonSerializerOptions { WriteIndented = true }
            );
        });
}
