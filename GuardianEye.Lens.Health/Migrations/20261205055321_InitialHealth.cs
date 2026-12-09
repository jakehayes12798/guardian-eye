using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Health.Migrations
{
    /// <inheritdoc />
    public partial class InitialHealth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "health");

            migrationBuilder.CreateTable(
                name: "change_log",
                schema: "health",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    Action = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Kind = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    Before = table.Column<string>(type: "jsonb", nullable: true),
                    After = table.Column<string>(type: "jsonb", nullable: true),
                    Actor = table.Column<string>(
                        type: "character varying(400)",
                        maxLength: 400,
                        nullable: false
                    ),
                    Origin = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    RequestId = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_change_log", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "ingest_run",
                schema: "health",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    FinishedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    Outcome = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Added = table.Column<int>(type: "integer", nullable: false),
                    Updated = table.Column<int>(type: "integer", nullable: false),
                    Skipped = table.Column<int>(type: "integer", nullable: false),
                    Unsupported = table.Column<int>(type: "integer", nullable: false),
                    Warnings = table.Column<string>(type: "jsonb", nullable: false),
                    MapperVersion = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    Actor = table.Column<string>(
                        type: "character varying(400)",
                        maxLength: 400,
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ingest_run", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ingest_run_data_subject_SubjectId",
                        column: x => x.SubjectId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "provider",
                schema: "health",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    Kind = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: true
                    ),
                    DefaultSensitivity = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false,
                        defaultValue: "standard"
                    ),
                    Notes = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: true
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_provider", x => x.Id);
                    table.ForeignKey(
                        name: "FK_provider_household_HouseholdId",
                        column: x => x.HouseholdId,
                        principalSchema: "core",
                        principalTable: "household",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "resource",
                schema: "health",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ResourceType = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    FhirId = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    IsCurrent = table.Column<bool>(type: "boolean", nullable: false),
                    Resource = table.Column<string>(type: "jsonb", nullable: false),
                    EffectiveAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    CodeSystem = table.Column<string>(
                        type: "character varying(300)",
                        maxLength: 300,
                        nullable: true
                    ),
                    Code = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: true
                    ),
                    Display = table.Column<string>(
                        type: "character varying(500)",
                        maxLength: 500,
                        nullable: true
                    ),
                    Sensitivity = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false,
                        defaultValue: "standard"
                    ),
                    ProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                    IngestRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceRecordId = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: true
                    ),
                    ContentHash = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    MappingVersion = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    IngestedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    SupersededAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_resource", x => x.Id);
                    table.ForeignKey(
                        name: "FK_resource_data_subject_SubjectId",
                        column: x => x.SubjectId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_resource_ingest_run_IngestRunId",
                        column: x => x.IngestRunId,
                        principalSchema: "health",
                        principalTable: "ingest_run",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_resource_provider_ProviderId",
                        column: x => x.ProviderId,
                        principalSchema: "health",
                        principalTable: "provider",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_resource_source_document_SourceDocumentId",
                        column: x => x.SourceDocumentId,
                        principalSchema: "core",
                        principalTable: "source_document",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_change_log_At",
                schema: "health",
                table: "change_log",
                column: "At"
            );

            migrationBuilder.CreateIndex(
                name: "IX_ingest_run_SubjectId_StartedAt",
                schema: "health",
                table: "ingest_run",
                columns: new[] { "SubjectId", "StartedAt" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_provider_HouseholdId_Name",
                schema: "health",
                table: "provider",
                columns: new[] { "HouseholdId", "Name" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_resource_IngestRunId",
                schema: "health",
                table: "resource",
                column: "IngestRunId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_resource_ProviderId",
                schema: "health",
                table: "resource",
                column: "ProviderId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_resource_SourceDocumentId",
                schema: "health",
                table: "resource",
                column: "SourceDocumentId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_resource_SubjectId_ContentHash",
                schema: "health",
                table: "resource",
                columns: new[] { "SubjectId", "ContentHash" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_resource_SubjectId_ProviderId_FhirId_Version",
                schema: "health",
                table: "resource",
                columns: new[] { "SubjectId", "ProviderId", "FhirId", "Version" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_resource_SubjectId_ResourceType_EffectiveAt",
                schema: "health",
                table: "resource",
                columns: new[] { "SubjectId", "ResourceType", "EffectiveAt" }
            );

            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION health.reject_change_log_mutation()
                RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'health.change_log is append-only; % is not permitted', TG_OP;
                    RETURN NULL;
                END;
                $$;

                CREATE TRIGGER change_log_no_update_or_delete BEFORE UPDATE OR DELETE ON health.change_log
                FOR EACH ROW EXECUTE FUNCTION health.reject_change_log_mutation();
                CREATE TRIGGER change_log_no_truncate BEFORE TRUNCATE ON health.change_log
                FOR EACH STATEMENT EXECUTE FUNCTION health.reject_change_log_mutation();
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TRIGGER IF EXISTS change_log_no_truncate ON health.change_log;
                DROP TRIGGER IF EXISTS change_log_no_update_or_delete ON health.change_log;
                DROP FUNCTION IF EXISTS health.reject_change_log_mutation();
                """
            );

            migrationBuilder.DropTable(name: "change_log", schema: "health");

            migrationBuilder.DropTable(name: "resource", schema: "health");

            migrationBuilder.DropTable(name: "ingest_run", schema: "health");

            migrationBuilder.DropTable(name: "provider", schema: "health");
        }
    }
}
