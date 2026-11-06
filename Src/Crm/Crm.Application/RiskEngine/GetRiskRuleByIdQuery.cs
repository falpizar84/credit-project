using Crm.Application.Abstractions.Messaging;
using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using SharedKernel;

namespace Crm.Application.RiskEngine;

public record GetRiskRuleByIdQuery(Guid RuleId) : IQuery<RiskRuleDto>;

internal sealed class GetRiskRuleByIdQueryHandler(IUnitOfWork unitOfWork)
    : IQueryHandler<GetRiskRuleByIdQuery, RiskRuleDto>
{
    public async Task<Result<RiskRuleDto>> Handle(GetRiskRuleByIdQuery request, CancellationToken cancellationToken)
    {
        var rule = await unitOfWork.RiskRulesRepository.GetByIdAsync(request.RuleId, cancellationToken);
        if (rule is null)
            return Result.Failure<RiskRuleDto>(RiskRuleError.NotFound(request.RuleId));

        return rule.ToDto();
    }
}
