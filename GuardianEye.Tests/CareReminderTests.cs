using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace GuardianEye.Tests;

/// <summary>Database coverage for the shared pet and health reminder lifecycle.</summary>
[Collection("db")]
public sealed class CareReminderTests(DbFixture fx)
{
    /// <summary>Schedules only pet records with due dates and keeps repeated reads idempotent.</summary>
    [DbFact]
    public async Task Pet_reminders_include_due_vaccines_and_medications_once()
    {
        var name = $"ReminderPet-{Guid.NewGuid():N}";
        var tools = fx.Get<GuardianEye.Lens.Pets.Tools.PetsTools>();
        await tools.AddPet(name, "Cat");
        await using (var db = fx.Pets())
        {
            var pet = await db
                .Pets.Include(p => p.Subject)
                .FirstAsync(p => p.Subject!.DisplayName == name);
            db.Vaccinations.Add(
                new Vaccination
                {
                    PetId = pet.SubjectId,
                    Vaccine = "Synthetic vaccine",
                    AdministeredOn = DateOnly.FromDateTime(DateTime.Today.AddMonths(-1)),
                    NextDueOn = DateOnly.FromDateTime(DateTime.Today.AddDays(2)),
                }
            );
            db.Medications.Add(
                new Medication
                {
                    PetId = pet.SubjectId,
                    Name = "Synthetic medication",
                    NextDueOn = DateOnly.FromDateTime(DateTime.Today.AddDays(-1)),
                }
            );
            db.Medications.Add(
                new Medication { PetId = pet.SubjectId, Name = "Unscheduled synthetic medication" }
            );
            await db.SaveChangesAsync();
        }

        using var first = JsonDocument.Parse(await tools.GetUpcomingDue());
        using var second = JsonDocument.Parse(await tools.GetUpcomingDue());
        var firstRows = first
            .RootElement.EnumerateArray()
            .Where(x => x.GetProperty("pet").GetString() == name)
            .ToArray();
        var secondRows = second
            .RootElement.EnumerateArray()
            .Where(x => x.GetProperty("pet").GetString() == name)
            .ToArray();
        Assert.Equal(2, firstRows.Length);
        Assert.Equal(
            firstRows.Select(x => x.GetProperty("id").GetGuid()).Order(),
            secondRows.Select(x => x.GetProperty("id").GetGuid()).Order()
        );
        Assert.DoesNotContain(firstRows, x =>
            x.GetProperty("item").GetString() == "Unscheduled synthetic medication"
        );
        Assert.Contains(firstRows, x => x.GetProperty("status").GetString() == "overdue");
        Assert.Contains(firstRows, x => x.GetProperty("status").GetString() == "upcoming");
    }

    /// <summary>Keeps opt-in, completion, dismissal, and medical source facts separate.</summary>
    [DbFact]
    public async Task Pet_reminder_lifecycle_does_not_change_medical_records()
    {
        var name = $"LifecyclePet-{Guid.NewGuid():N}";
        var tools = fx.Get<GuardianEye.Lens.Pets.Tools.PetsTools>();
        await tools.AddPet(name, "Dog");
        var due = DateOnly.FromDateTime(DateTime.Today.AddDays(4));
        var medicationId = JsonDocument
            .Parse(
                await tools.RecordMedication(
                    name,
                    "Synthetic course",
                    nextDueOn: due.ToString("yyyy-MM-dd")
                )
            )
            .RootElement.GetProperty("Id")
            .GetGuid();
        var vaccinationId = JsonDocument
            .Parse(
                await tools.RecordVaccination(
                    name,
                    "Synthetic vaccine",
                    DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd"),
                    due.ToString("yyyy-MM-dd")
                )
            )
            .RootElement.GetProperty("Id")
            .GetGuid();

        using var list = JsonDocument.Parse(await tools.GetUpcomingDue());
        var reminders = list
            .RootElement.EnumerateArray()
            .Where(x => x.GetProperty("pet").GetString() == name)
            .ToArray();
        var medicationReminder = reminders.Single(x =>
            x.GetProperty("kind").GetString() == "medication"
        );
        var vaccineReminder = reminders.Single(x =>
            x.GetProperty("kind").GetString() == "vaccination"
        );
        var medicationReminderId = medicationReminder.GetProperty("id").GetGuid().ToString();
        var vaccineReminderId = vaccineReminder.GetProperty("id").GetGuid().ToString();

        await tools.SetPetCareReminderOptIn(medicationReminderId, true);
        using var completed = JsonDocument.Parse(
            await tools.CompletePetCareReminder(medicationReminderId)
        );
        using var dismissed = JsonDocument.Parse(
            await tools.DismissPetCareReminder(vaccineReminderId)
        );
        Assert.Equal(
            CareReminder.Completed,
            completed.RootElement.GetProperty("Status").GetString()
        );
        Assert.Equal(
            CareReminder.Dismissed,
            dismissed.RootElement.GetProperty("Status").GetString()
        );

        await using var db = fx.Pets();
        Assert.Equal(due, (await db.Medications.SingleAsync(x => x.Id == medicationId)).NextDueOn);
        Assert.Equal(
            due,
            (await db.Vaccinations.SingleAsync(x => x.Id == vaccinationId)).NextDueOn
        );
    }

    /// <summary>Allows a person to set a missing health due date and keeps the result under the shared lifecycle.</summary>
    [DbFact]
    public async Task Health_reminders_accept_explicit_due_dates_without_editing_the_source_resource()
    {
        var owner = fx.NewPerson("ReminderOwner");
        var resourceId = await AddHealthResource(
            owner.Id,
            "Immunization",
            "Synthetic vaccine",
            "{\"resourceType\":\"Immunization\",\"id\":\"test-vaccine\"}"
        );
        var overdueDueOn = DateOnly.FromDateTime(DateTime.Today.AddDays(-5));
        var overdueResource =
            $$"""{"resourceType":"MedicationRequest","id":"test-med","nextDueOn":"{{overdueDueOn:yyyy-MM-dd}}"}""";
        var overdueId = await AddHealthResource(
            owner.Id,
            "MedicationRequest",
            "Synthetic medication",
            overdueResource
        );
        var longDisplay = new string('L', 350);
        var longLabelDueOn = DateOnly.FromDateTime(DateTime.Today.AddDays(10));
        await AddHealthResource(
            owner.Id,
            "Immunization",
            longDisplay,
            $$"""{"resourceType":"Immunization","id":"long-label-vaccine","dueDate":"{{longLabelDueOn:yyyy-MM-dd}}"}"""
        );
        var tools = fx.Get<GuardianEye.Lens.Health.Tools.HealthTools>();
        var due = DateOnly.FromDateTime(DateTime.Today.AddDays(5));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        using (DbFixture.As(owner.Login))
        {
            using var beforeScheduling = JsonDocument.Parse(await tools.GetHealthReminders("me"));
            var unscheduled = Assert.Single(beforeScheduling.RootElement.EnumerateArray(), r =>
                r.GetProperty("item").GetString() == "Synthetic medication"
            );
            Assert.Equal("Synthetic medication", unscheduled.GetProperty("item").GetString());
            Assert.Equal("overdue", unscheduled.GetProperty("status").GetString());
            await tools.SetHealthReminderDueDate(
                resourceId.ToString(),
                due.ToString("yyyy-MM-dd"),
                "me"
            );
            using var list = JsonDocument.Parse(await tools.GetHealthReminders("me"));
            using var repeated = JsonDocument.Parse(await tools.GetHealthReminders("me"));
            var reminderRows = list.RootElement.EnumerateArray().ToArray();
            Assert.Equal(3, reminderRows.Length);
            Assert.Contains(reminderRows, r => r.GetProperty("item").GetString() == longDisplay);
            var reminder = reminderRows.Single(r =>
                r.GetProperty("item").GetString() == "Synthetic vaccine"
            );
            Assert.Equal("upcoming", reminder.GetProperty("status").GetString());
            Assert.False(reminder.GetProperty("optedIn").GetBoolean());
            var overdue = reminderRows.Single(r =>
                r.GetProperty("item").GetString() == "Synthetic medication"
            );
            Assert.Equal("overdue", overdue.GetProperty("status").GetString());
            Assert.Equal(
                reminderRows.Select(r => r.GetProperty("id").GetGuid()).Order(),
                repeated
                    .RootElement.EnumerateArray()
                    .Select(r => r.GetProperty("id").GetGuid())
                    .Order()
            );
            var reminderId = reminder.GetProperty("id").GetGuid().ToString();
            var overdueReminderId = overdue.GetProperty("id").GetGuid().ToString();
            Assert.Equal(0, await tools.CountPersonalRemindersDue(owner.Id, today));
            await tools.SetHealthReminderOptIn(overdueReminderId, true, "me");
            await tools.SetHealthReminderOptIn(reminderId, true, "me");
            Assert.Equal(1, await tools.CountPersonalRemindersDue(owner.Id, today));
            Assert.Equal(2, await tools.CountPersonalRemindersDue(owner.Id, due));
            await using (var health = fx.Health())
            {
                var source = await health.Resources.SingleAsync(row => row.Id == overdueId);
                source.Resource = JsonSerializer.Serialize(
                    new
                    {
                        resourceType = "MedicationRequest",
                        id = "test-med",
                        nextDueOn = today.ToString("yyyy-MM-dd"),
                    }
                );
                await health.SaveChangesAsync();
            }
            Assert.Equal(0, await tools.CountPersonalRemindersDue(owner.Id, today));
            await using (var core = fx.Core())
            {
                var reminderRow = await core.CareReminders.SingleAsync(row =>
                    row.Id == Guid.Parse(overdueReminderId)
                );
                Assert.True(reminderRow.OptedIn);
                Assert.Equal(overdueDueOn, reminderRow.DueOn);
            }
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.CountPersonalRemindersDue(Guid.NewGuid(), today)
            );
            using var completed = JsonDocument.Parse(
                await tools.CompleteHealthReminder(reminderId, "me")
            );
            using var dismissed = JsonDocument.Parse(
                await tools.DismissHealthReminder(overdueReminderId, "me")
            );
            Assert.Equal(0, await tools.CountPersonalRemindersDue(owner.Id, due));
            Assert.Equal(
                CareReminder.Completed,
                completed.RootElement.GetProperty("status").GetString()
            );
            Assert.Equal(
                CareReminder.Dismissed,
                dismissed.RootElement.GetProperty("status").GetString()
            );
        }

        await using var db = fx.Health();
        using var sourceVaccine = JsonDocument.Parse(
            (await db.Resources.SingleAsync(x => x.Id == resourceId)).Resource
        );
        using var sourceMedication = JsonDocument.Parse(
            (await db.Resources.SingleAsync(x => x.Id == overdueId)).Resource
        );
        Assert.Equal("test-vaccine", sourceVaccine.RootElement.GetProperty("id").GetString());
        Assert.False(sourceVaccine.RootElement.TryGetProperty("dueDate", out _));
        Assert.Equal("test-med", sourceMedication.RootElement.GetProperty("id").GetString());
        Assert.Equal(
            today.ToString("yyyy-MM-dd"),
            sourceMedication.RootElement.GetProperty("nextDueOn").GetString()
        );
    }

    /// <summary>Allows read grants but prevents a grantee from changing another person's reminders.</summary>
    [DbFact]
    public async Task Read_only_health_grant_cannot_change_reminder_lifecycle()
    {
        var owner = fx.NewPerson("ReminderOwner");
        var viewer = fx.NewPerson("ReminderViewer");
        var sourceDueOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        var resourceId = await AddHealthResource(
            owner.Id,
            "MedicationRequest",
            "Synthetic medication",
            $$"""{"resourceType":"MedicationRequest","id":"test-med","nextDueOn":"{{sourceDueOn:yyyy-MM-dd}}"}"""
        );
        var access = fx.Get<AccessService>();
        using (DbFixture.As(owner.Login))
            await access.CreateGrantAsync(
                await access.GetCallerAsync(),
                owner.Id,
                viewer.Id,
                false,
                null,
                null
            );
        var tools = fx.Get<GuardianEye.Lens.Health.Tools.HealthTools>();

        using (DbFixture.As(owner.Login))
            await tools.GetHealthReminders("me");
        using (DbFixture.As(viewer.Login))
        {
            using var list = JsonDocument.Parse(await tools.GetHealthReminders(owner.Name));
            var id = Assert
                .Single(list.RootElement.EnumerateArray())
                .GetProperty("id")
                .GetGuid()
                .ToString();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.CompleteHealthReminder(id, owner.Name)
            );
        }
        await using var db = fx.Health();
        using var source = JsonDocument.Parse(
            (await db.Resources.SingleAsync(x => x.Id == resourceId)).Resource
        );
        Assert.Equal("test-med", source.RootElement.GetProperty("id").GetString());
        Assert.Equal(
            sourceDueOn.ToString("yyyy-MM-dd"),
            source.RootElement.GetProperty("nextDueOn").GetString()
        );
    }

    /// <summary>Rejects invalid Health reminder arguments without changing stored reminder state.</summary>
    [DbFact]
    public async Task Health_reminder_rejections_name_the_problem_and_preserve_state()
    {
        var owner = fx.NewPerson("ReminderValidation");
        var unscheduledId = await AddHealthResource(
            owner.Id,
            "Immunization",
            "Synthetic unscheduled vaccine",
            "{\"resourceType\":\"Immunization\",\"id\":\"unscheduled-vaccine\"}"
        );
        var scheduledDueOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        await AddHealthResource(
            owner.Id,
            "MedicationRequest",
            "Synthetic scheduled medication",
            $$"""{"resourceType":"MedicationRequest","id":"scheduled-medication","nextDueOn":"{{scheduledDueOn:yyyy-MM-dd}}"}"""
        );
        var tools = fx.Get<GuardianEye.Lens.Health.Tools.HealthTools>();
        using (DbFixture.As(owner.Login))
        {
            var tooSmall = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                tools.GetHealthReminders("me", -1)
            );
            Assert.Contains("between 0 and 3650", tooSmall.Message);
            Assert.Contains("Choose a smaller date window", tooSmall.Message);
            var tooLarge = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                tools.GetHealthReminders("me", 3651)
            );
            Assert.Contains("between 0 and 3650", tooLarge.Message);
            Assert.Contains("Choose a smaller date window", tooLarge.Message);

            var badDueDate = await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.SetHealthReminderDueDate(unscheduledId.ToString(), "2030-13-40", "me")
            );
            Assert.Contains("yyyy-MM-dd", badDueDate.Message);
            Assert.Contains("complete calendar date", badDueDate.Message);
            var badRecordId = await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.SetHealthReminderDueDate("not-a-record-id", "2030-01-02", "me")
            );
            Assert.Contains("health record id", badRecordId.Message);
            Assert.Contains("Copy an id", badRecordId.Message);

            await tools.GetHealthReminders("me");
            var malformedReminderId = await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.SetHealthReminderOptIn("not-a-reminder-id", true, "me")
            );
            Assert.Contains("reminder id", malformedReminderId.Message);
            Assert.Contains("Copy an id", malformedReminderId.Message);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.CompleteHealthReminder("not-a-reminder-id", "me")
            );
            await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.DismissHealthReminder("not-a-reminder-id", "me")
            );

            await using var core = fx.Core();
            var unscheduled = await core.CareReminders.SingleAsync(r =>
                r.SubjectId == owner.Id
                && r.Domain == "health"
                && r.EventKey.EndsWith("Immunization:" + unscheduledId.ToString("N"))
            );
            var noDueDate = await Assert.ThrowsAsync<ToolException>(() =>
                tools.SetHealthReminderOptIn(unscheduled.Id.ToString(), true, "me")
            );
            Assert.Contains("has no scheduled due date", noDueDate.Message);
            Assert.Contains("Set an explicit due date", noDueDate.Message);

            using var listed = JsonDocument.Parse(await tools.GetHealthReminders("me"));
            var scheduled = Assert.Single(listed.RootElement.EnumerateArray(), r =>
                r.GetProperty("item").GetString() == "Synthetic scheduled medication"
            );
            var scheduledReminderId = scheduled.GetProperty("id").GetGuid();
            await tools.CompleteHealthReminder(scheduledReminderId.ToString(), "me");
            var completed = await Assert.ThrowsAsync<ToolException>(() =>
                tools.SetHealthReminderOptIn(scheduledReminderId.ToString(), true, "me")
            );
            Assert.Contains("already completed", completed.Message);
            Assert.Contains("Record a new due event", completed.Message);
        }

        await using var verify = fx.Core();
        var reminders = await verify
            .CareReminders.Where(r => r.SubjectId == owner.Id && r.Domain == "health")
            .ToListAsync();
        var unscheduledAfter = Assert.Single(reminders, r => r.DueOn is null);
        Assert.False(unscheduledAfter.OptedIn);
        Assert.Equal(CareReminder.Active, unscheduledAfter.Status);
        var scheduledAfter = Assert.Single(reminders, r => r.DueOn is not null);
        Assert.False(scheduledAfter.OptedIn);
        Assert.Equal(CareReminder.Completed, scheduledAfter.Status);
    }

    /// <summary>Rejects invalid Pets reminder arguments and exercises shared lifecycle validation.</summary>
    [DbFact]
    public async Task A_health_reminder_id_that_does_not_exist_is_refused_and_audited_as_denied()
    {
        var owner = fx.NewPerson("ReminderUnknownId");
        var tools = fx.Get<GuardianEye.Lens.Health.Tools.HealthTools>();
        using var _ = DbFixture.As(owner.Login);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tools.CompleteHealthReminder(Guid.NewGuid().ToString(), "me")
        );

        Assert.Contains("No Health Lens reminder that you may change has that id", ex.Message);
        Assert.Contains("Refresh the reminder list", ex.Message);
        await using var core = fx.Core();
        Assert.True(
            await core.AccessLog.AnyAsync(l =>
                l.CallerPersonId == owner.Id
                && l.SubjectId == owner.Id
                && l.Tool == "complete_health_reminder"
                && l.Outcome == "denied"
            )
        );
    }

    [DbFact]
    public async Task Pet_and_shared_reminder_rejections_preserve_state()
    {
        var name = $"ReminderValidationPet-{Guid.NewGuid():N}";
        var tools = fx.Get<GuardianEye.Lens.Pets.Tools.PetsTools>();
        await tools.AddPet(name, "Cat");
        var tooSmall = await Assert.ThrowsAsync<McpException>(() => tools.GetUpcomingDue(-1));
        Assert.Contains("between 0 and 3650", tooSmall.Message);
        Assert.Contains("Choose a smaller date window", tooSmall.Message);
        var tooLarge = await Assert.ThrowsAsync<McpException>(() => tools.GetUpcomingDue(3651));
        Assert.Contains("between 0 and 3650", tooLarge.Message);
        Assert.Contains("Choose a smaller date window", tooLarge.Message);

        var malformedId = await Assert.ThrowsAsync<McpException>(() =>
            tools.SetPetCareReminderOptIn("not-a-reminder-id", true)
        );
        Assert.Contains("reminder id", malformedId.Message);
        Assert.Contains("Copy the id", malformedId.Message);
        await Assert.ThrowsAsync<McpException>(() =>
            tools.CompletePetCareReminder("not-a-reminder-id")
        );
        await Assert.ThrowsAsync<McpException>(() =>
            tools.DismissPetCareReminder("not-a-reminder-id")
        );

        var pet = await AddSharedReminderEventAsync(name, "pet-unscheduled", null);
        var reminders = fx.Get<CareReminderService>();
        var unscheduled = await reminders.EnsureAsync(pet);
        var noDueDate = await Assert.ThrowsAsync<ToolException>(() =>
            reminders.SetOptInAsync("pets", unscheduled.Id, true)
        );
        Assert.Contains("has no scheduled due date", noDueDate.Message);
        Assert.Contains("Set an explicit due date", noDueDate.Message);
        var petAdapterNoDueDate = await Assert.ThrowsAsync<McpException>(() =>
            tools.SetPetCareReminderOptIn(unscheduled.Id.ToString(), true)
        );
        Assert.Contains("has no scheduled due date", petAdapterNoDueDate.Message);

        var completedEvent = await AddSharedReminderEventAsync(
            name,
            "pet-completed",
            DateOnly.FromDateTime(DateTime.Today.AddDays(5))
        );
        var completed = await reminders.EnsureAsync(completedEvent);
        await reminders.SetStatusAsync("pets", completed.Id, CareReminder.Completed);
        var cannotReenable = await Assert.ThrowsAsync<ToolException>(() =>
            reminders.SetOptInAsync("pets", completed.Id, true)
        );
        Assert.Contains("already completed", cannotReenable.Message);
        Assert.Contains("Record a new due event", cannotReenable.Message);
        await tools.CompletePetCareReminder(completed.Id.ToString());
        var petAdapterCannotReenable = await Assert.ThrowsAsync<McpException>(() =>
            tools.SetPetCareReminderOptIn(completed.Id.ToString(), true)
        );
        Assert.Contains("already completed", petAdapterCannotReenable.Message);

        var unsupportedStatus = await Assert.ThrowsAsync<ArgumentException>(() =>
            reminders.SetStatusAsync("pets", unscheduled.Id, "pending")
        );
        Assert.Contains("not supported", unsupportedStatus.Message);
        Assert.Contains("Use completed or dismissed", unsupportedStatus.Message);

        await using var db = fx.Core();
        var stored = await db
            .CareReminders.Where(r => r.Id == unscheduled.Id || r.Id == completed.Id)
            .ToListAsync();
        var unscheduledAfter = Assert.Single(stored, r => r.Id == unscheduled.Id);
        Assert.False(unscheduledAfter.OptedIn);
        Assert.Equal(CareReminder.Active, unscheduledAfter.Status);
        var completedAfter = Assert.Single(stored, r => r.Id == completed.Id);
        Assert.False(completedAfter.OptedIn);
        Assert.Equal(CareReminder.Completed, completedAfter.Status);
    }

    /// <summary>Authorized guardian reminder actions create access-log entries for the child's health data.</summary>
    [DbFact]
    public async Task Guardian_reminder_actions_are_logged_as_health_reads()
    {
        var owner = fx.NewPerson("ReminderAuditOwner");
        var guardian = fx.NewPerson("ReminderAuditGuardian");
        await using (var core = fx.Core())
        {
            core.Guardianships.Add(
                new Guardianship
                {
                    HouseholdId = fx.HouseholdId,
                    GuardianId = guardian.Id,
                    ChildId = owner.Id,
                    StartsOn = DateOnly.FromDateTime(DateTime.UtcNow),
                }
            );
            await core.SaveChangesAsync();
        }
        await AddHealthResource(
            owner.Id,
            "MedicationRequest",
            "Synthetic guardian medication",
            $$"""{"resourceType":"MedicationRequest","id":"guardian-medication","nextDueOn":"{{DateOnly.FromDateTime(DateTime.UtcNow.AddDays(20)):yyyy-MM-dd}}"}"""
        );
        await AddHealthResource(
            owner.Id,
            "Immunization",
            "Synthetic guardian vaccination",
            $$"""{"resourceType":"Immunization","id":"guardian-vaccine","dueDate":"{{DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)):yyyy-MM-dd}}"}"""
        );
        var tools = fx.Get<GuardianEye.Lens.Health.Tools.HealthTools>();
        using (DbFixture.As(guardian.Login))
        {
            using var list = JsonDocument.Parse(await tools.GetHealthReminders(owner.Name));
            var reminders = list.RootElement.EnumerateArray().ToArray();
            var medicationId = Assert
                .Single(reminders, r =>
                    r.GetProperty("item").GetString() == "Synthetic guardian medication"
                )
                .GetProperty("id")
                .GetGuid()
                .ToString();
            var vaccineId = Assert
                .Single(reminders, r =>
                    r.GetProperty("item").GetString() == "Synthetic guardian vaccination"
                )
                .GetProperty("id")
                .GetGuid()
                .ToString();
            await tools.CompleteHealthReminder(medicationId, owner.Name);
            await tools.DismissHealthReminder(vaccineId, owner.Name);
        }

        await using var audit = fx.Core();
        var logs = await audit
            .AccessLog.Where(entry =>
                entry.CallerPersonId == guardian.Id
                && entry.SubjectId == owner.Id
                && (
                    entry.Tool == "complete_health_reminder"
                    || entry.Tool == "dismiss_health_reminder"
                )
                && entry.Outcome == "allowed"
            )
            .ToListAsync();
        Assert.Contains(logs, entry => entry.Tool == "complete_health_reminder");
        Assert.Contains(logs, entry => entry.Tool == "dismiss_health_reminder");
    }

    /// <summary>Supports the full provider and FHIR identity in unscheduled Health reminder keys.</summary>
    [DbFact]
    public async Task Long_provider_resource_identity_does_not_break_health_reminder_listing()
    {
        var owner = fx.NewPerson("LongReminderIdentity");
        var fhirId = new string('f', 200);
        var provider = fx.NewHealthProvider("Synthetic long identity provider");
        await using (var health = fx.Health())
        {
            health.Providers.Add(provider);
            health.Resources.Add(
                new HealthResource
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = owner.Id,
                    ProviderId = provider.Id,
                    ResourceType = "MedicationStatement",
                    FhirId = fhirId,
                    Resource = JsonSerializer.Serialize(
                        new { resourceType = "MedicationStatement", id = fhirId }
                    ),
                    Display = "Synthetic long identity medication",
                    ContentHash = Guid.NewGuid().ToString("N"),
                    MappingVersion = "test-v1",
                }
            );
            await health.SaveChangesAsync();
        }

        var tools = fx.Get<GuardianEye.Lens.Health.Tools.HealthTools>();
        using (DbFixture.As(owner.Login))
        {
            using var listed = JsonDocument.Parse(await tools.GetHealthReminders("me"));
            Assert.Empty(listed.RootElement.EnumerateArray());
        }

        await using var core = fx.Core();
        var reminder = await core.CareReminders.SingleAsync(r =>
            r.SubjectId == owner.Id && r.Domain == "health"
        );
        Assert.True(reminder.EventKey.Length > 300);
        Assert.True(reminder.EventKey.Length <= 500);
    }

    private Task<CareDueEvent> AddSharedReminderEventAsync(
        string subjectName,
        string key,
        DateOnly? dueOn
    )
    {
        // The Pets tools create the subject; this helper retrieves its identifier for shared-service validation.
        return AddSharedReminderEventCoreAsync(subjectName, key, dueOn);
    }

    private async Task<CareDueEvent> AddSharedReminderEventCoreAsync(
        string subjectName,
        string key,
        DateOnly? dueOn
    )
    {
        await using var db = fx.Pets();
        var pet = await db
            .Pets.Include(p => p.Subject)
            .SingleAsync(p => p.Subject!.DisplayName == subjectName);
        return new CareDueEvent(
            fx.HouseholdId,
            pet.SubjectId,
            "pets",
            $"validation:{pet.SubjectId:N}:{key}",
            "vaccination",
            "Synthetic reminder validation item",
            dueOn
        );
    }

    private async Task<Guid> AddHealthResource(
        Guid subjectId,
        string type,
        string display,
        string resource
    )
    {
        var id = Guid.NewGuid();
        var hash = Convert
            .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToString())))
            .ToLowerInvariant();
        await using var db = fx.Health();
        var healthResource = new HealthResource
        {
            Id = id,
            HouseholdId = fx.HouseholdId,
            SubjectId = subjectId,
            ResourceType = type,
            FhirId = id.ToString("N"),
            Resource = resource,
            Display = display,
            ContentHash = hash,
            MappingVersion = "test-v1",
        };
        db.Resources.Add(healthResource);
        await db.SaveChangesAsync();
        return healthResource.Id;
    }
}
