using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Data.Migrations;

/// <summary>Append-only, subject-scoped consent and execution history for the personal reminder monitor.</summary>
[DbContext(typeof(CoreDbContext))]
[Migration("20261214131000_ReminderMonitor")]
public sealed class ReminderMonitor : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE TABLE core.monitor_event (
                "Sequence" bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                "Version" uuid UNIQUE NOT NULL,
                "HouseholdId" uuid NOT NULL REFERENCES core.household("Id"),
                "PersonId" uuid NOT NULL REFERENCES core.data_subject("Id"),
                "AccountId" uuid NOT NULL REFERENCES core.person_account("Id"),
                "SessionId" uuid NOT NULL REFERENCES core.mobile_session("Id"),
                "State" text NOT NULL CHECK ("State" IN ('pending','active','paused','revoked','emergency')),
                "Operation" text NOT NULL,
                "IntervalDays" integer NOT NULL CHECK ("IntervalDays" IN (1,7)),
                "At" timestamptz NOT NULL,
                "LastCheck" timestamptz
            );
            CREATE INDEX monitor_history ON core.monitor_event ("AccountId","PersonId","Sequence" DESC);
            CREATE TRIGGER monitor_event_no_update_or_delete BEFORE UPDATE OR DELETE ON core.monitor_event
            FOR EACH ROW EXECUTE FUNCTION core.reject_audit_mutation();
            CREATE TRIGGER monitor_event_no_truncate BEFORE TRUNCATE ON core.monitor_event
            FOR EACH STATEMENT EXECUTE FUNCTION core.reject_audit_mutation();
            """
        );
        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            "core",
            new Dictionary<string, string>
            {
                ["monitor_event"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    "HouseholdId",
                    "PersonId"
                ),
            }
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("monitor_event", "core");
}
