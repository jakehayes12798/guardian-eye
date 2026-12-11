using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Pets.Migrations;

/// <inheritdoc />
public partial class _20261211193612_AddMedicationDueDate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_medication_PetId",
            schema: "pets",
            table: "medication"
        );

        migrationBuilder.AddColumn<DateOnly>(
            name: "NextDueOn",
            schema: "pets",
            table: "medication",
            type: "date",
            nullable: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_medication_PetId_NextDueOn",
            schema: "pets",
            table: "medication",
            columns: new[] { "PetId", "NextDueOn" }
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_medication_PetId_NextDueOn",
            schema: "pets",
            table: "medication"
        );

        migrationBuilder.DropColumn(name: "NextDueOn", schema: "pets", table: "medication");

        migrationBuilder.CreateIndex(
            name: "IX_medication_PetId",
            schema: "pets",
            table: "medication",
            column: "PetId"
        );
    }
}
