using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Aggregates.BusinessDay;
using MediatR;

namespace CreditSystem.Application.Queries.GetBusinessDate;

public record GetBusinessDateQuery : IRequest<BusinessDateResponse>;

public record BusinessDateResponse(DateOnly CurrentDate, BusinessDateAdvance? LastAdvance);

public class GetBusinessDateQueryHandler : IRequestHandler<GetBusinessDateQuery, BusinessDateResponse>
{
    private readonly IBusinessDateProvider _provider;
    private readonly IBusinessDayRepository _repository;

    public GetBusinessDateQueryHandler(IBusinessDateProvider provider, IBusinessDayRepository repository)
    {
        _provider = provider;
        _repository = repository;
    }

    public async Task<BusinessDateResponse> Handle(GetBusinessDateQuery request, CancellationToken ct)
    {
        await _provider.GetAsync(ct);
        var aggregate = await _repository.GetAsync(BusinessDayAggregate.DefaultScope, ct)
            ?? throw new InvalidOperationException("Business day is not open");
        return new BusinessDateResponse(aggregate.CurrentDate, aggregate.State.LastAdvance);
    }
}
