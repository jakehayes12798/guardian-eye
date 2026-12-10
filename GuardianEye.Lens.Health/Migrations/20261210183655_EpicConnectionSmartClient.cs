using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Health.Migrations
{
    /// <inheritdoc />
    public partial class EpicConnectionSmartClient : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClientId",
                schema: "health",
                table: "epic_connection",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true
            );

            migrationBuilder.AddColumn<bool>(
                name: "PublicClient",
                schema: "health",
                table: "epic_connection",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<string>(
                name: "TrustedAuthorizationHost",
                schema: "health",
                table: "epic_connection",
                type: "character varying(253)",
                maxLength: 253,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClientId",
                schema: "health",
                table: "epic_connection"
            );

            migrationBuilder.DropColumn(
                name: "PublicClient",
                schema: "health",
                table: "epic_connection"
            );

            migrationBuilder.DropColumn(
                name: "TrustedAuthorizationHost",
                schema: "health",
                table: "epic_connection"
            );
        }
    }
}
