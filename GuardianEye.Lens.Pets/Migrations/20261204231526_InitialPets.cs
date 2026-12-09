using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Pets.Migrations
{
    /// <inheritdoc />
    public partial class InitialPets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "pets");

            migrationBuilder.CreateTable(
                name: "pet",
                schema: "pets",
                columns: table => new
                {
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Species = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    SpeciesCode = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: true
                    ),
                    Breed = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: true
                    ),
                    BreedCode = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: true
                    ),
                    ReproductiveStatus = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: true
                    ),
                    Sex = table.Column<string>(
                        type: "character varying(30)",
                        maxLength: 30,
                        nullable: true
                    ),
                    Color = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: true
                    ),
                    BirthDate = table.Column<DateOnly>(type: "date", nullable: true),
                    BirthDateApproximate = table.Column<bool>(type: "boolean", nullable: false),
                    AcquiredOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false,
                        defaultValue: "Active"
                    ),
                    StatusDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Microchip = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: true
                    ),
                    Notes = table.Column<string>(type: "text", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pet", x => x.SubjectId);
                    table.ForeignKey(
                        name: "FK_pet_data_subject_SubjectId",
                        column: x => x.SubjectId,
                        principalSchema: "core",
                        principalTable: "data_subject",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "condition",
                schema: "pets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    OnsetOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ResolvedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Notes = table.Column<string>(type: "text", nullable: true),
                    SourceDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_condition", x => x.Id);
                    table.ForeignKey(
                        name: "FK_condition_pet_PetId",
                        column: x => x.PetId,
                        principalSchema: "pets",
                        principalTable: "pet",
                        principalColumn: "SubjectId",
                        onDelete: ReferentialAction.Cascade
                    );
                    table.ForeignKey(
                        name: "FK_condition_source_document_SourceDocumentId",
                        column: x => x.SourceDocumentId,
                        principalSchema: "core",
                        principalTable: "source_document",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "medication",
                schema: "pets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    Dose = table.Column<string>(type: "text", nullable: true),
                    Route = table.Column<string>(type: "text", nullable: true),
                    Frequency = table.Column<string>(type: "text", nullable: true),
                    StartedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    EndedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Reason = table.Column<string>(type: "text", nullable: true),
                    SourceDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_medication", x => x.Id);
                    table.ForeignKey(
                        name: "FK_medication_pet_PetId",
                        column: x => x.PetId,
                        principalSchema: "pets",
                        principalTable: "pet",
                        principalColumn: "SubjectId",
                        onDelete: ReferentialAction.Cascade
                    );
                    table.ForeignKey(
                        name: "FK_medication_source_document_SourceDocumentId",
                        column: x => x.SourceDocumentId,
                        principalSchema: "core",
                        principalTable: "source_document",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "visit",
                schema: "pets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Clinic = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: true
                    ),
                    Veterinarian = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: true
                    ),
                    Reason = table.Column<string>(type: "text", nullable: true),
                    Summary = table.Column<string>(type: "text", nullable: true),
                    Cost = table.Column<decimal>(
                        type: "numeric(10,2)",
                        precision: 10,
                        scale: 2,
                        nullable: true
                    ),
                    SourceDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_visit", x => x.Id);
                    table.ForeignKey(
                        name: "FK_visit_pet_PetId",
                        column: x => x.PetId,
                        principalSchema: "pets",
                        principalTable: "pet",
                        principalColumn: "SubjectId",
                        onDelete: ReferentialAction.Cascade
                    );
                    table.ForeignKey(
                        name: "FK_visit_source_document_SourceDocumentId",
                        column: x => x.SourceDocumentId,
                        principalSchema: "core",
                        principalTable: "source_document",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "measurement",
                schema: "pets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Value = table.Column<decimal>(
                        type: "numeric(14,4)",
                        precision: 14,
                        scale: 4,
                        nullable: false
                    ),
                    Unit = table.Column<string>(
                        type: "character varying(30)",
                        maxLength: 30,
                        nullable: true
                    ),
                    ObservedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReferenceRange = table.Column<string>(type: "text", nullable: true),
                    Code = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: true
                    ),
                    VisitId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_measurement", x => x.Id);
                    table.ForeignKey(
                        name: "FK_measurement_pet_PetId",
                        column: x => x.PetId,
                        principalSchema: "pets",
                        principalTable: "pet",
                        principalColumn: "SubjectId",
                        onDelete: ReferentialAction.Cascade
                    );
                    table.ForeignKey(
                        name: "FK_measurement_source_document_SourceDocumentId",
                        column: x => x.SourceDocumentId,
                        principalSchema: "core",
                        principalTable: "source_document",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull
                    );
                    table.ForeignKey(
                        name: "FK_measurement_visit_VisitId",
                        column: x => x.VisitId,
                        principalSchema: "pets",
                        principalTable: "visit",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "vaccination",
                schema: "pets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Vaccine = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    AdministeredOn = table.Column<DateOnly>(type: "date", nullable: false),
                    NextDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    LotNumber = table.Column<string>(type: "text", nullable: true),
                    Manufacturer = table.Column<string>(type: "text", nullable: true),
                    VisitId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vaccination", x => x.Id);
                    table.ForeignKey(
                        name: "FK_vaccination_pet_PetId",
                        column: x => x.PetId,
                        principalSchema: "pets",
                        principalTable: "pet",
                        principalColumn: "SubjectId",
                        onDelete: ReferentialAction.Cascade
                    );
                    table.ForeignKey(
                        name: "FK_vaccination_source_document_SourceDocumentId",
                        column: x => x.SourceDocumentId,
                        principalSchema: "core",
                        principalTable: "source_document",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull
                    );
                    table.ForeignKey(
                        name: "FK_vaccination_visit_VisitId",
                        column: x => x.VisitId,
                        principalSchema: "pets",
                        principalTable: "visit",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_condition_PetId",
                schema: "pets",
                table: "condition",
                column: "PetId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_condition_SourceDocumentId",
                schema: "pets",
                table: "condition",
                column: "SourceDocumentId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_measurement_PetId_Kind_ObservedOn",
                schema: "pets",
                table: "measurement",
                columns: new[] { "PetId", "Kind", "ObservedOn" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_measurement_SourceDocumentId",
                schema: "pets",
                table: "measurement",
                column: "SourceDocumentId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_measurement_VisitId",
                schema: "pets",
                table: "measurement",
                column: "VisitId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_medication_PetId",
                schema: "pets",
                table: "medication",
                column: "PetId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_medication_SourceDocumentId",
                schema: "pets",
                table: "medication",
                column: "SourceDocumentId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_pet_Status",
                schema: "pets",
                table: "pet",
                column: "Status"
            );

            migrationBuilder.CreateIndex(
                name: "IX_vaccination_PetId_AdministeredOn",
                schema: "pets",
                table: "vaccination",
                columns: new[] { "PetId", "AdministeredOn" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_vaccination_SourceDocumentId",
                schema: "pets",
                table: "vaccination",
                column: "SourceDocumentId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_vaccination_VisitId",
                schema: "pets",
                table: "vaccination",
                column: "VisitId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_visit_PetId_Date",
                schema: "pets",
                table: "visit",
                columns: new[] { "PetId", "Date" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_visit_SourceDocumentId",
                schema: "pets",
                table: "visit",
                column: "SourceDocumentId"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "condition", schema: "pets");

            migrationBuilder.DropTable(name: "measurement", schema: "pets");

            migrationBuilder.DropTable(name: "medication", schema: "pets");

            migrationBuilder.DropTable(name: "vaccination", schema: "pets");

            migrationBuilder.DropTable(name: "visit", schema: "pets");

            migrationBuilder.DropTable(name: "pet", schema: "pets");
        }
    }
}
