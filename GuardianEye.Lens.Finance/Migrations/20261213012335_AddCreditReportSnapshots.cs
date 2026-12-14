using System;
using GuardianEye.Data;
using GuardianEye.Lens.Finance;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Finance.Migrations;

/// <inheritdoc />
public partial class _20261213012335_AddCreditReportSnapshots : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "credit_report",
            schema: "finance",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                Bureau = table.Column<string>(
                    type: "character varying(20)",
                    maxLength: 20,
                    nullable: false
                ),
                ReportDate = table.Column<DateOnly>(type: "date", nullable: false),
                PageCount = table.Column<int>(type: "integer", nullable: false),
                ImportedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
                ContentHash = table.Column<string>(
                    type: "character varying(64)",
                    maxLength: 64,
                    nullable: false
                ),
                ExtractedPages = table.Column<string>(type: "jsonb", nullable: false),
                StructuredSections = table.Column<string>(type: "jsonb", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_credit_report", x => x.Id);
                table.ForeignKey(
                    name: "FK_credit_report_data_subject_SubjectId",
                    column: x => x.SubjectId,
                    principalSchema: "core",
                    principalTable: "data_subject",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_credit_report_household_HouseholdId",
                    column: x => x.HouseholdId,
                    principalSchema: "core",
                    principalTable: "household",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_credit_report_HouseholdId",
            schema: "finance",
            table: "credit_report",
            column: "HouseholdId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_credit_report_SubjectId_ContentHash",
            schema: "finance",
            table: "credit_report",
            columns: new[] { "SubjectId", "ContentHash" },
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_credit_report_SubjectId_ReportDate",
            schema: "finance",
            table: "credit_report",
            columns: new[] { "SubjectId", "ReportDate" }
        );

        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            FinanceDbContext.Schema,
            new Dictionary<string, string>
            {
                ["credit_report"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
            }
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        HouseholdRowLevelSecurity.Disable(
            migrationBuilder,
            FinanceDbContext.Schema,
            "credit_report"
        );
        migrationBuilder.DropTable(name: "credit_report", schema: "finance");
    }
}
