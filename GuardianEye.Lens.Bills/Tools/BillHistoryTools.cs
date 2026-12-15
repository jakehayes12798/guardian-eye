using System.ComponentModel;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Lens.Bills.Services;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Bills.Tools;

/// <summary>Exposes local database-only bill history.</summary>
[McpServerToolType]
public sealed class BillHistoryTools(BillHistory history)
{
    /// <summary>Returns stored bill history without a live provider refresh.</summary>
    [McpServerTool(Name = "list_bill_history", ReadOnly = true)]
    [Description(
        "Lists up to 250 recent stored bill observations without contacting bill providers."
    )]
    public Task<string> ListBillHistoryAsync(int limit = 50) =>
        ToolErrors.RunAsync("list_bill_history", async () =>
            JsonSerializer.Serialize(await history.ReadAsync(limit))
        );
}
