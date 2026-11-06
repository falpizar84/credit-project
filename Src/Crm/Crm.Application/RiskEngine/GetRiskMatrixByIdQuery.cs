using Crm.Application.Abstractions.Messaging;
using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using SharedKernel;

namespace Crm.Application.RiskEngine;

public record GetRiskMatrixByIdQuery(Guid MatrixId) : IQuery<RiskMatrixDetailDto>;

internal sealed class GetRiskMatrixByIdQueryHandler(IUnitOfWork unitOfWork)
    : IQueryHandler<GetRiskMatrixByIdQuery, RiskMatrixDetailDto>
{
    public async Task<Result<RiskMatrixDetailDto>> Handle(GetRiskMatrixByIdQuery request, CancellationToken cancellationToken)
    {
        var matrix = await unitOfWork.RiskMatrixRepository.GetByIdAsync(request.MatrixId, cancellationToken);
        if (matrix is null)
            return Result.Failure<RiskMatrixDetailDto>(RiskMatrixError.NotFound(request.MatrixId));

        return matrix.ToDetailDto();
    }
}
