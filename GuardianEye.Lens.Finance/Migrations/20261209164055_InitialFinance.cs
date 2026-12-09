using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Finance.Migrations;

/// <inheritdoc />
public partial class _20261209164055_InitialFinance : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(name: "finance");

        migrationBuilder.CreateTable(
            name: "change_log",
            schema: "finance",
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
            name: "plaid_item",
            schema: "finance",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                ItemId = table.Column<string>(
                    type: "character varying(100)",
                    maxLength: 100,
                    nullable: false
                ),
                AccessTokenSecretId = table.Column<string>(
                    type: "character varying(100)",
                    maxLength: 100,
                    nullable: false
                ),
                InstitutionName = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: false
                ),
                Status = table.Column<string>(
                    type: "character varying(20)",
                    maxLength: 20,
                    nullable: false,
                    defaultValue: "active"
                ),
                Cursor = table.Column<string>(
                    type: "character varying(2000)",
                    maxLength: 2000,
                    nullable: true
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
                table.PrimaryKey("PK_plaid_item", x => x.Id);
                table.ForeignKey(
                    name: "FK_plaid_item_data_subject_SubjectId",
                    column: x => x.SubjectId,
                    principalSchema: "core",
                    principalTable: "data_subject",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_plaid_item_household_HouseholdId",
                    column: x => x.HouseholdId,
                    principalSchema: "core",
                    principalTable: "household",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateTable(
            name: "account",
            schema: "finance",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                PlaidItemId = table.Column<Guid>(type: "uuid", nullable: false),
                PlaidAccountId = table.Column<string>(
                    type: "character varying(100)",
                    maxLength: 100,
                    nullable: false
                ),
                Name = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: false
                ),
                OfficialName = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: true
                ),
                Mask = table.Column<string>(
                    type: "character varying(20)",
                    maxLength: 20,
                    nullable: true
                ),
                Type = table.Column<string>(
                    type: "character varying(50)",
                    maxLength: 50,
                    nullable: false
                ),
                Subtype = table.Column<string>(
                    type: "character varying(50)",
                    maxLength: 50,
                    nullable: true
                ),
                CurrentBalance = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                AvailableBalance = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                IsoCurrencyCode = table.Column<string>(
                    type: "character varying(10)",
                    maxLength: 10,
                    nullable: true
                ),
                UpdatedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account", x => x.Id);
                table.ForeignKey(
                    name: "FK_account_data_subject_SubjectId",
                    column: x => x.SubjectId,
                    principalSchema: "core",
                    principalTable: "data_subject",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_account_household_HouseholdId",
                    column: x => x.HouseholdId,
                    principalSchema: "core",
                    principalTable: "household",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_account_plaid_item_PlaidItemId",
                    column: x => x.PlaidItemId,
                    principalSchema: "finance",
                    principalTable: "plaid_item",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateTable(
            name: "ingest_run",
            schema: "finance",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                PlaidItemId = table.Column<Guid>(type: "uuid", nullable: false),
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
                Modified = table.Column<int>(type: "integer", nullable: false),
                Removed = table.Column<int>(type: "integer", nullable: false),
                Warnings = table.Column<string>(type: "jsonb", nullable: false),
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
                table.ForeignKey(
                    name: "FK_ingest_run_plaid_item_PlaidItemId",
                    column: x => x.PlaidItemId,
                    principalSchema: "finance",
                    principalTable: "plaid_item",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateTable(
            name: "finance_transaction",
            schema: "finance",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                FinanceAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                PlaidTransactionId = table.Column<string>(
                    type: "character varying(100)",
                    maxLength: 100,
                    nullable: false
                ),
                Version = table.Column<int>(type: "integer", nullable: false),
                IsCurrent = table.Column<bool>(type: "boolean", nullable: false),
                Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                IsoCurrencyCode = table.Column<string>(
                    type: "character varying(10)",
                    maxLength: 10,
                    nullable: true
                ),
                Date = table.Column<DateOnly>(type: "date", nullable: false),
                AuthorizedDate = table.Column<DateOnly>(type: "date", nullable: true),
                MerchantName = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: true
                ),
                Name = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: false
                ),
                CategoryPrimary = table.Column<string>(
                    type: "character varying(100)",
                    maxLength: 100,
                    nullable: true
                ),
                CategoryDetailed = table.Column<string>(
                    type: "character varying(100)",
                    maxLength: 100,
                    nullable: true
                ),
                Pending = table.Column<bool>(type: "boolean", nullable: false),
                IngestRunId = table.Column<Guid>(type: "uuid", nullable: false),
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
                table.PrimaryKey("PK_finance_transaction", x => x.Id);
                table.ForeignKey(
                    name: "FK_finance_transaction_account_FinanceAccountId",
                    column: x => x.FinanceAccountId,
                    principalSchema: "finance",
                    principalTable: "account",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_finance_transaction_data_subject_SubjectId",
                    column: x => x.SubjectId,
                    principalSchema: "core",
                    principalTable: "data_subject",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
                table.ForeignKey(
                    name: "FK_finance_transaction_ingest_run_IngestRunId",
                    column: x => x.IngestRunId,
                    principalSchema: "finance",
                    principalTable: "ingest_run",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_account_HouseholdId",
            schema: "finance",
            table: "account",
            column: "HouseholdId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_account_PlaidAccountId",
            schema: "finance",
            table: "account",
            column: "PlaidAccountId",
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_account_PlaidItemId",
            schema: "finance",
            table: "account",
            column: "PlaidItemId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_account_SubjectId",
            schema: "finance",
            table: "account",
            column: "SubjectId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_change_log_At",
            schema: "finance",
            table: "change_log",
            column: "At"
        );

        migrationBuilder.CreateIndex(
            name: "IX_finance_transaction_FinanceAccountId_IsCurrent_Date",
            schema: "finance",
            table: "finance_transaction",
            columns: new[] { "FinanceAccountId", "IsCurrent", "Date" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_finance_transaction_IngestRunId",
            schema: "finance",
            table: "finance_transaction",
            column: "IngestRunId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_finance_transaction_PlaidTransactionId_Version",
            schema: "finance",
            table: "finance_transaction",
            columns: new[] { "PlaidTransactionId", "Version" },
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_finance_transaction_SubjectId",
            schema: "finance",
            table: "finance_transaction",
            column: "SubjectId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_ingest_run_PlaidItemId_StartedAt",
            schema: "finance",
            table: "ingest_run",
            columns: new[] { "PlaidItemId", "StartedAt" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_ingest_run_SubjectId",
            schema: "finance",
            table: "ingest_run",
            column: "SubjectId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_plaid_item_HouseholdId",
            schema: "finance",
            table: "plaid_item",
            column: "HouseholdId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_plaid_item_ItemId",
            schema: "finance",
            table: "plaid_item",
            column: "ItemId",
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_plaid_item_SubjectId",
            schema: "finance",
            table: "plaid_item",
            column: "SubjectId"
        );

        migrationBuilder.Sql(
            """
            CREATE OR REPLACE FUNCTION finance.reject_change_log_mutation()
            RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'finance.change_log is append-only; % is not permitted', TG_OP;
                RETURN NULL;
            END;
            $$;

            CREATE TRIGGER change_log_no_update_or_delete BEFORE UPDATE OR DELETE ON finance.change_log
            FOR EACH ROW EXECUTE FUNCTION finance.reject_change_log_mutation();
            CREATE TRIGGER change_log_no_truncate BEFORE TRUNCATE ON finance.change_log
            FOR EACH STATEMENT EXECUTE FUNCTION finance.reject_change_log_mutation();
            """
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TRIGGER IF EXISTS change_log_no_truncate ON finance.change_log;
            DROP TRIGGER IF EXISTS change_log_no_update_or_delete ON finance.change_log;
            DROP FUNCTION IF EXISTS finance.reject_change_log_mutation();
            """
        );

        migrationBuilder.DropTable(name: "change_log", schema: "finance");

        migrationBuilder.DropTable(name: "finance_transaction", schema: "finance");

        migrationBuilder.DropTable(name: "account", schema: "finance");

        migrationBuilder.DropTable(name: "ingest_run", schema: "finance");

        migrationBuilder.DropTable(name: "plaid_item", schema: "finance");
    }
}
