using System;
using GuardianEye.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Pets.Migrations;

/// <inheritdoc />
public partial class _20261215165434_AddPetExtractionCandidates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "extraction_candidate",
            schema: "pets",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                PetId = table.Column<Guid>(type: "uuid", nullable: false),
                SourceDocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(
                    type: "character varying(20)",
                    maxLength: 20,
                    nullable: false
                ),
                CandidateKey = table.Column<string>(
                    type: "character varying(64)",
                    maxLength: 64,
                    nullable: false
                ),
                Page = table.Column<int>(type: "integer", nullable: false),
                Sequence = table.Column<int>(type: "integer", nullable: false),
                Excerpt = table.Column<string>(
                    type: "character varying(600)",
                    maxLength: 600,
                    nullable: false
                ),
                ProposedJson = table.Column<string>(type: "jsonb", nullable: false),
                ReviewedJson = table.Column<string>(type: "jsonb", nullable: true),
                FlagsJson = table.Column<string>(type: "jsonb", nullable: false),
                Status = table.Column<string>(
                    type: "character varying(20)",
                    maxLength: 20,
                    nullable: false
                ),
                RecordId = table.Column<Guid>(type: "uuid", nullable: true),
                MatchedRecordId = table.Column<Guid>(type: "uuid", nullable: true),
                ExtractedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
                DecidedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: true
                ),
                DecidedBy = table.Column<string>(
                    type: "character varying(300)",
                    maxLength: 300,
                    nullable: true
                ),
                DecisionNote = table.Column<string>(
                    type: "character varying(500)",
                    maxLength: 500,
                    nullable: true
                ),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_extraction_candidate", x => x.Id);
                table.ForeignKey(
                    name: "FK_extraction_candidate_pet_PetId",
                    column: x => x.PetId,
                    principalSchema: "pets",
                    principalTable: "pet",
                    principalColumn: "SubjectId",
                    onDelete: ReferentialAction.Cascade
                );
                table.ForeignKey(
                    name: "FK_extraction_candidate_source_document_SourceDocumentId",
                    column: x => x.SourceDocumentId,
                    principalSchema: "core",
                    principalTable: "source_document",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_extraction_candidate_PetId_Status",
            schema: "pets",
            table: "extraction_candidate",
            columns: new[] { "PetId", "Status" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_extraction_candidate_RecordId",
            schema: "pets",
            table: "extraction_candidate",
            column: "RecordId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_extraction_candidate_SourceDocumentId_PetId_CandidateKey",
            schema: "pets",
            table: "extraction_candidate",
            columns: new[] { "SourceDocumentId", "PetId", "CandidateKey" },
            unique: true
        );

        // Candidates hold text read from a household's own documents, so they are scoped to pets in the current household like the records they become.
        HouseholdRowLevelSecurity.Enable(
            migrationBuilder,
            PetsDbContext.Schema,
            new Dictionary<string, string>
            {
                ["extraction_candidate"] = HouseholdRowLevelSecurity.PetPredicate("PetId"),
            }
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        HouseholdRowLevelSecurity.Disable(
            migrationBuilder,
            PetsDbContext.Schema,
            "extraction_candidate"
        );

        migrationBuilder.DropTable(name: "extraction_candidate", schema: "pets");
    }
}
