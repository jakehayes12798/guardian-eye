using System.ComponentModel;
using GuardianEye.Data;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Pets.Tools;

/// <summary>Lifecycle operations for reminders surfaced by the Pets Lens.</summary>
public partial class PetsTools
{
    [
        McpServerTool(Name = "set_pet_care_reminder_opt_in"),
        Description(
            "Opts in or out of reminders for a scheduled pet care item. Use the reminder id returned by get_upcoming_due."
        )
    ]
    /// <summary>Sets the opt-in preference for a pet care reminder.</summary>
    /// <param name="id">The reminder id returned by <c>get_upcoming_due</c>.</param>
    /// <param name="optedIn">Whether the caller opts in.</param>
    /// <returns>The updated preference.</returns>
    public async Task<string> SetPetCareReminderOptIn(
        [Description("Reminder id returned by get_upcoming_due")] string id,
        bool optedIn
    )
    {
        var row = await reminders.SetOptInAsync(Domain, ParseId(id), optedIn);
        return Ser(new { row.Id, row.OptedIn });
    }

    [
        McpServerTool(Name = "complete_pet_care_reminder"),
        Description(
            "Marks a pet care reminder completed without changing its vaccination or medication record."
        )
    ]
    /// <summary>Marks a pet care reminder completed.</summary>
    /// <param name="id">The reminder id returned by <c>get_upcoming_due</c>.</param>
    /// <returns>The updated reminder.</returns>
    public async Task<string> CompletePetCareReminder(
        [Description("Reminder id returned by get_upcoming_due")] string id
    ) => Ser(await reminders.SetStatusAsync(Domain, ParseId(id), CareReminder.Completed));

    [
        McpServerTool(Name = "dismiss_pet_care_reminder"),
        Description(
            "Dismisses a pet care reminder without changing its vaccination or medication record."
        )
    ]
    /// <summary>Dismisses a pet care reminder.</summary>
    /// <param name="id">The reminder id returned by <c>get_upcoming_due</c>.</param>
    /// <returns>The updated reminder.</returns>
    public async Task<string> DismissPetCareReminder(
        [Description("Reminder id returned by get_upcoming_due")] string id
    ) => Ser(await reminders.SetStatusAsync(Domain, ParseId(id), CareReminder.Dismissed));

    private static Guid ParseId(string id) =>
        Guid.TryParse(id, out var parsed)
            ? parsed
            : throw new ArgumentException(
                $"'{id}' is not a reminder id. Copy the id returned by get_upcoming_due and retry.",
                nameof(id)
            );
}
