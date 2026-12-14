using GuardianEye.Lens.Health.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Tests;

/// <summary>Verifies that the in-place rename preserves a saved connection across an upgrade.</summary>
[Collection("db")]
public sealed class HealthConnectionMigrationTests(DbFixture fx)
{
    /// <summary>Exercises both directions of the migration inside a rolled-back scratch database transaction.</summary>
    [DbFact]
    public async Task Upgrade_preserves_an_existing_connection_and_its_secret_reference()
    {
        const string before = "20261211200000_EnableHouseholdRowLevelSecurity";
        const string after = "20261214190000_RenameHealthConnection";
        const string tokenReference = "synthetic-token-reference";
        var person = fx.NewPerson();
        await using var db = fx.Health();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var provider = new Provider
        {
            Id = Guid.NewGuid(),
            HouseholdId = fx.HouseholdId,
            Name = "Synthetic provider " + Guid.NewGuid(),
        };
        var connectionId = Guid.NewGuid();
        db.Providers.Add(provider);
        db.HealthConnections.Add(
            new HealthConnection
            {
                Id = connectionId,
                HouseholdId = fx.HouseholdId,
                SubjectId = person.Id,
                ProviderId = provider.Id,
                FhirBase = "https://migration.example.invalid/r4",
                PatientFhirId = "synthetic-patient",
                RefreshTokenSecretId = tokenReference,
                ClientId = "synthetic-client",
                PublicClient = true,
                ConnectedAt = DateTimeOffset.UtcNow,
            }
        );
        await db.SaveChangesAsync();

        var migrations = db.GetService<IMigrator>();
        const MigrationsSqlGenerationOptions options =
            MigrationsSqlGenerationOptions.NoTransactions;
        await db.Database.ExecuteSqlRawAsync(migrations.GenerateScript(after, before, options));
        var oldReference = await db
            .Database.SqlQuery<string>(
                $"""SELECT "RefreshTokenSecretId" AS "Value" FROM health.epic_connection WHERE "Id" = {connectionId}"""
            )
            .SingleAsync();
        Assert.Equal(tokenReference, oldReference);

        await db.Database.ExecuteSqlRawAsync(migrations.GenerateScript(before, after, options));
        var saved = await db
            .HealthConnections.AsNoTracking()
            .SingleAsync(row => row.Id == connectionId);
        Assert.Equal(tokenReference, saved.RefreshTokenSecretId);
        Assert.Equal("https://migration.example.invalid/r4", saved.FhirBase);
        Assert.Equal("synthetic-client", saved.ClientId);
        Assert.True(saved.PublicClient);
    }
}
