using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Data.Migrations;

/// <inheritdoc />
public partial class AddFactClaimIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_fact_conflict_ResolvedBy",
            schema: "core",
            table: "fact_conflict",
            column: "ResolvedBy"
        );

        migrationBuilder.CreateIndex(
            name: "IX_fact_claim_HouseholdId",
            schema: "core",
            table: "fact_claim",
            column: "HouseholdId"
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_fact_conflict_ResolvedBy",
            schema: "core",
            table: "fact_conflict"
        );

        migrationBuilder.DropIndex(
            name: "IX_fact_claim_HouseholdId",
            schema: "core",
            table: "fact_claim"
        );
    }
}
