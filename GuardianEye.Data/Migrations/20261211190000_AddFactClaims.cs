using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Data.Migrations;

/// <inheritdoc />
[DbContext(typeof(CoreDbContext))]
[Migration("20261211190000_AddFactClaims")]
public partial class AddFactClaims : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE TABLE core.fact_claim (
                "Id" uuid PRIMARY KEY,
                "HouseholdId" uuid NOT NULL REFERENCES core.household("Id") ON DELETE RESTRICT,
                "SubjectId" uuid NOT NULL REFERENCES core.data_subject("Id") ON DELETE RESTRICT,
                "Lens" varchar(50) NOT NULL,
                "FactKey" varchar(500) NOT NULL,
                "Value" jsonb NOT NULL,
                "SourceKind" varchar(30) NOT NULL,
                "ClaimType" varchar(30) NOT NULL,
                "ClaimStatus" varchar(20) NOT NULL,
                "Source" varchar(500) NOT NULL,
                "AssertedAt" timestamptz NOT NULL,
                "ActorSubjectId" uuid NULL REFERENCES core.data_subject("Id") ON DELETE RESTRICT,
                "SourceDocumentId" uuid NULL REFERENCES core.source_document("Id") ON DELETE RESTRICT,
                "IsEffective" boolean NOT NULL,
                "SupersedesId" uuid NULL REFERENCES core.fact_claim("Id") ON DELETE RESTRICT
            );
            CREATE INDEX ix_fact_claim_subject_lens_fact_asserted
                ON core.fact_claim ("SubjectId", "Lens", "FactKey", "AssertedAt");
            CREATE INDEX ix_fact_claim_source_document ON core.fact_claim ("SourceDocumentId");
            CREATE INDEX ix_fact_claim_actor ON core.fact_claim ("ActorSubjectId");
            CREATE INDEX ix_fact_claim_supersedes ON core.fact_claim ("SupersedesId");
            CREATE UNIQUE INDEX ix_fact_claim_effective
                ON core.fact_claim ("SubjectId", "Lens", "FactKey") WHERE "IsEffective";
            CREATE TABLE core.fact_conflict (
                "Id" uuid PRIMARY KEY,
                "HouseholdId" uuid NOT NULL REFERENCES core.household("Id") ON DELETE RESTRICT,
                "SubjectId" uuid NOT NULL REFERENCES core.data_subject("Id") ON DELETE RESTRICT,
                "Lens" varchar(50) NOT NULL,
                "FactKey" varchar(500) NOT NULL,
                "ExistingClaimId" uuid NOT NULL REFERENCES core.fact_claim("Id") ON DELETE RESTRICT,
                "IncomingClaimId" uuid NOT NULL REFERENCES core.fact_claim("Id") ON DELETE RESTRICT,
                "OpenedAt" timestamptz NOT NULL,
                "ResolvedAt" timestamptz NULL,
                "Resolution" varchar(30) NULL,
                "ResolvedClaimId" uuid NULL REFERENCES core.fact_claim("Id") ON DELETE RESTRICT,
                "ResolvedBy" uuid NULL REFERENCES core.data_subject("Id") ON DELETE RESTRICT
            );
            CREATE INDEX ix_fact_conflict_subject_lens_fact_resolved
                ON core.fact_conflict ("SubjectId", "Lens", "FactKey", "ResolvedAt");
            CREATE INDEX ix_fact_conflict_household ON core.fact_conflict ("HouseholdId");
            CREATE INDEX ix_fact_conflict_existing_claim ON core.fact_conflict ("ExistingClaimId");
            CREATE INDEX ix_fact_conflict_incoming_claim ON core.fact_conflict ("IncomingClaimId");
            CREATE INDEX ix_fact_conflict_resolved_claim ON core.fact_conflict ("ResolvedClaimId");
            """
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TABLE core.fact_conflict; DROP TABLE core.fact_claim;");
    }
}
