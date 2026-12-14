using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Data.Migrations;

/// <summary>Stores a digest of each signed native session, scoped to a linked person.</summary>
[DbContext(typeof(CoreDbContext))]
[Migration("20261214014500_MobileSessions")]
public sealed class MobileSessions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE TABLE core.mobile_session (
                "Id" uuid PRIMARY KEY,
                "HouseholdId" uuid NOT NULL REFERENCES core.household("Id"),
                "PersonId" uuid NOT NULL REFERENCES core.data_subject("Id"),
                "AccountId" uuid NOT NULL REFERENCES core.person_account("Id"),
                "SessionHash" text NOT NULL,
                "Platform" text NOT NULL,
                "Label" varchar(48) NOT NULL,
                "LastSeen" timestamptz NOT NULL,
                "RevokedAt" timestamptz,
                UNIQUE ("AccountId", "SessionHash")
            );
            """
        );
        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            "core",
            new Dictionary<string, string>
            {
                ["mobile_session"] = HouseholdRowLevelSecurity.HouseholdPredicate(
                    "HouseholdId",
                    "PersonId"
                ),
            }
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("mobile_session", "core");
}
