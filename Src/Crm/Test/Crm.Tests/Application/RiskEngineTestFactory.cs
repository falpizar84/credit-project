using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using NSubstitute;

namespace Crm.Tests.Application;

/// <summary>Arma un IUnitOfWork con repositorios de RiskEngine simulados y fábricas de datos de prueba.</summary>
internal sealed class RiskEngineTestContext
{
    public IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();
    public IRiskRulesRepository Rules { get; } = Substitute.For<IRiskRulesRepository>();
    public IRiskMatrixRepository Matrices { get; } = Substitute.For<IRiskMatrixRepository>();

    public RiskEngineTestContext()
    {
        UnitOfWork.RiskRulesRepository.Returns(Rules);
        UnitOfWork.RiskMatrixRepository.Returns(Matrices);
    }

    public static RiskRule Rule(Guid? id = null, string name = "Score") => new()
    {
        Id = id ?? Guid.NewGuid(),
        Name = name,
        RuleType = RuleType.RangeCheck,
        TargetField = "CreditScore",
        Parameters = new() { ["min"] = "300" },
        Weight = 1m,
        CreatedAt = DateTime.UtcNow
    };

    public static RiskMatrix Matrix(string status = RiskMatrixStatus.Draft, int version = 1, params RiskRule[] rules)
    {
        var matrix = new RiskMatrix
        {
            Id = Guid.NewGuid(),
            Name = "Retail",
            Version = version,
            Status = status,
            AutoApproveThreshold = 80,
            AutoRejectThreshold = 40,
            CreatedAt = DateTime.UtcNow
        };
        var order = 0;
        foreach (var rule in rules)
            matrix.MatrixRules.Add(new RiskMatrixRule
            {
                Id = Guid.NewGuid(), RiskMatrixId = matrix.Id, RiskRuleId = rule.Id, RiskRule = rule, Order = order++
            });
        return matrix;
    }
}
