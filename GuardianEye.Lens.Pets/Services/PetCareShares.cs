using System.Security.Cryptography;
using System.Text;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>A newly created pet care share. The credential is available only at creation.</summary>
/// <param name="ShareId">The non-secret identifier used for revocation.</param>
/// <param name="Credential">The recipient's read-only credential.</param>
/// <param name="ExpiresAt">When the credential stops working.</param>
public sealed record NewPetCareShare(Guid ShareId, string Credential, DateTimeOffset ExpiresAt);

/// <summary>The vaccine fields that a recipient can read.</summary>
/// <param name="Vaccine">Recorded vaccine name.</param>
/// <param name="AdministeredOn">When it was given.</param>
/// <param name="NextDueOn">Recorded due date if available.</param>
public sealed record SharedVaccination(
    string Vaccine,
    DateOnly AdministeredOn,
    DateOnly? NextDueOn
);

/// <summary>The medication fields that a recipient can read.</summary>
/// <param name="Name">Medication name.</param>
/// <param name="Dose">Recorded dose.</param>
/// <param name="Route">Recorded route.</param>
/// <param name="Frequency">Recorded schedule.</param>
/// <param name="NextDueOn">Recorded renewal date if available.</param>
public sealed record SharedMedication(
    string Name,
    string? Dose,
    string? Route,
    string? Frequency,
    DateOnly? NextDueOn
);

/// <summary>Care information for one selected pet.</summary>
/// <param name="Name">The pet's display name.</param>
/// <param name="Vaccinations">Vaccines recorded for the pet.</param>
/// <param name="Medications">Medications currently recorded for the pet.</param>
public sealed record SharedPetCare(
    string Name,
    List<SharedVaccination> Vaccinations,
    List<SharedMedication> Medications
);

/// <summary>Read-only care information and the recipient's access deadline.</summary>
/// <param name="ExpiresAt">When the share stops working.</param>
/// <param name="Pets">The selected pets and their allowed care fields.</param>
public sealed record PetCareSummary(DateTimeOffset ExpiresAt, List<SharedPetCare> Pets);

/// <summary>Manages bounded, household-scoped pet care shares.</summary>
/// <param name="petsFactory">The Pets Lens context factory.</param>
/// <param name="coreFactory">The core context factory for resolving the signed-in owner.</param>
/// <param name="clock">The clock used to enforce share lifetime.</param>
public sealed class PetCareShares(
    IDbContextFactory<PetsDbContext> petsFactory,
    IDbContextFactory<CoreDbContext> coreFactory,
    TimeProvider clock
)
{
    private const string AuditKind = "care_share";
    private const int MaximumHours = 168;

    /// <summary>Creates a share for pets explicitly selected by the configured, linked owner.</summary>
    /// <param name="ownerLogin">The gateway-configured owner login.</param>
    /// <param name="petNames">One or more pet names selected by the owner.</param>
    /// <param name="expiresInHours">A duration of one to 168 hours.</param>
    /// <returns>The new share and its one-time credential.</returns>
    public async Task<NewPetCareShare> CreateAsync(
        string? ownerLogin,
        string[]? petNames,
        int expiresInHours
    )
    {
        var owner = await RequireOwnerAsync(ownerLogin);
        if (expiresInHours is < 1 or > MaximumHours)
            throw new ToolException(
                $"Pet care shares must expire in 1–{MaximumHours} hours. Choose a duration in that range and retry."
            );
        if (petNames is not { Length: >= 1 and <= 20 } || petNames.Any(string.IsNullOrWhiteSpace))
            throw new ToolException(
                "A pet care share needs 1–20 named pets. Select the pets from list_pets, then retry."
            );

        await using var db = await petsFactory.CreateDbContextAsync();
        var ids = new HashSet<Guid>();
        for (var index = 0; index < petNames.Length; index++)
        {
            Pet pet;
            try
            {
                pet = await PetLookup.FindPetAsync(db, petNames[index]);
            }
            catch (ToolException)
            {
                throw new ToolException(
                    $"Pet selection {index + 1} did not identify one pet. Use the exact display names from list_pets and retry."
                );
            }
            if (
                pet.Subject?.HouseholdId != owner.HouseholdId
                || pet.Subject.Kind != DataSubjectKind.Pet
            )
                throw new ToolException(
                    $"Pet selection {index + 1} is outside your household. Select only pets in list_pets and retry."
                );
            ids.Add(pet.SubjectId);
        }

        var credential = Convert
            .ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        var now = clock.GetUtcNow();
        var share = new PetCareShare
        {
            HouseholdId = owner.HouseholdId,
            CreatedBy = owner.Id,
            PetIds = ids.ToArray(),
            CredentialHash = Hash(credential),
            CreatedAt = now,
            ExpiresAt = now.AddHours(expiresInHours),
        };
        db.CareShares.Add(share);
        PetAudit.Add(
            db,
            "create",
            AuditKind,
            share.Id,
            null,
            new { },
            new { share.ExpiresAt, PetCount = ids.Count }
        );
        await db.SaveChangesAsync();
        return new NewPetCareShare(share.Id, credential, share.ExpiresAt);
    }

    /// <summary>Revokes an existing share in the configured owner's household.</summary>
    /// <param name="ownerLogin">The gateway-configured owner login.</param>
    /// <param name="shareId">The identifier returned when creating the share.</param>
    /// <returns>When the share was revoked.</returns>
    public async Task<DateTimeOffset> RevokeAsync(string? ownerLogin, Guid shareId)
    {
        var owner = await RequireOwnerAsync(ownerLogin);
        await using var db = await petsFactory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var query = db.CareShares.Where(s => s.Id == shareId && s.HouseholdId == owner.HouseholdId);
        var now = clock.GetUtcNow();
        var changed = await query
            .Where(s => s.RevokedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedAt, now));
        if (changed != 0)
        {
            PetAudit.Add(db, "revoke", AuditKind, shareId, null, new { }, new { RevokedAt = now });
            await db.SaveChangesAsync();
        }
        var revoked = await query.Select(s => s.RevokedAt).SingleOrDefaultAsync()
            ?? throw new ToolException(
                "This share ID is not available in your household. Copy the ID from the original share response and retry."
            );
        await transaction.CommitAsync();
        return revoked;
    }

    /// <summary>Returns the projected summary only if the credential is currently valid.</summary>
    /// <param name="credential">The recipient credential.</param>
    /// <param name="ct">The request cancellation token.</param>
    /// <returns>The selected care data, or null for any unavailable share.</returns>
    public async Task<PetCareSummary?> ReadAsync(string? credential, CancellationToken ct = default)
    {
        await using var db = await petsFactory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var digest =
            credential is { Length: 43 }
            && credential.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
                ? Hash(credential)
                : null;
        // Keep credential, scope, lifetime and data in the same database statement.
        var result = await db
            .CareShares.AsNoTracking()
            .AsSingleQuery()
            .Where(s =>
                digest != null
                && s.CredentialHash == digest
                && s.RevokedAt == null
                && s.ExpiresAt > now
            )
            .Select(s => new
            {
                s.Id,
                s.ExpiresAt,
                Pets = db
                    .Pets.Where(p =>
                        s.PetIds.Contains(p.SubjectId) && p.Subject!.HouseholdId == s.HouseholdId
                    )
                    .OrderBy(p => p.Subject!.DisplayName)
                    .Select(p => new SharedPetCare(
                        p.Subject!.DisplayName,
                        db.Vaccinations.Where(v => v.PetId == p.SubjectId)
                            .OrderByDescending(v => v.AdministeredOn)
                            .Select(v => new SharedVaccination(
                                v.Vaccine,
                                v.AdministeredOn,
                                v.NextDueOn
                            ))
                            .ToList(),
                        db.Medications.Where(m =>
                                m.PetId == p.SubjectId
                                && (m.StartedOn == null || m.StartedOn <= today)
                                && (m.EndedOn == null || m.EndedOn >= today)
                            )
                            .OrderBy(m => m.Name)
                            .Select(m => new SharedMedication(
                                m.Name,
                                m.Dose,
                                m.Route,
                                m.Frequency,
                                m.NextDueOn
                            ))
                            .ToList()
                    ))
                    .ToList(),
            })
            .SingleOrDefaultAsync(ct);
        PetAudit.Add(
            db,
            result is null ? "denied" : "read",
            AuditKind,
            result?.Id ?? Guid.Empty,
            null,
            new { },
            new { PetCount = result?.Pets.Count ?? 0 }
        );
        await db.SaveChangesAsync(ct);
        return result is null ? null : new PetCareSummary(result.ExpiresAt, result.Pets);
    }

    private async Task<DataSubject> RequireOwnerAsync(string? ownerLogin)
    {
        await using var core = await coreFactory.CreateDbContextAsync();
        var caller = await HouseholdAccess.ResolveCallerAsync(core);
        if (
            !string.IsNullOrWhiteSpace(ownerLogin)
            && caller.Login == ownerLogin
            && caller.PersonId is { } personId
        )
        {
            var owner = await core
                .DataSubjects.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == personId && p.Kind == DataSubjectKind.Person);
            if (owner is not null)
                return owner;
        }
        throw new ToolException(
            "Pet care share management requires the configured household owner linked to a person. Check Gateway:PetCareShareOwner and sign in as that owner."
        );
    }

    private static string Hash(string credential) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(credential)));
}
