using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Health.Tools;

/// <summary>Health Lens adapter for the shared care reminder lifecycle.</summary>
public partial class HealthTools
{
    private const string ReminderDomain = "health";

    /// <summary>Lists scheduled Health Lens vaccine and medication reminders for an accessible person.</summary>
    /// <param name="person">A person name or <c>me</c>.</param>
    /// <param name="days">How far ahead to include scheduled reminders, from 0 to 3650 days.</param>
    /// <returns>Upcoming and overdue reminders with lifecycle and opt-in status.</returns>
    [
        McpServerTool(Name = "get_health_reminders", ReadOnly = true),
        Description(
            "Lists upcoming and overdue vaccine and medication reminders for a person the caller may access. Uses only an explicit due date stored on the FHIR resource or set with set_health_reminder_due_date. Completed and dismissed reminders remain visible with their status."
        )
    ]
    public Task<string> GetHealthReminders(string? person = null, int days = 365) =>
        ToolErrors.RunAsync("get_health_reminders", async () =>
        {
            CareReminderService.ValidateLookAheadDays(days);
            var (subject, caller) = await access.ResolveAsync(person, "get_health_reminders");
            var resources = await ReminderSources(subject);
            var sourceRecordCount = resources.Count;
            var householdId = await access.HouseholdIdAsync();
            foreach (var resource in resources)
            {
                var dueOn = ExplicitDueDate(resource.Resource);
                await ReminderStore.EnsureAsync(ToDueEvent(resource, dueOn, householdId));
            }
            var rows = await ReminderStore.ListAsync(ReminderDomain, [subject.Id]);
            var currentEventKeys = resources.Select(EventKey).ToHashSet(StringComparer.Ordinal);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var horizon = today.AddDays(days);
            var visible = rows.Where(r =>
                    currentEventKeys.Contains(r.EventKey) && r.DueOn is { } due && due <= horizon
                )
                .ToList();
            await access.LogReadAsync(
                caller,
                subject.Id,
                "get_health_reminders",
                sourceRecordCount
            );
            return Ser(
                visible.Select(r => new
                {
                    id = r.Id,
                    person = subject.Name,
                    item = r.ItemDisplay,
                    kind = r.ItemKind,
                    dueOn = r.DueOn,
                    status = r.DisplayStatus(today),
                    r.OptedIn,
                })
            );
        });

    private async Task<List<HealthResource>> ReminderSources(AccessibleSubject subject)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var resources = await db
            .Resources.AsNoTracking()
            .Where(r => r.SubjectId == subject.Id && r.IsCurrent)
            .ToListAsync();
        resources = resources
            .Where(r => Allowed(subject.Reach, r.Sensitivity) && IsDueItem(r.ResourceType))
            .ToList();
        return resources;
    }

    /// <summary>Counts already opted-in personal reminders without creating or updating reminder records.</summary>
    public async Task<int> CountPersonalRemindersDue(Guid expectedPerson, DateOnly today)
    {
        var (subject, caller) = await access.ResolveAsync("me", "get_health_reminders");
        if (subject.Id != expectedPerson)
            throw new UnauthorizedAccessException(
                "The linked Health identity changed. Sign in again before checking reminders."
            );
        var sources = await ReminderSources(subject);
        var current = sources.ToDictionary(EventKey, StringComparer.Ordinal);
        var reminders = await ReminderStore.ListAsync(ReminderDomain, [subject.Id]);
        var count = reminders.Count(r =>
            r.OptedIn
            && r.Status == CareReminder.Active
            && current.TryGetValue(r.EventKey, out var source)
            && r.DueOn is { } due
            && due <= today
            && (r.DueDateIsManual || ExplicitDueDate(source.Resource) == due)
        );
        await access.LogReadAsync(caller, subject.Id, "run_mobile_monitor", sources.Count);
        return count;
    }

    /// <summary>Sets an explicit due date for a vaccine or medication source record.</summary>
    /// <param name="sourceResourceId">The Health Lens record id returned by <c>search_health_records</c>.</param>
    /// <param name="dueOn">The date the item is due, in yyyy-MM-dd format.</param>
    /// <param name="person">A person name or <c>me</c>.</param>
    /// <returns>The reminder id and due date.</returns>
    [
        McpServerTool(Name = "set_health_reminder_due_date"),
        Description(
            "Sets a date for a vaccine or medication reminder when the source record has no explicit due date. This changes reminder scheduling only, not the imported health record."
        )
    ]
    public Task<string> SetHealthReminderDueDate(
        [Description("Record id returned by search_health_records")] string sourceResourceId,
        [Description("Due date in yyyy-MM-dd format")] string dueOn,
        string? person = null
    ) => ToolErrors.RunAsync("set_health_reminder_due_date", async () =>
        {
            var (subject, caller, resource) = await FindDueResourceAsync(
                sourceResourceId,
                person,
                "set_health_reminder_due_date"
            );
            await RequireManageAsync(subject, caller);
            if (
                !DateOnly.TryParseExact(
                    dueOn,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date
                )
            )
                throw new ArgumentException(
                    $"'{dueOn}' is not a due date in yyyy-MM-dd format. Provide a complete calendar date and retry.",
                    nameof(dueOn)
                );
            var row = await ReminderStore.EnsureAsync(
                ToDueEvent(resource, date, resource.HouseholdId)
            );
            row = await ReminderStore.SetDueDateAsync(ReminderDomain, row.Id, date);
            return Ser(
                new
                {
                    id = row.Id,
                    dueOn = row.DueOn,
                    item = row.ItemDisplay,
                }
            );
        });

    /// <summary>Opts in or out of a Health Lens reminder.</summary>
    /// <param name="id">The reminder id returned by <c>get_health_reminders</c>.</param>
    /// <param name="optedIn">Whether to enable the reminder.</param>
    /// <param name="person">A person name or <c>me</c>.</param>
    /// <returns>The updated reminder preference.</returns>
    [
        McpServerTool(Name = "set_health_reminder_opt_in"),
        Description(
            "Opts in or out of a scheduled Health Lens reminder. Only the person or their active guardian may change the setting."
        )
    ]
    public Task<string> SetHealthReminderOptIn(
        [Description("Reminder id returned by get_health_reminders")] string id,
        bool optedIn,
        string? person = null
    ) => ToolErrors.RunAsync("set_health_reminder_opt_in", async () =>
        {
            var (subject, caller) = await ResolveReminderAsync(
                id,
                person,
                "set_health_reminder_opt_in"
            );
            await RequireManageAsync(subject, caller);
            var row = await ReminderStore.SetOptInAsync(
                ReminderDomain,
                ParseGuid(id, "reminder"),
                optedIn
            );
            return Ser(new { row.Id, row.OptedIn });
        });

    /// <summary>Marks a Health Lens reminder completed without editing the source record.</summary>
    /// <param name="id">The reminder id returned by <c>get_health_reminders</c>.</param>
    /// <param name="person">A person name or <c>me</c>.</param>
    /// <returns>The updated lifecycle state.</returns>
    [
        McpServerTool(Name = "complete_health_reminder"),
        Description(
            "Marks a Health Lens reminder completed without changing the imported health record. Only the person or their active guardian may make this change."
        )
    ]
    public Task<string> CompleteHealthReminder(string id, string? person = null) =>
        ToolErrors.RunAsync("complete_health_reminder", async () =>
        {
            var (subject, caller) = await ResolveReminderAsync(
                id,
                person,
                "complete_health_reminder"
            );
            await RequireManageAsync(subject, caller);
            return Ser(
                await ReminderStore.SetStatusAsync(
                    ReminderDomain,
                    ParseGuid(id, "reminder"),
                    CareReminder.Completed
                )
            );
        });

    /// <summary>Dismisses a Health Lens reminder without editing the source record.</summary>
    /// <param name="id">The reminder id returned by <c>get_health_reminders</c>.</param>
    /// <param name="person">A person name or <c>me</c>.</param>
    /// <returns>The updated lifecycle state.</returns>
    [
        McpServerTool(Name = "dismiss_health_reminder"),
        Description(
            "Dismisses a Health Lens reminder without changing the imported health record. Only the person or their active guardian may make this change."
        )
    ]
    public Task<string> DismissHealthReminder(string id, string? person = null) =>
        ToolErrors.RunAsync("dismiss_health_reminder", async () =>
        {
            var (subject, caller) = await ResolveReminderAsync(
                id,
                person,
                "dismiss_health_reminder"
            );
            await RequireManageAsync(subject, caller);
            return Ser(
                await ReminderStore.SetStatusAsync(
                    ReminderDomain,
                    ParseGuid(id, "reminder"),
                    CareReminder.Dismissed
                )
            );
        });

    private CareReminderService ReminderStore =>
        reminders
        ?? throw new InvalidOperationException(
            "The shared care reminder service is not registered. Register it with AddHealthLens and retry."
        );

    private async Task<(
        AccessibleSubject Subject,
        Caller Caller,
        HealthResource Resource
    )> FindDueResourceAsync(string rawId, string? person, string tool)
    {
        var (subject, caller) = await access.ResolveAsync(person, tool);
        var id = ParseGuid(rawId, "health record");
        await using var db = await dbFactory.CreateDbContextAsync();
        var resource = await db
            .Resources.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id && r.SubjectId == subject.Id && r.IsCurrent);
        if (
            resource is null
            || !Allowed(subject.Reach, resource.Sensitivity)
            || !IsDueItem(resource.ResourceType)
        )
            throw new ToolException(
                "No accessible vaccine or medication record has that id. Use search_health_records to find an eligible record."
            );
        await access.LogReadAsync(caller, subject.Id, tool, 1);
        return (subject, caller, resource);
    }

    private async Task<(AccessibleSubject Subject, Caller Caller)> ResolveReminderAsync(
        string rawId,
        string? person,
        string tool
    )
    {
        var (subject, caller) = await access.ResolveAsync(person, tool);
        var id = ParseGuid(rawId, "reminder");
        CareReminder row;
        try
        {
            row = await ReminderStore.GetAsync(ReminderDomain, id);
        }
        catch (ToolException)
        {
            await access.LogAsync(caller, subject.Id, tool, "denied", 0);
            throw new ToolException(
                "No Health Lens reminder that you may change has that id. Refresh the reminder list and use its current id."
            );
        }
        if (row.SubjectId != subject.Id || !await CanManageAsync(caller, subject))
        {
            await access.LogAsync(caller, subject.Id, tool, "denied", 0);
            throw new UnauthorizedAccessException(
                "Only the person or their active guardian can change this reminder."
            );
        }
        await access.LogReadAsync(caller, subject.Id, tool, 1);
        return (subject, caller);
    }

    private async Task RequireManageAsync(AccessibleSubject subject, Caller caller)
    {
        if (!await CanManageAsync(caller, subject))
        {
            await access.LogAsync(caller, subject.Id, "manage_health_reminder", "denied", 0);
            throw new UnauthorizedAccessException(
                "Only the person or their active guardian can change this reminder."
            );
        }
    }

    private async Task<bool> CanManageAsync(Caller caller, AccessibleSubject subject)
    {
        if (caller.PersonId is not { } personId)
            return false;
        await using var core = await coreFactory.CreateDbContextAsync();
        return await AccessService.CanManageAsync(core, personId, subject.Id);
    }

    private static Guid ParseGuid(string value, string kind) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new ArgumentException(
                $"'{value}' is not a {kind} id. Copy an id returned by the Health Lens and retry.",
                nameof(value)
            );

    private static bool IsDueItem(string resourceType) =>
        resourceType is "Immunization" or "MedicationRequest" or "MedicationStatement";

    private static CareDueEvent ToDueEvent(
        HealthResource resource,
        DateOnly? dueOn,
        Guid householdId
    ) =>
        new(
            householdId,
            resource.SubjectId,
            ReminderDomain,
            EventKey(resource),
            resource.ResourceType == "Immunization" ? "vaccination" : "medication",
            string.IsNullOrWhiteSpace(resource.Display) ? resource.ResourceType : resource.Display,
            dueOn
        );

    private static string EventKey(HealthResource resource) =>
        resource.ProviderId is { } providerId
            ? ProviderIdentities.ReminderKeyPrefix(resource.SubjectId, providerId)
                + $"{resource.ResourceType}:{resource.FhirId}"
            : $"health-resource:{resource.SubjectId:N}:{resource.SourceDocumentId?.ToString("N") ?? "local"}:{resource.ResourceType}:{resource.FhirId}";

    private static DateOnly? ExplicitDueDate(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        foreach (var name in new[] { "dueDate", "nextDueOn", "nextDoseDate" })
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                if (ParseExplicitDate(value.GetString()) is { } parsed)
                    return parsed;
            }
        if (
            root.TryGetProperty("extension", out var extensions)
            && extensions.ValueKind == JsonValueKind.Array
        )
            foreach (var extension in extensions.EnumerateArray())
            {
                if (!extension.TryGetProperty("url", out var urlValue))
                    continue;
                var url = urlValue.GetString() ?? "";
                var key = url[(url.LastIndexOf('/') + 1)..]
                    .Replace("_", "-", StringComparison.Ordinal)
                    .ToLowerInvariant();
                if (key is not ("due-date" or "next-due-on" or "next-dose-date"))
                    continue;
                foreach (var valueName in new[] { "valueDate", "valueDateTime" })
                    if (
                        extension.TryGetProperty(valueName, out var value)
                        && value.ValueKind == JsonValueKind.String
                    )
                    {
                        if (ParseExplicitDate(value.GetString()) is { } parsed)
                            return parsed;
                    }
            }
        return null;
    }

    private static DateOnly? ParseExplicitDate(string? value)
    {
        if (value is null)
            return null;
        var dateText = value.Length > 10 && value[10] == 'T' ? value[..10] : value;
        return DateOnly.TryParseExact(
            dateText,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var date
        )
            ? date
            : null;
    }
}
