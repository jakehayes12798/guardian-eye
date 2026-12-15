using Npgsql;

namespace GuardianEye.Tests;

/// <summary>
/// Decides whether every table in the household schemas is covered by row-level security. A table added later without a policy is
/// reported here instead of going unnoticed, because the list of tables in <see cref="RowLevelSecurityTests">RowLevelSecurityTests</see> is written by hand.
/// </summary>
internal static class RlsCoverage
{
    /// <summary>The schemas whose tables hold household data and must be covered.</summary>
    public static readonly string[] Schemas = ["core", "finance", "health", "pets"];

    /// <summary>Tables that deliberately have no policy because they hold no household data.</summary>
    public static readonly string[] Exempt =
    [
        "core.__ef_migrations_history",
        "finance.__ef_migrations_history",
        "health.__ef_migrations_history",
        "pets.__ef_migrations_history",
    ];

    /// <summary>
    /// Tables that hold household data but are not covered yet. Tracked by issue #299; remove each entry in the migration that adds its
    /// policy. <see cref="Problems">Problems</see> fails once a listed table is protected, so the list cannot go stale.
    /// </summary>
    public static readonly string[] KnownGaps =
    [
        "core.care_reminder",
        "core.fact_claim",
        "core.fact_conflict",
    ];

    /// <summary>Compares the tables found in the database with the exempt and known-gap lists.</summary>
    /// <param name="tables">Every ordinary table found, as <c>schema.table</c>, with whether RLS is both enabled and forced on it.</param>
    /// <param name="exempt">Tables that need no policy.</param>
    /// <param name="knownGaps">Tables that are not covered yet and are tracked elsewhere.</param>
    /// <returns>One message per problem, each naming the table and the next step; empty when coverage is complete.</returns>
    public static IReadOnlyList<string> Problems(
        IReadOnlyDictionary<string, bool> tables,
        IReadOnlyCollection<string> exempt,
        IReadOnlyCollection<string> knownGaps
    )
    {
        var problems = new List<string>();
        foreach (var (table, protectedByRls) in tables.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            if (protectedByRls || exempt.Contains(table) || knownGaps.Contains(table))
                continue;
            problems.Add(
                $"{table} has no enabled-and-forced row-level security. Next step: add a household policy to its migration with HouseholdRowLevelSecurity.Enable, or add it to RlsCoverage.Exempt with the reason it holds no household data."
            );
        }
        foreach (var listed in exempt.Concat(knownGaps).Order(StringComparer.Ordinal))
        {
            if (!tables.TryGetValue(listed, out var protectedByRls))
                problems.Add(
                    $"{listed} is listed in RlsCoverage but no longer exists. Next step: remove it from the list."
                );
            else if (protectedByRls)
                problems.Add(
                    $"{listed} is listed in RlsCoverage as unprotected but now has row-level security. Next step: remove it from the list."
                );
        }
        return problems;
    }
}

/// <summary>Reads the live catalog and fails when a household table lacks row-level security.</summary>
[Collection("db")]
public sealed class RowLevelSecurityCoverageTests(DbFixture fx)
{
    /// <summary>Every ordinary table in the household schemas is covered, exempt with a reason, or a tracked known gap.</summary>
    [DbFact]
    public async Task Every_household_table_has_row_level_security_enabled_and_forced()
    {
        await using var connection = new NpgsqlConnection(fx.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT schema_info.nspname || '.' || table_info.relname, "
            + "(table_info.relrowsecurity AND table_info.relforcerowsecurity) "
            + "FROM pg_class AS table_info "
            + "JOIN pg_namespace AS schema_info ON schema_info.oid = table_info.relnamespace "
            + "WHERE table_info.relkind IN ('r', 'p') AND schema_info.nspname = ANY(@schemas)";
        command.Parameters.Add(new NpgsqlParameter<string[]>("schemas", RlsCoverage.Schemas));
        var tables = new Dictionary<string, bool>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                tables[reader.GetString(0)] = reader.GetBoolean(1);

        var problems = RlsCoverage.Problems(tables, RlsCoverage.Exempt, RlsCoverage.KnownGaps);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>A table with no policy is reported with its name and the next step.</summary>
    [Fact]
    public void A_new_table_without_a_policy_is_reported_with_the_next_step()
    {
        var tables = new Dictionary<string, bool>
        {
            ["core.new_table"] = false,
            ["core.household"] = true,
        };

        var problems = RlsCoverage.Problems(tables, [], []);

        var problem = Assert.Single(problems);
        Assert.Contains("core.new_table", problem);
        Assert.Contains("HouseholdRowLevelSecurity.Enable", problem);
        Assert.Contains("RlsCoverage.Exempt", problem);
    }

    /// <summary>Exempt and known-gap tables are accepted while they are unprotected.</summary>
    [Fact]
    public void Exempt_and_known_gap_tables_are_accepted_while_unprotected()
    {
        var tables = new Dictionary<string, bool>
        {
            ["core.history"] = false,
            ["core.gap"] = false,
        };

        Assert.Empty(RlsCoverage.Problems(tables, ["core.history"], ["core.gap"]));
    }

    /// <summary>A listed table that is now protected, or no longer exists, is reported so the list gets cleaned up.</summary>
    [Fact]
    public void A_listed_table_that_is_now_protected_or_gone_is_reported_as_stale()
    {
        var tables = new Dictionary<string, bool> { ["core.fixed"] = true };

        var problems = RlsCoverage.Problems(tables, ["core.removed"], ["core.fixed"]);

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p =>
            p.StartsWith("core.fixed ") && p.Contains("now has row-level security")
        );
        Assert.Contains(problems, p =>
            p.StartsWith("core.removed ") && p.Contains("no longer exists")
        );
    }

    /// <summary>The two lists have no duplicates and name only tables in the household schemas.</summary>
    [Fact]
    public void The_exempt_and_known_gap_lists_do_not_overlap_and_stay_in_household_schemas()
    {
        var all = RlsCoverage.Exempt.Concat(RlsCoverage.KnownGaps).ToList();

        Assert.Equal(all.Count, all.Distinct(StringComparer.Ordinal).Count());
        Assert.All(all, t => Assert.Contains(t.Split('.')[0], RlsCoverage.Schemas));
    }
}
