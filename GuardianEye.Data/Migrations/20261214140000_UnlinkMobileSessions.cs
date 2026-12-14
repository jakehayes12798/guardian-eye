using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Data.Migrations;

/// <summary>Keep unusable session tombstones when an administrator removes a login link.</summary>
[DbContext(typeof(CoreDbContext))]
[Migration("20261214140000_UnlinkMobileSessions")]
public sealed class UnlinkMobileSessions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(
            """
            ALTER TABLE core.mobile_session ADD COLUMN "LoginHash" bytea;
            UPDATE core.mobile_session s
            SET "LoginHash"=sha256(convert_to(a."Login",'UTF8'))
            FROM core.person_account a WHERE a."Id"=s."AccountId";
            ALTER TABLE core.mobile_session
                ALTER COLUMN "LoginHash" SET NOT NULL,
                ALTER COLUMN "AccountId" DROP NOT NULL,
                DROP CONSTRAINT "mobile_session_AccountId_fkey",
                ADD CONSTRAINT "mobile_session_AccountId_fkey" FOREIGN KEY ("AccountId") REFERENCES core.person_account("Id") ON DELETE SET NULL,
                ADD UNIQUE ("LoginHash","SessionHash");
            """
        );

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(
            """
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM core.mobile_session WHERE "AccountId" IS NULL) THEN
                    RAISE EXCEPTION 'Unlinked sessions exist. Retain the unlink migration to preserve revoked sessions.';
                END IF;
            END $$;
            ALTER TABLE core.mobile_session
                DROP CONSTRAINT "mobile_session_AccountId_fkey",
                ADD CONSTRAINT "mobile_session_AccountId_fkey" FOREIGN KEY ("AccountId") REFERENCES core.person_account("Id"),
                ALTER COLUMN "AccountId" SET NOT NULL,
                DROP COLUMN "LoginHash";
            """
        );
}
