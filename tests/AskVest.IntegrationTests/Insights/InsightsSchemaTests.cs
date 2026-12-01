using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Insights.Persistence;
using AskVest.Platform;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Insights;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class InsightsSchemaTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Migrations_Reapply_As_NoOp()
    {
        var applied = await MigrationRunner.RunAsync(
            fixture.OwnerConnectionString,
            [connectionString => new InsightsDbContext(InsightsDbContextOptions.Create(connectionString))],
            TestContext.Current.CancellationToken);
        applied.ShouldBeEmpty();
    }
}
