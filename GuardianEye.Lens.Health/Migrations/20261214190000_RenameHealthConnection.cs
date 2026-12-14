using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Lens.Health.Migrations;

/// <summary>Renames the connection table in place, preserving rows, grants and row-level security.</summary>
public sealed partial class RenameHealthConnection : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        Rename(migrationBuilder, "epic_connection", "health_connection");

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        Rename(migrationBuilder, "health_connection", "epic_connection");

    private static void Rename(MigrationBuilder migrationBuilder, string oldName, string newName)
    {
        migrationBuilder.RenameTable(oldName, "health", newName);

        foreach (
            var (prefix, suffix) in new (string, string)[]
            {
                ("PK", ""),
                ("FK", "_data_subject_SubjectId"),
                ("FK", "_household_HouseholdId"),
                ("FK", "_provider_ProviderId"),
            }
        )
        {
            migrationBuilder.Sql(
                $"""ALTER TABLE health.{newName} RENAME CONSTRAINT "{prefix}_{oldName}{suffix}" TO "{prefix}_{newName}{suffix}";"""
            );
        }

        foreach (var suffix in new[] { "HouseholdId", "ProviderId", "SubjectId_ProviderId" })
            migrationBuilder.RenameIndex(
                $"IX_{oldName}_{suffix}",
                $"IX_{newName}_{suffix}",
                newName,
                "health"
            );
    }
}
