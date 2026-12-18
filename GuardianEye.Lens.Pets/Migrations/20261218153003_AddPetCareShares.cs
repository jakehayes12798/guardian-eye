using System;
using GuardianEye.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Pets.Migrations;

/// <inheritdoc />
public partial class _20261218153003_AddPetCareShares : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "care_share",
            schema: "pets",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                PetIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                CredentialHash = table.Column<string>(
                    type: "character varying(64)",
                    maxLength: 64,
                    nullable: false
                ),
                CreatedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
                ExpiresAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
                RevokedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: true
                ),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_care_share", x => x.Id);
                table.CheckConstraint(
                    "CK_care_share_expiry",
                    "\"ExpiresAt\" > \"CreatedAt\" AND \"ExpiresAt\" <= \"CreatedAt\" + INTERVAL '168 hours'"
                );
                table.ForeignKey(
                    name: "FK_care_share_data_subject_CreatedBy",
                    column: x => x.CreatedBy,
                    principalSchema: "core",
                    principalTable: "data_subject",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_care_share_household_HouseholdId",
                    column: x => x.HouseholdId,
                    principalSchema: "core",
                    principalTable: "household",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_care_share_CreatedBy",
            schema: "pets",
            table: "care_share",
            column: "CreatedBy"
        );

        migrationBuilder.CreateIndex(
            name: "IX_care_share_CredentialHash",
            schema: "pets",
            table: "care_share",
            column: "CredentialHash",
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_care_share_HouseholdId",
            schema: "pets",
            table: "care_share",
            column: "HouseholdId"
        );

        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            PetsDbContext.Schema,
            new Dictionary<string, string>
            {
                ["care_share"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    "HouseholdId",
                    "CreatedBy"
                ),
            }
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "care_share", schema: "pets");
    }
}
