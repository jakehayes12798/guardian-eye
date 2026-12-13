using System.ComponentModel;
using System.Text.Json;
using GuardianEye.Lens.Bills.Services;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Bills.Tools;

/// <summary>
/// Exposes the Bills Lens's <c>get_all_bills</c> MCP tool.
/// </summary>
[McpServerToolType]
public class BillsTool(BillsOrchestrator orchestrator, BillHistory history)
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
    public async Task<string> GetAllBillsAsync()
    {
        var results = await orchestrator.RunAllAsync();
        var ordered = results.OrderBy(r => r.DueDate).ToList();
        return JsonSerializer.Serialize(
            ordered,
            new JsonSerializerOptions { WriteIndented = true }
        );
    }

    /// <summary>Returns stored bill history without a live provider refresh.</summary>
    [McpServerTool(Name = "list_bill_history", ReadOnly = true)]
    [Description(
        "Lists up to 250 recent stored bill observations without contacting bill providers."
    )]
    public async Task<string> ListBillHistoryAsync(int limit = 50) =>
        JsonSerializer.Serialize(await history.ReadAsync(limit));
}
