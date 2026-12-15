using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Data.Migrations;

/// <summary>
/// Scopes sourced fact claims, their conflicts and care reminders to the database's current household. These tables were added after the
/// first row-level security migration, which listed its tables by hand, so they were left uncovered.
/// </summary>
[DbContext(typeof(CoreDbContext))]
[Migration("20261215150000_EnableRowLevelSecurityOnFactAndReminderTables")]
public sealed class EnableRowLevelSecurityOnFactAndReminderTables : Migration
{
    private static readonly string[] Tables = ["fact_claim", "fact_conflict", "care_reminder"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            CoreModel.Schema,
            Tables.ToDictionary(
                table => table,
                _ => HouseholdRowLevelSecurity.HouseholdPredicate(subjectIdColumn: "SubjectId")
            )
        );

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        HouseholdRowLevelSecurity.Disable(migrationBuilder, CoreModel.Schema, Tables);
}
