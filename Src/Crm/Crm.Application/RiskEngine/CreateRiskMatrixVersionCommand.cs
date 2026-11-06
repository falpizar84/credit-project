using Crm.Application.Abstractions.Messaging;
using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using FluentValidation;
using SharedKernel;

namespace Crm.Application.RiskEngine;

public record CreateRiskMatrixVersionCommand(Guid SourceMatrixId, CreateRiskMatrixVersionDto? Changes)
    : ICommand<RiskMatrixDetailDto>;

internal sealed class CreateRiskMatrixVersionCommandHandler(IUnitOfWork unitOfWork)
    : ICommandHandler<CreateRiskMatrixVersionCommand, RiskMatrixDetailDto>
{
    public async Task<Result<RiskMatrixDetailDto>> Handle(CreateRiskMatrixVersionCommand request, CancellationToken cancellationToken)
    {
        var matrices = unitOfWork.RiskMatrixRepository;

        var source = await matrices.GetByIdAsync(request.SourceMatrixId, cancellationToken);
        if (source is null)
            return Result.Failure<RiskMatrixDetailDto>(RiskMatrixError.NotFound(request.SourceMatrixId));

        var changes = request.Changes;

        if (changes?.RuleIds is { Count: > 0 } ruleIds)
        {
            var existing = await unitOfWork.RiskRulesRepository.GetExistingIdsAsync(ruleIds, cancellationToken);
            Guid? missing = ruleIds.Where(id => !existing.Contains(id)).Select(id => (Guid?)id).FirstOrDefault();
            if (missing is not null)
                return Result.Failure<RiskMatrixDetailDto>(RiskRuleError.NotFound(missing.Value));
        }

        var created = source.CreateNewVersion(
            changes?.Name,
            changes?.AutoApproveThreshold,
            changes?.AutoRejectThreshold,
            changes?.RuleIds,
            changes?.PricingBands.ToDomain());
        if (created.IsFailure)
            return Result.Failure<RiskMatrixDetailDto>(created.Error);

        await matrices.AddAsync(created.Value, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Se relee para devolver el detalle con las definiciones de las reglas.
        var saved = await matrices.GetByIdAsync(created.Value.Id, cancellationToken);
        return saved!.ToDetailDto();
    }
}

internal sealed class CreateRiskMatrixVersionCommandValidator : AbstractValidator<CreateRiskMatrixVersionCommand>
{
    public CreateRiskMatrixVersionCommandValidator()
    {
        RuleFor(x => x.SourceMatrixId).NotEmpty();
        RuleFor(x => x.Changes!.Name).NotEmpty().When(x => x.Changes?.Name is not null);
    }
}
