using Crm.Application.Abstractions.Messaging;
using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using FluentValidation;
using SharedKernel;

namespace Crm.Application.RiskEngine;

public record UpdateRiskRuleCommand(Guid RuleId, UpdateRiskRuleDto Dto) : ICommand<RiskRuleDto>;

internal sealed class UpdateRiskRuleCommandHandler(IUnitOfWork unitOfWork)
    : ICommandHandler<UpdateRiskRuleCommand, RiskRuleDto>
{
    public async Task<Result<RiskRuleDto>> Handle(UpdateRiskRuleCommand request, CancellationToken cancellationToken)
    {
        var rules = unitOfWork.RiskRulesRepository;

        var rule = await rules.GetByIdAsync(request.RuleId, cancellationToken);
        if (rule is null)
            return Result.Failure<RiskRuleDto>(RiskRuleError.NotFound(request.RuleId));

        if (await rules.IsUsedByNonDraftMatrixAsync(request.RuleId, cancellationToken))
        {
            var nonDraft = (await rules.GetReferencingMatricesAsync(request.RuleId, cancellationToken))
                .Where(m => m.Status != RiskMatrixStatus.Draft)
                .ToList();
            return Result.Failure<RiskRuleDto>(RiskRuleError.NotEditableInUse(request.RuleId, nonDraft));
        }

        var dto = request.Dto;
        var update = rule.Update(dto.Name, dto.RuleType, dto.TargetField, dto.Parameters, dto.Weight);
        if (update.IsFailure)
            return Result.Failure<RiskRuleDto>(update.Error);

        await rules.UpdateAsync(rule, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return rule.ToDto();
    }
}

internal sealed class UpdateRiskRuleCommandValidator : AbstractValidator<UpdateRiskRuleCommand>
{
    public UpdateRiskRuleCommandValidator()
    {
        RuleFor(x => x.RuleId).NotEmpty();
        RuleFor(x => x.Dto.Name).NotEmpty();
        RuleFor(x => x.Dto.RuleType).NotEmpty();
        RuleFor(x => x.Dto.TargetField).NotEmpty();
        RuleFor(x => x.Dto.Weight).GreaterThan(0);
    }
}
