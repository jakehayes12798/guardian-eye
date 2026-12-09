using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Pets.Migrations
{
    /// <inheritdoc />
    public partial class AddPetAlias : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pet_alias",
                schema: "pets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Alias = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    AliasKey = table.Column<string>(
                        type: "text",
                        nullable: false,
                        computedColumnSql: "lower(\"Alias\")",
                        stored: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pet_alias", x => x.Id);
                    table.ForeignKey(
                        name: "FK_pet_alias_pet_PetId",
                        column: x => x.PetId,
                        principalSchema: "pets",
                        principalTable: "pet",
                        principalColumn: "SubjectId",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_pet_alias_AliasKey",
                schema: "pets",
                table: "pet_alias",
                column: "AliasKey",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_pet_alias_PetId",
                schema: "pets",
                table: "pet_alias",
                column: "PetId"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "pet_alias", schema: "pets");
        }
    }
}
