using System.Text.Json;
using GuardianEye.Core;
using GuardianEye.Gateway;

namespace GuardianEye.Tests;

/// <summary>The MCP can say which build of each part is running, so a bug report can name it.</summary>
public class VersionTests
{
    [Fact]
    public void An_assembly_reports_a_version_without_build_metadata()
    {
        var version = BuildInfo.VersionOf(typeof(BuildInfo).Assembly);
        Assert.False(string.IsNullOrWhiteSpace(version));
        Assert.DoesNotContain('+', version);
    }

    [Fact]
    public void The_version_tool_lists_every_component_and_the_runtime()
    {
        var tools = new VersionTools([
            new("gateway", "v2026.12.08"),
            new("pets", "v2026.12.08-3-g1a2b3c4"),
        ]);
        using var doc = JsonDocument.Parse(tools.GetVersion());
        var components = doc
            .RootElement.GetProperty("components")
            .EnumerateArray()
            .ToDictionary(
                c => c.GetProperty("component").GetString()!,
                c => c.GetProperty("version").GetString()
            );
        Assert.Equal("v2026.12.08", components["gateway"]);
        Assert.Equal("v2026.12.08-3-g1a2b3c4", components["pets"]);
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("runtime").GetString()));
    }

    [Fact]
    public void The_version_tool_is_available_to_read_and_write_accounts_but_not_to_unknown_ones()
    {
        Assert.True(GatewayPolicy.Allows("read", "get_guardianeye_version"));
        Assert.True(GatewayPolicy.Allows("write", "get_guardianeye_version"));
        Assert.False(GatewayPolicy.Allows(null, "get_guardianeye_version"));
    }

    /// <summary>The pet FHIR export is available only to authenticated read or write accounts.</summary>
    [Fact]
    public void The_pet_FHIR_export_is_available_to_read_and_write_accounts_but_not_to_unknown_ones()
    {
        Assert.True(GatewayPolicy.Allows("read", "export_pet_fhir"));
        Assert.True(GatewayPolicy.Allows("write", "export_pet_fhir"));
        Assert.False(GatewayPolicy.Allows(null, "export_pet_fhir"));
    }

    /// <summary>Health connection status is available only to authenticated read or write accounts.</summary>
    [Fact]
    public void Health_connection_status_is_available_to_read_and_write_accounts_but_not_to_unknown_ones()
    {
        Assert.True(GatewayPolicy.Allows("read", "list_health_providers"));
        Assert.True(GatewayPolicy.Allows("write", "list_health_providers"));
        Assert.False(GatewayPolicy.Allows(null, "list_health_providers"));
    }

    /// <summary>Reminder reads require a read account and lifecycle writes require a write account.</summary>
    [Fact]
    public void Care_reminder_tools_follow_the_gateway_read_and_write_scopes()
    {
        Assert.True(GatewayPolicy.Allows("read", "get_upcoming_due"));
        Assert.True(GatewayPolicy.Allows("read", "get_health_reminders"));
        Assert.False(GatewayPolicy.Allows("read", "complete_pet_care_reminder"));
        Assert.False(GatewayPolicy.Allows("read", "complete_health_reminder"));
        Assert.True(GatewayPolicy.Allows("write", "set_pet_care_reminder_opt_in"));
        Assert.True(GatewayPolicy.Allows("write", "dismiss_pet_care_reminder"));
        Assert.True(GatewayPolicy.Allows("write", "set_health_reminder_due_date"));
        Assert.True(GatewayPolicy.Allows("write", "set_health_reminder_opt_in"));
        Assert.True(GatewayPolicy.Allows("write", "complete_health_reminder"));
        Assert.True(GatewayPolicy.Allows("write", "dismiss_health_reminder"));
    }

    [Fact]
    public void Credit_report_tools_follow_the_gateway_read_and_write_scopes()
    {
        Assert.True(GatewayPolicy.Allows("read", "list_credit_reports"));
        Assert.True(GatewayPolicy.Allows("read", "get_credit_report_data"));
        Assert.True(GatewayPolicy.Allows("read", "search_credit_report_data"));
        Assert.False(GatewayPolicy.Allows("read", "start_credit_report_import"));
        Assert.False(GatewayPolicy.Allows("read", "delete_credit_report"));
        Assert.True(GatewayPolicy.Allows("write", "start_credit_report_import"));
        Assert.True(GatewayPolicy.Allows("write", "delete_credit_report"));
    }
}
