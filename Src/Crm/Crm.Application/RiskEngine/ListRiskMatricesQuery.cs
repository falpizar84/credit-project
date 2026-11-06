using Crm.Application.Abstractions.Messaging;
using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using FluentValidation;
using SharedKernel;

namespace Crm.Application.RiskEngine;

public record ListRiskMatricesQuery(string? Status = null) : IQuery<IReadOnlyList<RiskMatrixDto>>;

internal sealed class ListRiskMatricesQueryHandler(IUnitOfWork unitOfWork)
    : IQueryHandler<ListRiskMatricesQuery, IReadOnlyList<RiskMatrixDto>>
{
    public async Task<Result<IReadOnlyList<RiskMatrixDto>>> Handle(ListRiskMatricesQuery request, CancellationToken cancellationToken)
    {
        var matrices = await unitOfWork.RiskMatrixRepository.ListAsync(request.Status, cancellationToken);
        return matrices.Select(m => m.ToDto()).ToList();
    }
}

internal sealed class ListRiskMatricesQueryValidator : AbstractValidator<ListRiskMatricesQuery>
{
    private static readonly string[] Statuses =
        [RiskMatrixStatus.Draft, RiskMatrixStatus.Active, RiskMatrixStatus.Superseded];

    public ListRiskMatricesQueryValidator()
    {
        RuleFor(x => x.Status!)
            .Must(s => Statuses.Contains(s))
            .When(x => x.Status is not null)
            .WithMessage($"Status must be one of: {string.Join(", ", Statuses)}");
    }
}
