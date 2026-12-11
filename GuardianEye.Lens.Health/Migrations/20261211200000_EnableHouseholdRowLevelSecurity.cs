using GuardianEye.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Lens.Health.Migrations;

/// <summary>Scopes health tables to their current household and owning subject.</summary>
[DbContext(typeof(HealthDbContext))]
[Migration("20261211200000_EnableHouseholdRowLevelSecurity")]
public sealed class EnableHouseholdRowLevelSecurity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            HealthDbContext.Schema,
            new Dictionary<string, string>
            {
                ["provider"] = HouseholdRowLevelSecurity.HouseholdPredicate(),
                ["epic_connection"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
                ["resource"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
                ["ingest_run"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
                ["change_log"] = HouseholdRowLevelSecurity.SubjectPredicate(
                    "SubjectId",
                    nullable: true
                ),
            }
        );

    protected override void Down(MigrationBuilder migrationBuilder) =>
        HouseholdRowLevelSecurity.Disable(
            migrationBuilder,
            HealthDbContext.Schema,
            "provider",
            "epic_connection",
            "resource",
            "ingest_run",
            "change_log"
        );
}
