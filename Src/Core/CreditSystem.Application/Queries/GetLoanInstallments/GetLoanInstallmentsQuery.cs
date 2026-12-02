using CreditSystem.Domain.Abstractions.Services;
using MediatR;

namespace CreditSystem.Application.Queries.GetLoanInstallments;

public record GetLoanInstallmentsQuery : IRequest<IReadOnlyList<LoanInstallmentResponse>?>
{
    public Guid LoanId { get; init; }
}

public record LoanInstallmentResponse(
    int Number,
    DateTime DueDate,
    string Status,
    decimal Scheduled,
    decimal InterestPaid,
    decimal PrincipalPaid,
    decimal InterestDue,
    decimal PrincipalDue,
    decimal LateFeePending,
    decimal PenaltyInterestPending,
    /// <summary>Lo que falta para dar la cuota por pagada, cargos incluidos.</summary>
    decimal Pending);

public class GetLoanInstallmentsQueryHandler : IRequestHandler<GetLoanInstallmentsQuery, IReadOnlyList<LoanInstallmentResponse>?>
{
    private readonly ILoanQueryService _queryService;

    public GetLoanInstallmentsQueryHandler(ILoanQueryService queryService) => _queryService = queryService;

    public async Task<IReadOnlyList<LoanInstallmentResponse>?> Handle(
        GetLoanInstallmentsQuery request, CancellationToken cancellationToken)
    {
        if (await _queryService.GetLoanSummaryAsync(request.LoanId, cancellationToken) is null)
            return null;

        var rows = await _queryService.GetLoanInstallmentsAsync(request.LoanId, cancellationToken);
        return rows.Select(r =>
        {
            var pastDue = r.Status == "PastDue";
            var regularDue = pastDue ? r.InterestDue + r.PrincipalDue : r.Scheduled;
            var pending = Math.Max(0m, regularDue - r.InterestPaid - r.PrincipalPaid)
                          + r.LateFeePending + r.PenaltyInterestPending;
            return new LoanInstallmentResponse(
                r.InstallmentNumber, r.DueDate, r.Status, r.Scheduled, r.InterestPaid, r.PrincipalPaid,
                r.InterestDue, r.PrincipalDue, r.LateFeePending, r.PenaltyInterestPending,
                r.Status == "Paid" ? 0m : pending);
        }).ToList().AsReadOnly();
    }
}
