using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Health.Migrations
{
    /// <inheritdoc />
    public partial class EpicConnection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "epic_connection",
                schema: "health",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProviderId = table.Column<Guid>(type: "uuid", nullable: false),
                    FhirBase = table.Column<string>(
                        type: "character varying(500)",
                        maxLength: 500,
                        nullable: false
                    ),
                    PatientFhirId = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    RefreshTokenSecretId = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false,
                        defaultValue: "active"
                    ),
                    ConnectedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    LastSyncedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    LastError = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_epic_connection", x => x.Id);
                    table.ForeignKey(
                        name: "FK_epic_connection_data_subject_SubjectId",
                        column: x => x.SubjectId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_epic_connection_household_HouseholdId",
                        column: x => x.HouseholdId,
                        principalSchema: "core",
                        principalTable: "household",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_epic_connection_provider_ProviderId",
                        column: x => x.ProviderId,
                        principalSchema: "health",
                        principalTable: "provider",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_epic_connection_HouseholdId",
                schema: "health",
                table: "epic_connection",
                column: "HouseholdId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_epic_connection_ProviderId",
                schema: "health",
                table: "epic_connection",
                column: "ProviderId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_epic_connection_SubjectId_ProviderId",
                schema: "health",
                table: "epic_connection",
                columns: new[] { "SubjectId", "ProviderId" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "epic_connection", schema: "health");
        }
    }
}
