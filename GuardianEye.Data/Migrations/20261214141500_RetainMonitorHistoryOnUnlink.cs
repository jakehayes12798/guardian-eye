using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Data.Migrations;

/// <summary>Preserves monitor history without keeping a personal login linked.</summary>
[DbContext(typeof(CoreDbContext))]
[Migration("20261214141500_RetainMonitorHistoryOnUnlink")]
public sealed class RetainMonitorHistoryOnUnlink : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(
            """
            ALTER TABLE core.monitor_event DROP CONSTRAINT IF EXISTS "monitor_event_AccountId_fkey";
            """
        );

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(
            """
            ALTER TABLE core.monitor_event ADD CONSTRAINT "monitor_event_AccountId_fkey"
            FOREIGN KEY ("AccountId") REFERENCES core.person_account("Id");
            """
        );
}
