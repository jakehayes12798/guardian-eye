-- Removes leftover test pets and test providers from the household database (issue #323).
--
-- Run inside a transaction that the caller finishes: scripts/cleanup-test-data.ps1 wraps this file in
-- BEGIN ... ROLLBACK for a dry run and BEGIN ... COMMIT to apply it. Nothing here commits.
--
-- Only machine-made names match, so a real pet or provider is never touched. Each pet or provider is removed
-- in its own savepoint: one that is still referenced (by an append-only audit record, by health records, by a
-- connection) is kept and reported with the reason. No audit protection is turned off.

CREATE TEMP TABLE cleanup_result (kind text, name text, outcome text, reason text) ON COMMIT DROP;

-- A port of ProviderNameMatcher.IsTestEntry (GuardianEye.Lens.Health/Services/ProviderNameMatcher.cs), the one rule the
-- product uses to tell a machine-made provider from a real one. CleanupTestDataSqlTests checks that this function and the C#
-- rule agree, so the cleanup can never delete a provider the product treats as real (for example "Synthetic Health Partners").
CREATE FUNCTION pg_temp.is_test_provider(provider_name text, provider_kind text)
RETURNS boolean
LANGUAGE sql
IMMUTABLE
AS $function$
    SELECT lower(btrim(coalesce(provider_kind, ''))) = 'test'
        OR (
            btrim(coalesce(provider_kind, '')) = ''
            AND (
                btrim(provider_name) ~* '^((Epic|Provider|Prov)-[0-9a-f]{8}|(Provider|Prov)-[0-9a-f]{10}|CcdaProv-[0-9a-f]{8})$'
                OR btrim(provider_name) ~* '^Synthetic\y.*[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$'
                OR btrim(provider_name) ~* '^Synthetic\y.*\y[0-9a-f]{32}$'
            )
        )
$function$;

DO $cleanup$
DECLARE
    pet_name_pattern constant text :=
        '^((Active|Inactive|Cat|Dog|Ferret|ClaimKinds|ClaimPet|Explicit-Breed|LifecyclePet|Mapped-Cat|Pet|Portal|ReminderPet|ReminderValidationPet|Rls)-[0-9a-f]{8,32}|Synthetic Pet [0-9a-f]{32})$';
    subject_row record;
    provider_row record;
BEGIN
    FOR subject_row IN
        SELECT d."Id" AS id, d."DisplayName" AS name
        FROM core.data_subject AS d
        JOIN pets.pet AS p ON p."SubjectId" = d."Id"
        WHERE d."DisplayName" ~ pet_name_pattern
        ORDER BY d."DisplayName"
    LOOP
        BEGIN
            DELETE FROM core.fact_conflict WHERE "SubjectId" = subject_row.id;
            DELETE FROM core.fact_claim WHERE "SubjectId" = subject_row.id;
            DELETE FROM core.care_reminder WHERE "SubjectId" = subject_row.id;
            DELETE FROM core.access_grant WHERE "SubjectId" = subject_row.id OR "GranteeId" = subject_row.id;
            DELETE FROM pets.pet WHERE "SubjectId" = subject_row.id;
            DELETE FROM core.source_document WHERE "SubjectId" = subject_row.id;
            DELETE FROM core.data_subject WHERE "Id" = subject_row.id;
            INSERT INTO cleanup_result VALUES ('pet', subject_row.name, 'removed', NULL);
        EXCEPTION WHEN OTHERS THEN
            INSERT INTO cleanup_result VALUES ('pet', subject_row.name, 'kept', SQLERRM);
        END;
    END LOOP;

    FOR provider_row IN
        SELECT pr."Id" AS id, pr."Name" AS name
        FROM health.provider AS pr
        WHERE pg_temp.is_test_provider(pr."Name", pr."Kind")
          OR (
              pr."Kind" IS NULL
              AND right(pr."Name", 9) ~ '^-[0-9a-f]{8}$'
              AND EXISTS (
                  SELECT 1
                  FROM health.provider AS base
                  WHERE base."Id" <> pr."Id"
                    AND base."Name" = left(pr."Name", length(pr."Name") - 9)
              )
          )
        ORDER BY pr."Name"
    LOOP
        BEGIN
            DELETE FROM health.provider WHERE "Id" = provider_row.id;
            INSERT INTO cleanup_result VALUES ('provider', provider_row.name, 'removed', NULL);
        EXCEPTION WHEN OTHERS THEN
            INSERT INTO cleanup_result VALUES ('provider', provider_row.name, 'kept', SQLERRM);
        END;
    END LOOP;
END
$cleanup$;

SELECT kind, outcome, count(*) AS total
FROM cleanup_result
GROUP BY kind, outcome
ORDER BY kind, outcome;

SELECT kind, name
FROM cleanup_result
WHERE outcome = 'removed'
ORDER BY kind, name;

SELECT kind, name, reason
FROM cleanup_result
WHERE outcome = 'kept'
ORDER BY kind, name
LIMIT 50;
