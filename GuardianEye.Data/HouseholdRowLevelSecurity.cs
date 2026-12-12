using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GuardianEye.Data;

/// <summary>Applies PostgreSQL row-level policies that scope rows to the current household database.</summary>
public static partial class HouseholdRowLevelSecurity
{
    private const string PolicyName = "guardianeye_household_isolation";

    /// <summary>Builds a policy predicate requiring a subject reference to belong to this household.</summary>
    /// <param name="subjectIdColumn">The quoted subject id column on the protected table.</param>
    /// <param name="nullable">Whether a null subject id is allowed for household-wide rows.</param>
    /// <returns>A PostgreSQL expression that scopes the subject reference to the current household.</returns>
    /// <exception cref="ArgumentException">The subject column is not a valid PostgreSQL identifier.</exception>
    public static string SubjectPredicate(string subjectIdColumn, bool nullable = false)
    {
        ValidateIdentifier(subjectIdColumn);
        var exists = SubjectExists(subjectIdColumn);
        return nullable
            ? $"(core.current_household_id() IS NOT NULL AND (\"{subjectIdColumn}\" IS NULL OR {exists}))"
            : exists;
    }

    /// <summary>Builds a policy predicate requiring a household id and optional subject reference to match.</summary>
    /// <param name="householdIdColumn">The quoted household id column on the protected table.</param>
    /// <param name="subjectIdColumn">Optional quoted subject id column to validate as well.</param>
    /// <param name="subjectNullable">Whether the subject column may be null for household-wide rows.</param>
    /// <returns>A PostgreSQL expression that scopes the row and optional subject to the current household.</returns>
    /// <exception cref="ArgumentException">A supplied column is not a valid PostgreSQL identifier.</exception>
    public static string HouseholdPredicate(
        string householdIdColumn = "HouseholdId",
        string? subjectIdColumn = null,
        bool subjectNullable = false
    )
    {
        ValidateIdentifier(householdIdColumn);
        var household = $"\"{householdIdColumn}\" = core.current_household_id()";
        return subjectIdColumn is null
            ? household
            : household + " AND " + SubjectPredicate(subjectIdColumn, subjectNullable);
    }

    /// <summary>Builds a predicate requiring a pet child row to join to a pet in this household.</summary>
    /// <param name="petIdColumn">The quoted pet id column on the protected table.</param>
    /// <returns>A PostgreSQL expression that scopes the pet relationship to the current household.</returns>
    /// <exception cref="ArgumentException">The pet id column is not a valid PostgreSQL identifier.</exception>
    public static string PetPredicate(string petIdColumn)
    {
        ValidateIdentifier(petIdColumn);
        return $"EXISTS (SELECT 1 FROM pets.pet AS scoped_pet JOIN core.data_subject AS scoped_subject ON scoped_subject.\"Id\" = scoped_pet.\"SubjectId\" WHERE scoped_pet.\"SubjectId\" = \"{petIdColumn}\" AND scoped_subject.\"HouseholdId\" = core.current_household_id())";
    }

    /// <summary>Enables and forces row-level security for each table and policy predicate.</summary>
    /// <param name="migrationBuilder">The EF migration builder.</param>
    /// <param name="schema">The schema containing the tables.</param>
    /// <param name="tablePredicates">Table names paired with trusted SQL predicates.</param>
    /// <exception cref="ArgumentException">The schema or a table name is not a valid PostgreSQL identifier.</exception>
    public static void Enable(
        MigrationBuilder migrationBuilder,
        string schema,
        IReadOnlyDictionary<string, string> tablePredicates
    )
    {
        ValidateIdentifier(schema);
        foreach (var (table, predicate) in tablePredicates)
        {
            ValidateIdentifier(table);
            migrationBuilder.Sql(
                $"""
                ALTER TABLE "{schema}"."{table}" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "{schema}"."{table}" FORCE ROW LEVEL SECURITY;
                CREATE POLICY {PolicyName} ON "{schema}"."{table}"
                    USING ({predicate})
                    WITH CHECK ({predicate});
                """
            );
        }
    }

    /// <summary>Removes row-level policies and disables row-level security for each named table.</summary>
    /// <param name="migrationBuilder">The EF migration builder.</param>
    /// <param name="schema">The schema containing the tables.</param>
    /// <param name="tables">The table names previously protected by <see cref="Enable">Enable</see>.</param>
    /// <exception cref="ArgumentException">The schema or a table name is not a valid PostgreSQL identifier.</exception>
    public static void Disable(
        MigrationBuilder migrationBuilder,
        string schema,
        params string[] tables
    )
    {
        ValidateIdentifier(schema);
        foreach (var table in tables)
        {
            ValidateIdentifier(table);
            migrationBuilder.Sql(
                $"""
                DROP POLICY IF EXISTS {PolicyName} ON "{schema}"."{table}";
                ALTER TABLE "{schema}"."{table}" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE "{schema}"."{table}" DISABLE ROW LEVEL SECURITY;
                """
            );
        }
    }

    private static void ValidateIdentifier(string value)
    {
        if (!IdentifierPattern().IsMatch(value))
            throw new ArgumentException(
                $"'{value}' is not a valid RLS identifier; use an ASCII letter followed by ASCII letters, digits, or underscores.",
                nameof(value)
            );
    }

    private static string SubjectExists(string subjectIdColumn) =>
        $"EXISTS (SELECT 1 FROM core.data_subject AS scoped_subject WHERE scoped_subject.\"Id\" = \"{subjectIdColumn}\" AND scoped_subject.\"HouseholdId\" = core.current_household_id())";

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierPattern();
}
