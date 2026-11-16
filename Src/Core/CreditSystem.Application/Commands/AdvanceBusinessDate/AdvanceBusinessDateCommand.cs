using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Aggregates.BusinessDay;
using CreditSystem.Domain.Exceptions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Application.Commands.AdvanceBusinessDate;

public record AdvanceBusinessDateCommand : IRequest<AdvanceBusinessDateResponse>
{
    public DateOnly ToDate { get; init; }
    public string Reason { get; init; } = null!;
    public string AdvancedBy { get; init; } = "admin";
}

public record AdvanceBusinessDateResponse(bool Success, DateOnly? PreviousDate, DateOnly? NewDate, string? Error)
{
    public static AdvanceBusinessDateResponse Advanced(DateOnly previous, DateOnly now) => new(true, previous, now, null);
    public static AdvanceBusinessDateResponse Failed(string error) => new(false, null, null, error);
}

public class AdvanceBusinessDateCommandValidator : AbstractValidator<AdvanceBusinessDateCommand>
{
    public AdvanceBusinessDateCommandValidator()
    {
        RuleFor(x => x.ToDate).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

public class AdvanceBusinessDateCommandHandler : IRequestHandler<AdvanceBusinessDateCommand, AdvanceBusinessDateResponse>
{
    private readonly IBusinessDateProvider _provider;
    private readonly IBusinessDayRepository _repository;
    private readonly ILogger<AdvanceBusinessDateCommandHandler> _logger;

    public AdvanceBusinessDateCommandHandler(
        IBusinessDateProvider provider,
        IBusinessDayRepository repository,
        ILogger<AdvanceBusinessDateCommandHandler> logger)
    {
        _provider = provider;
        _repository = repository;
        _logger = logger;
    }

    public async Task<AdvanceBusinessDateResponse> Handle(AdvanceBusinessDateCommand request, CancellationToken ct)
    {
        await _provider.GetAsync(ct); // abre el ámbito si todavía no existe

        var aggregate = await _repository.GetAsync(BusinessDayAggregate.DefaultScope, ct)
            ?? throw new InvalidOperationException("Business day is not open");
        var previous = aggregate.CurrentDate;

        try
        {
            aggregate.AdvanceTo(request.ToDate, request.AdvancedBy, request.Reason);
        }
        catch (DomainException ex)
        {
            _logger.LogWarning("Business date advance rejected: {Error}", ex.Message);
            return AdvanceBusinessDateResponse.Failed(ex.Message);
        }

        await _repository.SaveAsync(aggregate, ct);
        _logger.LogInformation("Business date advanced {From} -> {To} by {By}: {Reason}",
            previous, request.ToDate, request.AdvancedBy, request.Reason);
        return AdvanceBusinessDateResponse.Advanced(previous, aggregate.CurrentDate);
    }
}
