using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Aggregates.BusinessDay;
using CreditSystem.Infrastructure.EventStore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CreditSystem.Infrastructure.BusinessDate;

public class BusinessDateProvider : IBusinessDateProvider
{
    private readonly IBusinessDayRepository _repository;
    private readonly BusinessDateCache _cache;
    private readonly BusinessDateOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<BusinessDateProvider> _logger;

    public BusinessDateProvider(
        IBusinessDayRepository repository,
        BusinessDateCache cache,
        IOptions<BusinessDateOptions> options,
        TimeProvider time,
        ILogger<BusinessDateProvider> logger)
    {
        _repository = repository;
        _cache = cache;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    public async Task<DateOnly> GetAsync(CancellationToken ct = default)
    {
        if (_cache.TryGet(out var cached))
            return cached;

        var aggregate = await _repository.GetAsync(BusinessDayAggregate.DefaultScope, ct);

        if (aggregate is null)
        {
            var today = SystemClockDate.Today(_time, _options);
            try
            {
                aggregate = BusinessDayAggregate.Open(BusinessDayAggregate.DefaultScope, today);
                await _repository.SaveAsync(aggregate, ct);
                _logger.LogInformation("Business day opened for scope {Scope} at {Date}", BusinessDayAggregate.DefaultScope, today);
            }
            catch (ConcurrencyException)
            {
                // Otra instancia abrió el ámbito primero: se relee y se usa su fecha.
                aggregate = await _repository.GetAsync(BusinessDayAggregate.DefaultScope, ct)
                    ?? throw new InvalidOperationException("Business day could not be opened");
            }
        }

        _cache.Set(aggregate.CurrentDate, TimeSpan.FromSeconds(_options.CacheSeconds));
        return aggregate.CurrentDate;
    }
}

/// <summary>Fecha de calendario según el reloj real y la hora de corte configurada (medianoche local).</summary>
public static class SystemClockDate
{
    public static DateOnly Today(TimeProvider time, BusinessDateOptions options) =>
        DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime.AddHours(options.CutoffUtcOffsetHours));
}
