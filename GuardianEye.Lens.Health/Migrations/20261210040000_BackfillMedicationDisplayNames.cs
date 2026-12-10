using GuardianEye.Lens.Health;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Health.Migrations
{
    /// <summary>
    /// Fills in the display name of medication orders that name their medication by reference. Re-importing unchanged records would not
    /// update them, so the stored name is set once from the resource itself.
    /// </summary>
    [DbContext(typeof(HealthDbContext))]
    [Migration("20261210040000_BackfillMedicationDisplayNames")]
    public partial class BackfillMedicationDisplayNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE health.resource
                SET "Display" = "Resource"::jsonb -> 'medicationReference' ->> 'display'
                WHERE "Display" IS NULL
                  AND "ResourceType" IN ('MedicationRequest', 'MedicationStatement', 'MedicationAdministration')
                  AND length(coalesce("Resource"::jsonb -> 'medicationReference' ->> 'display', '')) > 0;
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) { }
    }
}
