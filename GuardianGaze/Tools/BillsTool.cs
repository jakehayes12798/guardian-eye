using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;

namespace GuardianGaze.Tools;

[McpServerToolType]
public class BillsTool(Services.GuardianGaze orchestrator)
{
    [McpServerTool, Description("Runs every configured Guardian Gaze bill scraper and returns a consolidated, JSON-encoded list of bills: name, amount due, due date, payment URL, and success/error status for each.")]
    public async Task<string> GetAllBillsAsync()
    {
        var results = await orchestrator.RunAllAsync();
        var ordered = results.OrderBy(r => r.DueDate).ToList();
        return JsonSerializer.Serialize(ordered, new JsonSerializerOptions { WriteIndented = true });
    }
}
