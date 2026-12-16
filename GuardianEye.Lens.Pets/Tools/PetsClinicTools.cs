using System.ComponentModel;
using GuardianEye.Core.Text;
using GuardianEye.Core.Tools;
using GuardianEye.Lens.Pets.Models;
using GuardianEye.Lens.Pets.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Pets.Tools;

/// <summary>
/// Clinic tools: the household's veterinary clinics and the address of each one's online pet portal, so an assistant asked to sync vet
/// records knows where to send the owner. These run only on the local (stdio) Lens and are not on the remote gateway's allow-list, because
/// a saved address is somewhere the owner will type a password. Only the link is stored; the portal is never fetched.
/// </summary>
public partial class PetsTools
{
    /// <summary>Lists the household's veterinary clinics with the address of each online pet portal.</summary>
    /// <returns>A JSON array of clinics, each with its id, name, portal address and portal kind.</returns>
    [
        McpServerTool(Name = "list_pet_clinics", ReadOnly = true),
        Description(
            "Lists the household's veterinary clinics with the address of each online pet portal. Call this first when asked to sync, import or check vet records, then open that clinic's portal address so the owner can sign in themself. With several clinics, ask which one; with none, ask for the portal link and save it with add_pet_clinic."
        )
    ]
    public Task<string> ListPetClinics() => ToolErrors.RunAsync("list_pet_clinics", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var clinics = await db.Clinics.OrderBy(c => c.Name).ToListAsync();
            return Ser(
                clinics.Select(c => new
                {
                    id = c.Id,
                    name = c.Name,
                    portalAddress = c.PortalAddress,
                    portalKind = c.PortalKind,
                })
            );
        });

    /// <summary>Saves a veterinary clinic and the https address of its online pet portal, reusing a clinic whose name differs only in case or punctuation.</summary>
    /// <param name="name">The clinic's name as the household writes it.</param>
    /// <param name="portalAddress">The portal's https address, with no query string or login.</param>
    /// <param name="portalKind">The kind of portal, for example Shepherd; optional.</param>
    /// <returns>A JSON object with the clinic and whether it was created; an existing clinic keeps its address and the result says so.</returns>
    /// <exception cref="ToolException">The name, address or portal kind is empty, unsafe or too long; the message names the cause and the next step.</exception>
    [
        McpServerTool(Name = "add_pet_clinic"),
        Description(
            "Saves a veterinary clinic and the https address of its online pet portal. A clinic whose name differs only in capitals, spacing or punctuation is the same clinic: it is returned as it is, with created=false, and its address is not changed (use update_pet_clinic for that). Only the link is stored, never a login."
        )
    ]
    public Task<string> AddPetClinic(
        [Description("The clinic's name as the household writes it")] string name,
        [Description("The portal's https address, with no query string or login")]
            string portalAddress,
        [Description("The kind of portal, for example Shepherd (optional)")]
            string? portalKind = null
    ) => ToolErrors.RunAsync("add_pet_clinic", async () =>
        {
            var address = ClinicPortalAddress.Normalize(portalAddress);
            var kind = ClinicPortalAddress.NormalizeKind(portalKind);
            var clinicName = CleanName(name);
            var key = NameKey.Normalize(clinicName);
            await using var db = await dbFactory.CreateDbContextAsync();
            var household = await Household(db);
            var existing = await db.Clinics.FirstOrDefaultAsync(c => c.NameKey == key);
            if (existing is not null)
                return Ser(
                    new
                    {
                        id = existing.Id,
                        name = existing.Name,
                        portalAddress = existing.PortalAddress,
                        portalKind = existing.PortalKind,
                        created = false,
                        note = existing.PortalAddress == address
                            ? "This clinic was already saved."
                            : $"This clinic was already saved with a different address ({existing.PortalAddress}). It was not changed; call update_pet_clinic if the new address is right.",
                    }
                );
            var clinic = new Clinic
            {
                HouseholdId = household.Id,
                Name = clinicName,
                NameKey = key,
                PortalAddress = address,
                PortalKind = kind,
            };
            db.Clinics.Add(clinic);
            Audit(db, "create", "clinic", clinic.Id, null, new { }, clinic);
            await db.SaveChangesAsync();
            return Ser(
                new
                {
                    id = clinic.Id,
                    name = clinic.Name,
                    portalAddress = clinic.PortalAddress,
                    portalKind = clinic.PortalKind,
                    created = true,
                }
            );
        });

    /// <summary>Changes a saved clinic's name, portal address or portal kind; only the fields passed change.</summary>
    /// <param name="clinic">The clinic's id from list_pet_clinics, or its name.</param>
    /// <param name="name">A new name, or null to keep it.</param>
    /// <param name="portalAddress">A new https portal address, or null to keep it.</param>
    /// <param name="portalKind">A new portal kind; an empty string clears it, null keeps it.</param>
    /// <returns>A JSON object with the clinic after the change.</returns>
    /// <exception cref="ToolException">The clinic is unknown, or a new name, address or portal kind is unsafe, too long or already used by another clinic.</exception>
    [
        McpServerTool(Name = "update_pet_clinic"),
        Description(
            "Changes a saved clinic's name, portal address or portal kind. Pass the clinic's id or name; only the fields you pass change, and portalKind \"\" clears the kind. Logged in the change log."
        )
    ]
    public Task<string> UpdatePetClinic(
        [Description("The clinic's id (from list_pet_clinics) or its name")] string clinic,
        string? name = null,
        [Description("The portal's https address, with no query string or login")]
            string? portalAddress = null,
        [Description("The kind of portal; \"\" clears it")] string? portalKind = null
    ) => ToolErrors.RunAsync("update_pet_clinic", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var c = await FindClinic(db, clinic);
            var before = System.Text.Json.JsonSerializer.SerializeToElement(c);
            if (name is not null)
            {
                var clinicName = CleanName(name);
                var key = NameKey.Normalize(clinicName);
                if (await db.Clinics.AnyAsync(o => o.NameKey == key && o.Id != c.Id))
                    throw new ToolException(
                        $"Another saved clinic is already named like '{clinicName}'. Next step: pick a different name, or update that clinic instead."
                    );
                c.Name = clinicName;
                c.NameKey = key;
            }
            if (portalAddress is not null)
                c.PortalAddress = ClinicPortalAddress.Normalize(portalAddress);
            if (portalKind is not null)
                c.PortalKind = ClinicPortalAddress.NormalizeKind(portalKind);
            c.UpdatedAt = DateTimeOffset.UtcNow;
            Audit(db, "update", "clinic", c.Id, null, before, c);
            await db.SaveChangesAsync();
            return Ser(
                new
                {
                    id = c.Id,
                    name = c.Name,
                    portalAddress = c.PortalAddress,
                    portalKind = c.PortalKind,
                }
            );
        });

    private static string CleanName(string? name)
    {
        var clean = name?.Trim();
        if (string.IsNullOrEmpty(clean) || NameKey.Normalize(clean).Length == 0)
            throw new ToolException(
                "The clinic name is empty or has no letters or digits. Next step: pass the clinic's name, for example 'Example Veterinary Clinic'."
            );
        if (clean.Length > 200)
            throw new ToolException(
                $"The clinic name is {clean.Length} characters; the limit is 200. Next step: use a shorter name."
            );
        return clean;
    }

    /// <summary>Finds a clinic by id, or by name ignoring capitals, spacing and punctuation.</summary>
    private static async Task<Clinic> FindClinic(PetsDbContext db, string idOrName)
    {
        if (Guid.TryParse(idOrName, out var id))
            return await db.Clinics.FirstOrDefaultAsync(c => c.Id == id)
                ?? throw new ToolException(
                    $"No clinic has the id {id}. Next step: call list_pet_clinics for the saved clinics."
                );
        var key = NameKey.Normalize(idOrName);
        var found =
            key.Length == 0 ? null : await db.Clinics.FirstOrDefaultAsync(c => c.NameKey == key);
        if (found is not null)
            return found;
        var names = await db.Clinics.OrderBy(c => c.Name).Select(c => c.Name).ToListAsync();
        throw new ToolException(
            names.Count == 0
                ? $"No clinic is saved, so '{idOrName}' cannot be found. Next step: save it with add_pet_clinic."
                : $"No saved clinic matches '{idOrName}'. Saved clinics: {string.Join(", ", names)}. Next step: use one of those names or its id."
        );
    }
}
