using Crm.Application.Abstractions.Messaging;
using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.Abstractions.Persistence;
using SharedKernel;

namespace Crm.Application.RiskEngine;

public record ListRiskRulesQuery : IQuery<IReadOnlyList<RiskRuleDto>>;

internal sealed class ListRiskRulesQueryHandler(IUnitOfWork unitOfWork)
    : IQueryHandler<ListRiskRulesQuery, IReadOnlyList<RiskRuleDto>>
{
    public async Task<Result<IReadOnlyList<RiskRuleDto>>> Handle(ListRiskRulesQuery request, CancellationToken cancellationToken)
    {
        var rules = await unitOfWork.RiskRulesRepository.ListAllAsync(cancellationToken);
        return rules.OrderBy(r => r.Name).Select(r => r.ToDto()).ToList();
    }
}
