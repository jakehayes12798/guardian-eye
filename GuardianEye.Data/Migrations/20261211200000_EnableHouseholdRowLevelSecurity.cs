using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Data.Migrations;

/// <summary>Scopes core household data tables to the database's current household.</summary>
[DbContext(typeof(CoreDbContext))]
[Migration("20261211200000_EnableHouseholdRowLevelSecurity")]
public sealed class EnableHouseholdRowLevelSecurity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE OR REPLACE FUNCTION core.current_household_id()
            RETURNS uuid
            LANGUAGE sql
            STABLE
            AS $function$
                SELECT CASE
                    WHEN current_setting('guardianeye.household_id', true) ~
                        '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
                    THEN current_setting('guardianeye.household_id', true)::uuid
                    ELSE NULL::uuid
                END
            $function$;
            """
        );

        migrationBuilder.AddColumn<Guid>(
            name: "HouseholdId",
            schema: CoreModel.Schema,
            table: "access_log",
            type: "uuid",
            nullable: false,
            defaultValueSql: "core.current_household_id()"
        );

        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            CoreModel.Schema,
            new Dictionary<string, string>
            {
                ["household"] =
                    "current_setting('guardianeye.household_id', true) IS NULL "
                    + "OR current_setting('guardianeye.household_id', true) = '' "
                    + "OR \"Id\" = core.current_household_id()",
                ["data_subject"] = HouseholdRowLevelSecurity.HouseholdPredicate(),
                ["source_document"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId",
                    subjectNullable: true
                ),
                ["person_account"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "PersonId"
                ),
                ["guardianship"] =
                    HouseholdRowLevelSecurity.HouseholdPredicate()
                    + " AND "
                    + HouseholdRowLevelSecurity.SubjectPredicate("GuardianId")
                    + " AND "
                    + HouseholdRowLevelSecurity.SubjectPredicate("ChildId"),
                ["access_grant"] =
                    HouseholdRowLevelSecurity.HouseholdPredicate()
                    + " AND "
                    + HouseholdRowLevelSecurity.SubjectPredicate("SubjectId")
                    + " AND "
                    + HouseholdRowLevelSecurity.SubjectPredicate("GranteeId"),
                ["grant_event"] =
                    HouseholdRowLevelSecurity.SubjectPredicate("SubjectId")
                    + " AND "
                    + HouseholdRowLevelSecurity.SubjectPredicate("GranteeId"),
                ["access_log"] =
                    HouseholdRowLevelSecurity.HouseholdPredicate("HouseholdId")
                    + " AND "
                    + HouseholdRowLevelSecurity.SubjectPredicate("SubjectId", nullable: true)
                    + " AND "
                    + HouseholdRowLevelSecurity.SubjectPredicate("CallerPersonId", nullable: true),
            }
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        HouseholdRowLevelSecurity.Disable(
            migrationBuilder,
            CoreModel.Schema,
            "household",
            "data_subject",
            "source_document",
            "person_account",
            "guardianship",
            "access_grant",
            "grant_event",
            "access_log"
        );
        migrationBuilder.DropColumn(
            name: "HouseholdId",
            schema: CoreModel.Schema,
            table: "access_log"
        );
        // The Finance, Health, and Pets migration histories are independent; their policies may still use this helper.
    }
}
