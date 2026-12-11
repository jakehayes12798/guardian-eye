using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Data.Migrations;

/// <inheritdoc />
public partial class _20261211193513_AddCareReminders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "care_reminder",
            schema: "core",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                Domain = table.Column<string>(
                    type: "character varying(30)",
                    maxLength: 30,
                    nullable: false
                ),
                EventKey = table.Column<string>(
                    type: "character varying(500)",
                    maxLength: 500,
                    nullable: false
                ),
                ItemKind = table.Column<string>(
                    type: "character varying(40)",
                    maxLength: 40,
                    nullable: false
                ),
                ItemDisplay = table.Column<string>(
                    type: "character varying(300)",
                    maxLength: 300,
                    nullable: false
                ),
                DueOn = table.Column<DateOnly>(type: "date", nullable: true),
                DueDateIsManual = table.Column<bool>(
                    type: "boolean",
                    nullable: false,
                    defaultValue: false
                ),
                OptedIn = table.Column<bool>(type: "boolean", nullable: false),
                Status = table.Column<string>(
                    type: "character varying(20)",
                    maxLength: 20,
                    nullable: false,
                    defaultValue: "active"
                ),
                UpdatedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_care_reminder", x => x.Id);
                table.ForeignKey(
                    name: "FK_care_reminder_data_subject_SubjectId",
                    column: x => x.SubjectId,
                    principalSchema: "core",
                    principalTable: "data_subject",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_care_reminder_household_HouseholdId",
                    column: x => x.HouseholdId,
                    principalSchema: "core",
                    principalTable: "household",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_care_reminder_Domain_SubjectId_DueOn",
            schema: "core",
            table: "care_reminder",
            columns: new[] { "Domain", "SubjectId", "DueOn" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_care_reminder_HouseholdId_Domain_EventKey",
            schema: "core",
            table: "care_reminder",
            columns: new[] { "HouseholdId", "Domain", "EventKey" },
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_care_reminder_SubjectId",
            schema: "core",
            table: "care_reminder",
            column: "SubjectId"
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "care_reminder", schema: "core");
    }
}
