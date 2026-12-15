using System.Globalization;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>How a proposed record relates to one the pet already has.</summary>
/// <param name="IsDuplicate">True when the record is already held; false when it describes the same thing with a different value.</param>
/// <param name="RecordId">The existing record.</param>
/// <param name="Description">What the existing record says, for the user.</param>
internal sealed record ExistingMatch(bool IsDuplicate, Guid RecordId, string Description);

/// <summary>A pet's saved records, loaded once, against which proposed records are checked for duplicates and conflicts.</summary>
internal sealed class PetExistingRecords
{
    private List<Visit> _visits = [];
    private List<Vaccination> _vaccinations = [];
    private List<Medication> _medications = [];
    private List<Condition> _conditions = [];
    private List<Measurement> _measurements = [];

    /// <summary>Loads every saved record of a pet.</summary>
    /// <param name="db">The pets context.</param>
    /// <param name="petId">The pet.</param>
    /// <returns>The pet's records.</returns>
    internal static async Task<PetExistingRecords> LoadAsync(PetsDbContext db, Guid petId) =>
        new()
        {
            _visits = await db.Visits.Where(x => x.PetId == petId).ToListAsync(),
            _vaccinations = await db.Vaccinations.Where(x => x.PetId == petId).ToListAsync(),
            _medications = await db.Medications.Where(x => x.PetId == petId).ToListAsync(),
            _conditions = await db.Conditions.Where(x => x.PetId == petId).ToListAsync(),
            _measurements = await db.Measurements.Where(x => x.PetId == petId).ToListAsync(),
        };

    /// <summary>Checks proposed values against the saved records with the same matching rules the portal import uses.</summary>
    /// <param name="kind">The record kind.</param>
    /// <param name="values">The values to check, already normalized by <see cref="PetCandidateSchema.Normalize">Normalize</see>.</param>
    /// <returns>The duplicate (preferred) or conflicting record, or <see langword="null"/> when nothing matches.</returns>
    internal ExistingMatch? Find(string kind, IReadOnlyDictionary<string, string?> values)
    {
        string? T(string name) => values.GetValueOrDefault(name);
        DateOnly? D(string name) =>
            T(name) is { } s
                ? DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                : null;
        var matches = new List<ExistingMatch>();
        switch (kind)
        {
            case PetCandidateSchema.Visit:
                foreach (
                    var v in _visits.Where(v =>
                        v.Date == D("date")
                        && PetRecordMatching.Compatible(v.Clinic, T("clinic"))
                        && PetRecordMatching.Compatible(v.Reason, T("reason"))
                    )
                )
                    matches.Add(new(true, v.Id, $"a visit on {v.Date:yyyy-MM-dd}"));
                break;
            case PetCandidateSchema.Vaccination:
                foreach (
                    var v in _vaccinations.Where(v =>
                        PetRecordMatching.Same(v.Vaccine, T("vaccine"))
                        && v.AdministeredOn == D("administeredOn")
                    )
                )
                {
                    var due = D("nextDueOn");
                    var differs = v.NextDueOn is not null && due is not null && v.NextDueOn != due;
                    matches.Add(
                        new(
                            !differs,
                            v.Id,
                            $"a {v.Vaccine} vaccination on {v.AdministeredOn:yyyy-MM-dd}"
                                + (differs ? $" due again {v.NextDueOn:yyyy-MM-dd}" : "")
                        )
                    );
                }
                break;
            case PetCandidateSchema.Medication:
                foreach (
                    var m in _medications.Where(m =>
                        PetRecordMatching.Same(m.Name, T("name")) && m.StartedOn == D("startedOn")
                    )
                )
                {
                    var differs =
                        !string.IsNullOrWhiteSpace(m.Dose)
                        && !string.IsNullOrWhiteSpace(T("dose"))
                        && !PetRecordMatching.Same(m.Dose, T("dose"));
                    matches.Add(
                        new(!differs, m.Id, $"{m.Name}" + (differs ? $" at dose {m.Dose}" : ""))
                    );
                }
                break;
            case PetCandidateSchema.Condition:
                foreach (var c in _conditions.Where(c => PetRecordMatching.Same(c.Name, T("name"))))
                {
                    var differs = !PetRecordMatching.Same(c.Status, T("status") ?? "Active");
                    matches.Add(
                        new(
                            !differs,
                            c.Id,
                            $"{c.Name}" + (differs ? $" with status {c.Status}" : "")
                        )
                    );
                }
                break;
            default:
                var value = decimal.Parse(T("value")!, CultureInfo.InvariantCulture);
                foreach (
                    var m in _measurements.Where(m =>
                        PetRecordMatching.Same(m.Kind, T("kind")) && m.ObservedOn == D("observedOn")
                    )
                )
                {
                    var same = PetRecordMatching.SameWeight(m.Value, m.Unit, value, T("unit"));
                    matches.Add(
                        new(
                            same,
                            m.Id,
                            $"a {m.Kind} of {m.Value.ToString("0.####", CultureInfo.InvariantCulture)} {m.Unit} on {m.ObservedOn:yyyy-MM-dd}"
                        )
                    );
                }
                break;
        }
        return matches.FirstOrDefault(m => m.IsDuplicate) ?? matches.FirstOrDefault();
    }
}
