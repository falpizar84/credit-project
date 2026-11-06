using Crm.Application.Abstractions.Messaging;
using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using FluentValidation;
using SharedKernel;

namespace Crm.Application.RiskEngine;

public record DeleteRiskRuleCommand(Guid RuleId) : ICommand;

internal sealed class DeleteRiskRuleCommandHandler(IUnitOfWork unitOfWork)
    : ICommandHandler<DeleteRiskRuleCommand>
{
    public async Task<Result> Handle(DeleteRiskRuleCommand request, CancellationToken cancellationToken)
    {
        var rules = unitOfWork.RiskRulesRepository;

        var rule = await rules.GetByIdAsync(request.RuleId, cancellationToken);
        if (rule is null)
            return Result.Failure(RiskRuleError.NotFound(request.RuleId));

        var referencing = await rules.GetReferencingMatricesAsync(request.RuleId, cancellationToken);
        if (referencing.Count > 0)
            return Result.Failure(RiskRuleError.InUse(request.RuleId, referencing));

        await rules.RemoveAsync(rule, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}

internal sealed class DeleteRiskRuleCommandValidator : AbstractValidator<DeleteRiskRuleCommand>
{
    public DeleteRiskRuleCommandValidator()
    {
        RuleFor(x => x.RuleId).NotEmpty();
    }
}
