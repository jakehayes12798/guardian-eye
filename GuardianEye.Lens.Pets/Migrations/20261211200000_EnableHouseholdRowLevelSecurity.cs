using GuardianEye.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Lens.Pets.Migrations;

/// <summary>Scopes pet profiles, records, and audit rows to pets in the current household.</summary>
[DbContext(typeof(PetsDbContext))]
[Migration("20261211200000_EnableHouseholdRowLevelSecurity")]
public sealed class EnableHouseholdRowLevelSecurity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            PetsDbContext.Schema,
            new Dictionary<string, string>
            {
                ["pet"] = HouseholdRowLevelSecurity.SubjectPredicate("SubjectId"),
                ["pet_alias"] = HouseholdRowLevelSecurity.PetPredicate("PetId"),
                ["visit"] = HouseholdRowLevelSecurity.PetPredicate("PetId"),
                ["vaccination"] = HouseholdRowLevelSecurity.PetPredicate("PetId"),
                ["medication"] = HouseholdRowLevelSecurity.PetPredicate("PetId"),
                ["condition"] = HouseholdRowLevelSecurity.PetPredicate("PetId"),
                ["measurement"] = HouseholdRowLevelSecurity.PetPredicate("PetId"),
                ["change_log"] = HouseholdRowLevelSecurity.PetPredicate("PetId"),
            }
        );

    protected override void Down(MigrationBuilder migrationBuilder) =>
        HouseholdRowLevelSecurity.Disable(
            migrationBuilder,
            PetsDbContext.Schema,
            "pet",
            "pet_alias",
            "visit",
            "vaccination",
            "medication",
            "condition",
            "measurement",
            "change_log"
        );
}
