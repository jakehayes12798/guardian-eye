using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAccessControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "access_grant",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    GranteeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Domain = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    IncludesSensitive = table.Column<bool>(type: "boolean", nullable: false),
                    Level = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    RevokedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    RevokedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_access_grant", x => x.Id);
                    table.ForeignKey(
                        name: "FK_access_grant_data_subject_GranteeId",
                        column: x => x.GranteeId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_access_grant_data_subject_SubjectId",
                        column: x => x.SubjectId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "access_log",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    CallerPersonId = table.Column<Guid>(type: "uuid", nullable: true),
                    Actor = table.Column<string>(
                        type: "character varying(400)",
                        maxLength: 400,
                        nullable: false
                    ),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    Domain = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    Tool = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Outcome = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Count = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("PK_access_log", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "grant_event",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    GrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    GranteeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Domain = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    IncludesSensitive = table.Column<bool>(type: "boolean", nullable: false),
                    ActorPersonId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    Note = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_grant_event", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "guardianship",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    GuardianId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChildId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    EndsOn = table.Column<DateOnly>(type: "date", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_guardianship", x => x.Id);
                    table.ForeignKey(
                        name: "FK_guardianship_data_subject_ChildId",
                        column: x => x.ChildId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_guardianship_data_subject_GuardianId",
                        column: x => x.GuardianId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "person_account",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Login = table.Column<string>(
                        type: "character varying(400)",
                        maxLength: 400,
                        nullable: false
                    ),
                    PersonId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_person_account", x => x.Id);
                    table.ForeignKey(
                        name: "FK_person_account_data_subject_PersonId",
                        column: x => x.PersonId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_access_grant_GranteeId_Domain",
                schema: "core",
                table: "access_grant",
                columns: new[] { "GranteeId", "Domain" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_access_grant_SubjectId",
                schema: "core",
                table: "access_grant",
                column: "SubjectId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_access_log_SubjectId_At",
                schema: "core",
                table: "access_log",
                columns: new[] { "SubjectId", "At" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_grant_event_SubjectId",
                schema: "core",
                table: "grant_event",
                column: "SubjectId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_guardianship_ChildId",
                schema: "core",
                table: "guardianship",
                column: "ChildId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_guardianship_GuardianId",
                schema: "core",
                table: "guardianship",
                column: "GuardianId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_person_account_HouseholdId_Login",
                schema: "core",
                table: "person_account",
                columns: new[] { "HouseholdId", "Login" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_person_account_PersonId",
                schema: "core",
                table: "person_account",
                column: "PersonId"
            );

            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION core.reject_audit_mutation()
                RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'core.% is append-only; % is not permitted', TG_TABLE_NAME, TG_OP;
                    RETURN NULL;
                END;
                $$;

                CREATE TRIGGER grant_event_no_update_or_delete BEFORE UPDATE OR DELETE ON core.grant_event
                FOR EACH ROW EXECUTE FUNCTION core.reject_audit_mutation();
                CREATE TRIGGER grant_event_no_truncate BEFORE TRUNCATE ON core.grant_event
                FOR EACH STATEMENT EXECUTE FUNCTION core.reject_audit_mutation();
                CREATE TRIGGER access_log_no_update_or_delete BEFORE UPDATE OR DELETE ON core.access_log
                FOR EACH ROW EXECUTE FUNCTION core.reject_audit_mutation();
                CREATE TRIGGER access_log_no_truncate BEFORE TRUNCATE ON core.access_log
                FOR EACH STATEMENT EXECUTE FUNCTION core.reject_audit_mutation();
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TRIGGER IF EXISTS access_log_no_truncate ON core.access_log;
                DROP TRIGGER IF EXISTS access_log_no_update_or_delete ON core.access_log;
                DROP TRIGGER IF EXISTS grant_event_no_truncate ON core.grant_event;
                DROP TRIGGER IF EXISTS grant_event_no_update_or_delete ON core.grant_event;
                DROP FUNCTION IF EXISTS core.reject_audit_mutation();
                """
            );

            migrationBuilder.DropTable(name: "access_grant", schema: "core");

            migrationBuilder.DropTable(name: "access_log", schema: "core");

            migrationBuilder.DropTable(name: "grant_event", schema: "core");

            migrationBuilder.DropTable(name: "guardianship", schema: "core");

            migrationBuilder.DropTable(name: "person_account", schema: "core");
        }
    }
}
