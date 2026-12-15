using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>Finds the household and a pet by name the same way for every Pets tool and service.</summary>
internal static class PetLookup
{
    /// <summary>Gets the household the Lens runs for.</summary>
    /// <param name="db">The pets context.</param>
    /// <returns>The oldest household visible to the session.</returns>
    /// <exception cref="ToolException">No household exists yet; run the Pets Lens with <c>--migrate</c>.</exception>
    internal static async Task<GuardianEye.Data.Household> HouseholdAsync(PetsDbContext db) =>
        await db.Households.OrderBy(h => h.CreatedAt).FirstOrDefaultAsync()
        ?? throw new ToolException("No household exists. Run the Pets Lens with --migrate first.");

    /// <summary>Finds a pet by its name or one of its aliases, ignoring case.</summary>
    /// <param name="db">The pets context.</param>
    /// <param name="name">The pet's name or alias.</param>
    /// <returns>The pet with its subject and aliases loaded.</returns>
    /// <exception cref="ToolException">No pet or more than one pet has the name.</exception>
    internal static async Task<Pet> FindPetAsync(PetsDbContext db, string name)
    {
        var n = name.Trim().ToLower();
        var all = await db.Pets.Include(p => p.Subject).Include(p => p.Aliases).ToListAsync();
        var matches = all.Where(p =>
                p.Subject!.DisplayName.ToLower() == n || p.Aliases.Any(a => a.Alias.ToLower() == n)
            )
            .ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new ToolException($"No pet named '{name}'. Use list_pets to see names."),
            _ => throw new ToolException($"More than one pet is named '{name}'."),
        };
    }

    /// <summary>Loads a pet by its id.</summary>
    /// <param name="db">The pets context.</param>
    /// <param name="petId">The pet's subject id.</param>
    /// <returns>The pet with its subject and aliases loaded.</returns>
    /// <exception cref="ToolException">The pet does not exist in this household.</exception>
    internal static async Task<Pet> FindPetByIdAsync(PetsDbContext db, Guid petId) =>
        await db
            .Pets.Include(p => p.Subject)
            .Include(p => p.Aliases)
            .FirstOrDefaultAsync(p => p.SubjectId == petId)
        ?? throw new ToolException(
            $"Pet {petId} was not found in this household. Use list_pets to see the household's pets."
        );
}
