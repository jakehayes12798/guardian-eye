using System;
using GuardianEye.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Pets.Migrations;

/// <inheritdoc />
public partial class _20261216164350_AddClinics : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "clinic",
            schema: "pets",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: false
                ),
                NameKey = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: false
                ),
                PortalAddress = table.Column<string>(
                    type: "character varying(500)",
                    maxLength: 500,
                    nullable: false
                ),
                PortalKind = table.Column<string>(
                    type: "character varying(50)",
                    maxLength: 50,
                    nullable: true
                ),
                CreatedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
                UpdatedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_clinic", x => x.Id);
                table.ForeignKey(
                    name: "FK_clinic_household_HouseholdId",
                    column: x => x.HouseholdId,
                    principalSchema: "core",
                    principalTable: "household",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_clinic_HouseholdId_NameKey",
            schema: "pets",
            table: "clinic",
            columns: new[] { "HouseholdId", "NameKey" },
            unique: true
        );

        // A clinic belongs to the household, like every other table here; the policy keeps a second household's scope from seeing it.
        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            PetsDbContext.Schema,
            new Dictionary<string, string>
            {
                ["clinic"] = HouseholdRowLevelSecurity.HouseholdPredicate(),
            }
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        HouseholdRowLevelSecurity.Disable(migrationBuilder, PetsDbContext.Schema, "clinic");

        migrationBuilder.DropTable(name: "clinic", schema: "pets");
    }
}
