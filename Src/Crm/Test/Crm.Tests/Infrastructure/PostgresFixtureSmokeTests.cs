using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Crm.Tests.Infrastructure;

[Collection(PostgresCollection.Name)]
public class PostgresFixtureSmokeTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Migrations_are_applied_and_risk_tables_are_queryable()
    {
        await using var context = fixture.CreateContext();

        (await context.RiskRules.CountAsync()).Should().Be(0);
        (await context.RiskMatrices.CountAsync()).Should().Be(1, "las migraciones siembran 'Default Matrix'");

        await fixture.ResetRiskEngineAsync();

        (await context.RiskMatrices.CountAsync()).Should().Be(0);
    }
}
