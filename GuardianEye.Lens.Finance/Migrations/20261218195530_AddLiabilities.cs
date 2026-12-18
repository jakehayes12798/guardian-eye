using System;
using GuardianEye.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Finance.Migrations;

/// <inheritdoc />
public partial class _20261218195530_AddLiabilities : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "LiabilitiesIndexed",
            schema: "finance",
            table: "credit_report",
            type: "boolean",
            nullable: false,
            defaultValue: false
        );

        migrationBuilder.AddUniqueConstraint(
            name: "AK_credit_report_Id_HouseholdId_SubjectId",
            schema: "finance",
            table: "credit_report",
            columns: new[] { "Id", "HouseholdId", "SubjectId" }
        );

        migrationBuilder.CreateTable(
            name: "liability",
            schema: "finance",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_liability", x => x.Id);
                table.UniqueConstraint("AK_liability_Id_HouseholdId_SubjectId", x => new
                {
                    x.Id,
                    x.HouseholdId,
                    x.SubjectId,
                });
                table.ForeignKey(
                    name: "FK_liability_data_subject_SubjectId",
                    column: x => x.SubjectId,
                    principalSchema: "core",
                    principalTable: "data_subject",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_liability_household_HouseholdId",
                    column: x => x.HouseholdId,
                    principalSchema: "core",
                    principalTable: "household",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateTable(
            name: "liability_observation",
            schema: "finance",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                CreditReportId = table.Column<Guid>(type: "uuid", nullable: false),
                SourcePosition = table.Column<int>(type: "integer", nullable: false),
                LiabilityId = table.Column<Guid>(type: "uuid", nullable: true),
                CreditorKey = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: false
                ),
                Values = table.Column<string>(type: "jsonb", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_liability_observation", x => x.Id);
                table.ForeignKey(
                    name: "FK_liability_observation_credit_report_CreditReportId_Househol~",
                    columns: x => new
                    {
                        x.CreditReportId,
                        x.HouseholdId,
                        x.SubjectId,
                    },
                    principalSchema: "finance",
                    principalTable: "credit_report",
                    principalColumns: new[] { "Id", "HouseholdId", "SubjectId" },
                    onDelete: ReferentialAction.Cascade
                );
                table.ForeignKey(
                    name: "FK_liability_observation_liability_LiabilityId_HouseholdId_Sub~",
                    columns: x => new
                    {
                        x.LiabilityId,
                        x.HouseholdId,
                        x.SubjectId,
                    },
                    principalSchema: "finance",
                    principalTable: "liability",
                    principalColumns: new[] { "Id", "HouseholdId", "SubjectId" },
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_liability_HouseholdId",
            schema: "finance",
            table: "liability",
            column: "HouseholdId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_liability_SubjectId",
            schema: "finance",
            table: "liability",
            column: "SubjectId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_liability_observation_CreditReportId_HouseholdId_SubjectId",
            schema: "finance",
            table: "liability_observation",
            columns: new[] { "CreditReportId", "HouseholdId", "SubjectId" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_liability_observation_CreditReportId_LiabilityId",
            schema: "finance",
            table: "liability_observation",
            columns: new[] { "CreditReportId", "LiabilityId" },
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_liability_observation_CreditReportId_SourcePosition",
            schema: "finance",
            table: "liability_observation",
            columns: new[] { "CreditReportId", "SourcePosition" },
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_liability_observation_LiabilityId_HouseholdId_SubjectId",
            schema: "finance",
            table: "liability_observation",
            columns: new[] { "LiabilityId", "HouseholdId", "SubjectId" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_liability_observation_SubjectId",
            schema: "finance",
            table: "liability_observation",
            column: "SubjectId"
        );

        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            FinanceDbContext.Schema,
            new Dictionary<string, string>
            {
                ["liability"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
                ["liability_observation"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    subjectIdColumn: "SubjectId"
                ),
            }
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "liability_observation", schema: "finance");

        migrationBuilder.DropTable(name: "liability", schema: "finance");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_credit_report_Id_HouseholdId_SubjectId",
            schema: "finance",
            table: "credit_report"
        );

        migrationBuilder.DropColumn(
            name: "LiabilitiesIndexed",
            schema: "finance",
            table: "credit_report"
        );
    }
}
