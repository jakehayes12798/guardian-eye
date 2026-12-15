namespace GuardianEye.Tests;

/// <summary>The scratch-database guard that keeps the database tests away from the real data store. Pure, no database.</summary>
public class DbFixtureGuardTests
{
    [Theory]
    [InlineData("Host=localhost;Database=guardianeye_test;Username=u;Password=p")]
    [InlineData("Host=localhost;Database=Scratch_TEST_2;Username=u;Password=p")]
    public void A_scratch_database_is_accepted(string connectionString) =>
        DbFixture.EnsureScratchDatabase(connectionString);

    [Theory]
    [InlineData("Host=localhost;Database=guardianeye;Username=u;Password=p", "'guardianeye'")]
    [InlineData("Host=localhost;Username=u;Password=p", "'(none)'")]
    public void A_database_that_is_not_clearly_scratch_is_refused_with_the_next_step(
        string connectionString,
        string expectedName
    )
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            DbFixture.EnsureScratchDatabase(connectionString)
        );

        Assert.Contains(expectedName, error.Message);
        Assert.Contains("GUARDIANEYE_TEST_DB", error.Message);
        Assert.Contains("create-test-database.ps1", error.Message);
        Assert.DoesNotContain("Password", error.Message);
    }
}
