using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Health.Migrations;

[DbContext(typeof(HealthDbContext))]
[Migration("20261211191000_AddHealthClaimProvenance")]
public partial class AddHealthClaimProvenance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(
            """
            ALTER TABLE health.resource ADD COLUMN "SourceKind" varchar(30) NOT NULL DEFAULT 'provider';
            ALTER TABLE health.resource ADD COLUMN "SourceType" varchar(30) NOT NULL DEFAULT 'document';
            ALTER TABLE health.resource ADD COLUMN "ReporterId" uuid NULL REFERENCES core.data_subject("Id") ON DELETE RESTRICT;
            ALTER TABLE health.resource ADD COLUMN "AssertedAt" timestamptz NOT NULL DEFAULT now();
            ALTER TABLE health.resource ADD COLUMN "ClaimStatus" varchar(20) NOT NULL DEFAULT 'current';
            ALTER TABLE health.resource ADD COLUMN "FactClaimId" uuid NULL REFERENCES core.fact_claim("Id") ON DELETE RESTRICT;
            UPDATE health.resource r SET "SourceType" = CASE WHEN d."FileName" LIKE 'health-portal-%' THEN 'portal' ELSE 'document' END
            FROM core.source_document d WHERE r."SourceDocumentId" = d."Id";
            CREATE TEMP TABLE ge_health_claims ON COMMIT DROP AS
            WITH facts AS (
                SELECT r."Id" AS resource_id, gen_random_uuid() AS claim_id, r."HouseholdId" AS household_id,
                       r."SubjectId" AS subject_id,
                       concat_ws('|', r."ResourceType", coalesce(r."CodeSystem", ''), coalesce(r."Code", r."Display", ''),
                           CASE WHEN r."ResourceType" = 'Observation'
                                THEN coalesce(to_char(r."EffectiveAt" AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'), '')
                                ELSE coalesce(to_char(r."EffectiveAt" AT TIME ZONE 'UTC', 'YYYY-MM-DD'), '') END) AS fact_key,
                       r."Resource" AS fact_value, r."SourceType" AS source_kind,
                       concat_ws(':', r."SourceType", coalesce(r."ProviderId"::text, 'unknown'), r."FhirId") AS source,
                       coalesce(d."ImportedAt", r."IngestedAt") AS asserted_at,
                       r."IsCurrent" AS is_current,
                       row_number() OVER (
                           PARTITION BY r."SubjectId", r."ResourceType", coalesce(r."CodeSystem", ''), coalesce(r."Code", r."Display", ''), coalesce(to_char(r."EffectiveAt" AT TIME ZONE 'UTC', 'YYYY-MM-DD'), '')
                           ORDER BY r."IsCurrent" DESC, coalesce(d."ImportedAt", r."IngestedAt") DESC, r."Version" DESC, r."Id"
                       ) AS precedence
                FROM health.resource r LEFT JOIN core.source_document d ON d."Id" = r."SourceDocumentId"
                WHERE r."ResourceType" NOT IN ('List', 'DocumentReference', 'Provenance')
            )
            SELECT *, (precedence = 1) AS is_effective FROM facts;
            INSERT INTO core.fact_claim ("Id", "HouseholdId", "SubjectId", "Lens", "FactKey", "Value", "SourceKind", "ClaimType", "ClaimStatus", "Source", "AssertedAt", "ActorSubjectId", "SourceDocumentId", "IsEffective", "SupersedesId")
            SELECT c.claim_id, r."HouseholdId", r."SubjectId", 'health', c.fact_key, c.fact_value, c.source_kind, 'fact', CASE WHEN c.is_effective THEN 'active' ELSE 'superseded' END, c.source, c.asserted_at, NULL, r."SourceDocumentId", c.is_effective, NULL
            FROM ge_health_claims c JOIN health.resource r ON r."Id" = c.resource_id;
            INSERT INTO core.fact_conflict ("Id", "HouseholdId", "SubjectId", "Lens", "FactKey", "ExistingClaimId", "IncomingClaimId", "OpenedAt")
            SELECT gen_random_uuid(), current.household_id, current.subject_id, 'health', current.fact_key, current.claim_id, competing.claim_id, now()
            FROM ge_health_claims current JOIN ge_health_claims competing
              ON competing.subject_id = current.subject_id AND competing.fact_key = current.fact_key
             AND competing.claim_id <> current.claim_id AND competing.source <> current.source
             AND (competing.fact_value - 'id' - 'meta' - 'subject' - 'patient' - 'informationSource' - 'asserter' - 'dateAsserted' - 'recordedDate' - 'reportOrigin' - 'primarySource')
                 <> (current.fact_value - 'id' - 'meta' - 'subject' - 'patient' - 'informationSource' - 'asserter' - 'dateAsserted' - 'recordedDate' - 'reportOrigin' - 'primarySource')
            WHERE current.is_current AND current.is_effective
              AND competing.is_current AND NOT competing.is_effective;
            UPDATE health.resource r SET "FactClaimId" = c.claim_id FROM ge_health_claims c WHERE c.resource_id = r."Id";
            CREATE UNIQUE INDEX ix_health_resource_fact_claim ON health.resource ("FactClaimId") WHERE "FactClaimId" IS NOT NULL;
            CREATE INDEX ix_health_resource_subject_source_asserted ON health.resource ("SubjectId", "SourceKind", "AssertedAt");
            """
        );

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(
            "DELETE FROM core.fact_conflict WHERE \"Lens\" = 'health'; UPDATE health.resource SET \"FactClaimId\" = NULL; DELETE FROM core.fact_claim WHERE \"Lens\" = 'health'; DROP INDEX health.ix_health_resource_fact_claim; DROP INDEX health.ix_health_resource_subject_source_asserted; ALTER TABLE health.resource DROP COLUMN \"FactClaimId\", DROP COLUMN \"ClaimStatus\", DROP COLUMN \"AssertedAt\", DROP COLUMN \"ReporterId\", DROP COLUMN \"SourceType\", DROP COLUMN \"SourceKind\";"
        );
}
