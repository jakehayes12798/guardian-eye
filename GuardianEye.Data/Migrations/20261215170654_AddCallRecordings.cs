using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Data.Migrations;

/// <inheritdoc />
public partial class _20261215170654_AddCallRecordings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "call_recording",
            schema: "core",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                FileName = table.Column<string>(
                    type: "character varying(255)",
                    maxLength: 255,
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
                DurationSeconds = table.Column<int>(type: "integer", nullable: true),
                StoragePath = table.Column<string>(
                    type: "character varying(1000)",
                    maxLength: 1000,
                    nullable: false
                ),
                Counterparty = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: true
                ),
                CalledAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: true
                ),
                Direction = table.Column<string>(
                    type: "character varying(20)",
                    maxLength: 20,
                    nullable: false
                ),
                CapturedHow = table.Column<string>(
                    type: "character varying(30)",
                    maxLength: 30,
                    nullable: false
                ),
                Source = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: true
                ),
                ConsentNote = table.Column<string>(
                    type: "character varying(500)",
                    maxLength: 500,
                    nullable: false
                ),
                Notes = table.Column<string>(
                    type: "character varying(2000)",
                    maxLength: 2000,
                    nullable: true
                ),
                ExpiresOn = table.Column<DateOnly>(type: "date", nullable: true),
                ImportedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
                ImportedBy = table.Column<string>(
                    type: "character varying(400)",
                    maxLength: 400,
                    nullable: false
                ),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_call_recording", x => x.Id);
                table.ForeignKey(
                    name: "FK_call_recording_data_subject_SubjectId",
                    column: x => x.SubjectId,
                    principalSchema: "core",
                    principalTable: "data_subject",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_call_recording_household_HouseholdId",
                    column: x => x.HouseholdId,
                    principalSchema: "core",
                    principalTable: "household",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateTable(
            name: "call_recording_audit",
            schema: "core",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                At = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                RecordingId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                Action = table.Column<string>(
                    type: "character varying(20)",
                    maxLength: 20,
                    nullable: false
                ),
                Sha256 = table.Column<string>(
                    type: "character varying(64)",
                    maxLength: 64,
                    nullable: false
                ),
                SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                CallerPersonId = table.Column<Guid>(type: "uuid", nullable: true),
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
                table.PrimaryKey("PK_call_recording_audit", x => x.Id);
                table.ForeignKey(
                    name: "FK_call_recording_audit_household_HouseholdId",
                    column: x => x.HouseholdId,
                    principalSchema: "core",
                    principalTable: "household",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_call_recording_HouseholdId_Sha256",
            schema: "core",
            table: "call_recording",
            columns: new[] { "HouseholdId", "Sha256" },
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_call_recording_SubjectId_CalledAt",
            schema: "core",
            table: "call_recording",
            columns: new[] { "SubjectId", "CalledAt" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_call_recording_audit_HouseholdId",
            schema: "core",
            table: "call_recording_audit",
            column: "HouseholdId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_call_recording_audit_RecordingId",
            schema: "core",
            table: "call_recording_audit",
            column: "RecordingId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_call_recording_audit_SubjectId",
            schema: "core",
            table: "call_recording_audit",
            column: "SubjectId"
        );

        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            CoreModel.Schema,
            new Dictionary<string, string>
            {
                ["call_recording"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
                ["call_recording_audit"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
            }
        );

        migrationBuilder.Sql(
            """
            CREATE TRIGGER call_recording_audit_no_update_or_delete BEFORE UPDATE OR DELETE ON core.call_recording_audit
            FOR EACH ROW EXECUTE FUNCTION core.reject_audit_mutation();
            CREATE TRIGGER call_recording_audit_no_truncate BEFORE TRUNCATE ON core.call_recording_audit
            FOR EACH STATEMENT EXECUTE FUNCTION core.reject_audit_mutation();
            """
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TRIGGER IF EXISTS call_recording_audit_no_truncate ON core.call_recording_audit;
            DROP TRIGGER IF EXISTS call_recording_audit_no_update_or_delete ON core.call_recording_audit;
            """
        );
        HouseholdRowLevelSecurity.Disable(
            migrationBuilder,
            CoreModel.Schema,
            "call_recording",
            "call_recording_audit"
        );

        migrationBuilder.DropTable(name: "call_recording", schema: "core");

        migrationBuilder.DropTable(name: "call_recording_audit", schema: "core");
    }
}
