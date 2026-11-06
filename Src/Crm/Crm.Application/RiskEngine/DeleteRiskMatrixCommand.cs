using Crm.Application.Abstractions.Messaging;
using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using FluentValidation;
using SharedKernel;

namespace Crm.Application.RiskEngine;

public record DeleteRiskMatrixCommand(Guid MatrixId) : ICommand;

internal sealed class DeleteRiskMatrixCommandHandler(IUnitOfWork unitOfWork)
    : ICommandHandler<DeleteRiskMatrixCommand>
{
    public async Task<Result> Handle(DeleteRiskMatrixCommand request, CancellationToken cancellationToken)
    {
        var matrix = await unitOfWork.RiskMatrixRepository.GetByIdAsync(request.MatrixId, cancellationToken);
        if (matrix is null)
            return Result.Failure(RiskMatrixError.NotFound(request.MatrixId));

        var deletable = matrix.EnsureDeletable();
        if (deletable.IsFailure)
            return deletable;

        await unitOfWork.RiskMatrixRepository.RemoveAsync(matrix, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}

internal sealed class DeleteRiskMatrixCommandValidator : AbstractValidator<DeleteRiskMatrixCommand>
{
    public DeleteRiskMatrixCommandValidator()
    {
        RuleFor(x => x.MatrixId).NotEmpty();
    }
}
