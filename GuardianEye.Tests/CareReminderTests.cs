using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;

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
        Assert.DoesNotContain(
            firstRows,
            x => x.GetProperty("item").GetString() == "Unscheduled synthetic medication"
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

        using (DbFixture.As(owner.Login))
        {
            using var beforeScheduling = JsonDocument.Parse(await tools.GetHealthReminders("me"));
            var unscheduled = Assert.Single(
                beforeScheduling
                    .RootElement.EnumerateArray()
                    .Where(r => r.GetProperty("item").GetString() == "Synthetic medication")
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
            await tools.SetHealthReminderOptIn(reminderId, true, "me");
            using var completed = JsonDocument.Parse(
                await tools.CompleteHealthReminder(reminderId, "me")
            );
            using var dismissed = JsonDocument.Parse(
                await tools.DismissHealthReminder(overdueReminderId, "me")
            );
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
            overdueDueOn.ToString("yyyy-MM-dd"),
            sourceMedication.RootElement.GetProperty("nextDueOn").GetString()
        );
    }

    /// <summary>Allows read grants but prevents a grantee from changing another person's reminders.</summary>
    [DbFact]
    public async Task Read_only_health_grant_cannot_change_reminder_lifecycle()
    {
        var owner = fx.NewPerson("ReminderOwner");
        var viewer = fx.NewPerson("ReminderViewer");
        var resourceId = await AddHealthResource(
            owner.Id,
            "MedicationRequest",
            "Synthetic medication",
            "{\"resourceType\":\"MedicationRequest\",\"id\":\"test-med\",\"nextDueOn\":\"2026-12-30\"}"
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
        Assert.Equal("2026-12-30", source.RootElement.GetProperty("nextDueOn").GetString());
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
