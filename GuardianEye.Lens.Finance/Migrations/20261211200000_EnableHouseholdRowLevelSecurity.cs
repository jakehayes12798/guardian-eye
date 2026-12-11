using GuardianEye.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Lens.Finance.Migrations;

/// <summary>Scopes finance tables to their current household and owning subject.</summary>
[DbContext(typeof(FinanceDbContext))]
[Migration("20261211200000_EnableHouseholdRowLevelSecurity")]
public sealed class EnableHouseholdRowLevelSecurity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            FinanceDbContext.Schema,
            new Dictionary<string, string>
            {
                ["plaid_item"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
                ["account"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
                ["finance_transaction"] = HouseholdRowLevelSecurity.HouseholdPredicate(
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
            FinanceDbContext.Schema,
            "plaid_item",
            "account",
            "finance_transaction",
            "ingest_run",
            "change_log"
        );
}
