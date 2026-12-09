using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "core");

            migrationBuilder.CreateTable(
                name: "household",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_household", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "data_subject",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    DisplayName = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_data_subject", x => x.Id);
                    table.ForeignKey(
                        name: "FK_data_subject_household_HouseholdId",
                        column: x => x.HouseholdId,
                        principalSchema: "core",
                        principalTable: "household",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "source_document",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    Domain = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    FileName = table.Column<string>(
                        type: "character varying(500)",
                        maxLength: 500,
                        nullable: false
                    ),
                    ContentType = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Sha256 = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    StoragePath = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: false
                    ),
                    ImportedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    Notes = table.Column<string>(type: "text", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_source_document", x => x.Id);
                    table.ForeignKey(
                        name: "FK_source_document_data_subject_SubjectId",
                        column: x => x.SubjectId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_source_document_household_HouseholdId",
                        column: x => x.HouseholdId,
                        principalSchema: "core",
                        principalTable: "household",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_data_subject_HouseholdId_Kind_DisplayName",
                schema: "core",
                table: "data_subject",
                columns: new[] { "HouseholdId", "Kind", "DisplayName" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_source_document_HouseholdId_Sha256",
                schema: "core",
                table: "source_document",
                columns: new[] { "HouseholdId", "Sha256" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_source_document_SubjectId",
                schema: "core",
                table: "source_document",
                column: "SubjectId"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "source_document", schema: "core");

            migrationBuilder.DropTable(name: "data_subject", schema: "core");

            migrationBuilder.DropTable(name: "household", schema: "core");
        }
    }
}
