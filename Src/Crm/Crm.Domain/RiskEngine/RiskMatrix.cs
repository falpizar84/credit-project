using Crm.Domain.RiskEngine.Events;
using SharedKernel;

namespace Crm.Domain.RiskEngine;

public class RiskMatrix : AggregateRoot
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public int Version { get; set; } = 1;
    public string Status { get; set; } = RiskMatrixStatus.Draft;
    public decimal AutoApproveThreshold { get; set; }
    public decimal AutoRejectThreshold { get; set; }
    public List<PricingBand>? PricingBands { get; set; }
    public DateTime CreatedAt { get; set; }

    public virtual ICollection<RiskMatrixRule> MatrixRules { get; set; } = new List<RiskMatrixRule>();

    public Result Activate()
    {
        Status = RiskMatrixStatus.Active;
        RaiseDomainEvent(new RiskMatrixActivatedEvent(Id));
        return Result.Success();
    }

    /// <summary>Solo las matrices en Draft pueden eliminarse; Active y Superseded se conservan por auditoría.</summary>
    public Result EnsureDeletable() =>
        Status == RiskMatrixStatus.Draft
            ? Result.Success()
            : Result.Failure(RiskMatrixError.NotEditable);

    /// <summary>
    /// Crea un Draft con Version + 1 a partir de esta matriz. Los valores omitidos se copian de la fuente,
    /// que no se modifica. Existencia de las reglas nuevas se valida en la capa de aplicación.
    /// </summary>
    public Result<RiskMatrix> CreateNewVersion(
        string? name = null,
        decimal? autoApproveThreshold = null,
        decimal? autoRejectThreshold = null,
        IReadOnlyList<Guid>? ruleIds = null,
        List<PricingBand>? pricingBands = null)
    {
        var approve = autoApproveThreshold ?? AutoApproveThreshold;
        var reject = autoRejectThreshold ?? AutoRejectThreshold;

        if (approve <= reject)
            return Result.Failure<RiskMatrix>(RiskMatrixError.OverlappingThresholds);

        var resolvedRuleIds = ruleIds ?? MatrixRules.OrderBy(r => r.Order).Select(r => r.RiskRuleId).ToList();
        if (resolvedRuleIds.Count == 0)
            return Result.Failure<RiskMatrix>(RiskMatrixError.NoRules);

        var bands = pricingBands ?? PricingBands?.Select(b => new PricingBand
        {
            MinScore = b.MinScore,
            MaxScore = b.MaxScore,
            InterestRate = b.InterestRate,
            MaxAmount = b.MaxAmount
        }).ToList();

        var bandsValidation = ValidatePricingBands(bands);
        if (bandsValidation.IsFailure)
            return Result.Failure<RiskMatrix>(bandsValidation.Error);

        var next = new RiskMatrix
        {
            Id = Guid.CreateVersion7(),
            Name = name ?? Name,
            Version = Version + 1,
            Status = RiskMatrixStatus.Draft,
            AutoApproveThreshold = approve,
            AutoRejectThreshold = reject,
            PricingBands = bands,
            CreatedAt = DateTime.UtcNow
        };

        var order = 0;
        foreach (var ruleId in resolvedRuleIds)
        {
            next.MatrixRules.Add(new RiskMatrixRule
            {
                Id = Guid.CreateVersion7(),
                RiskMatrixId = next.Id,
                RiskRuleId = ruleId,
                Order = order++
            });
        }

        return next;
    }

    public static Result ValidatePricingBands(IEnumerable<PricingBand>? bands) =>
        bands is not null && bands.Any(b => b.MinScore > b.MaxScore)
            ? Result.Failure(RiskMatrixError.InvalidPricingBand)
            : Result.Success();
}

public class PricingBand
{
    public decimal MinScore { get; set; }
    public decimal MaxScore { get; set; }
    public decimal InterestRate { get; set; }
    public decimal MaxAmount { get; set; }
}
