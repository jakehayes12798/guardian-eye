using System.Text.Json;
using GuardianEye.Core;
using GuardianEye.Gateway;
using GuardianEye.Lens.Health.Tools;
using GuardianEye.Lens.Pets.Tools;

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
    public async Task The_version_tool_lists_every_component_and_the_runtime()
    {
        var tools = new VersionTools([
            new("gateway", "v2026.12.08"),
            new("pets", "v2026.12.08-3-g1a2b3c4"),
            new("health", "v2026.12.08"),
            new("finance", "v2026.12.08"),
            new("media", "v2026.12.08"),
        ]);
        using var doc = JsonDocument.Parse(await tools.GetVersion());
        var components = doc
            .RootElement.GetProperty("components")
            .EnumerateArray()
            .ToDictionary(
                c => c.GetProperty("component").GetString()!,
                c => c.GetProperty("version").GetString()
            );
        Assert.Equal("v2026.12.08", components["gateway"]);
        Assert.Equal("v2026.12.08-3-g1a2b3c4", components["pets"]);
        Assert.Contains("health", components.Keys);
        Assert.Contains("finance", components.Keys);
        Assert.Contains("media", components.Keys);
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("runtime").GetString()));
    }

    /// <summary>The version tool description must name every Lens it can report.</summary>
    [Fact]
    public void The_version_tool_description_includes_finance_and_optional_media()
    {
        var description = typeof(VersionTools)
            .GetMethod(nameof(VersionTools.GetVersion))!
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;

        Assert.Contains("finance", description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("media", description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("when enabled", description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Pet-scoped tools identify their data subject and stay distinct from person Health records.</summary>
    [Fact]
    public void Pet_measurement_and_condition_tool_descriptions_are_explicitly_pet_scoped()
    {
        var measurement = ToolDescription(
            typeof(PetsTools),
            nameof(PetsTools.GetMeasurementHistory)
        );
        var condition = ToolDescription(typeof(PetsTools), nameof(PetsTools.RecordCondition));
        var upcoming = ToolDescription(typeof(PetsTools), nameof(PetsTools.GetUpcomingDue));

        Assert.Contains("Pets-only", measurement);
        Assert.Contains("person's Health Lens", measurement);
        Assert.Contains("Pets-only", condition);
        Assert.Contains("person's Health Lens", condition);
        Assert.Contains("Pets-only", upcoming);
        Assert.Contains("people", upcoming);
    }

    /// <summary>Pet-source documents and person-linked health documents remain clearly distinct.</summary>
    [Fact]
    public void Document_tool_descriptions_name_their_distinct_subject_scope()
    {
        var petDocuments = ToolDescription(typeof(PetsTools), nameof(PetsTools.ListDocuments));
        var healthDocuments = ToolDescription(
            typeof(HealthTools),
            nameof(HealthTools.ListHealthDocuments)
        );

        Assert.Contains("Pets-only", petDocuments);
        Assert.Contains("list_health_documents", petDocuments);
        Assert.Contains("person-linked clinical documents", healthDocuments);
        Assert.Contains("list_documents", healthDocuments);
    }

    private static string ToolDescription(Type toolType, string methodName) =>
        toolType
            .GetMethod(methodName)!
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;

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
        Assert.True(GatewayPolicy.Allows("read", "list_liabilities"));
        Assert.True(GatewayPolicy.Allows("read", "get_liability_history"));
        Assert.False(GatewayPolicy.Allows("read", "resolve_liability_match"));
        Assert.True(GatewayPolicy.Allows("write", "resolve_liability_match"));
        Assert.True(GatewayPolicy.Allows("read", "get_credit_report_data"));
        Assert.True(GatewayPolicy.Allows("read", "search_credit_report_data"));
        Assert.False(GatewayPolicy.Allows("read", "start_credit_report_import"));
        Assert.False(GatewayPolicy.Allows("read", "delete_credit_report"));
        Assert.True(GatewayPolicy.Allows("write", "start_credit_report_import"));
        Assert.True(GatewayPolicy.Allows("write", "delete_credit_report"));
    }
}
