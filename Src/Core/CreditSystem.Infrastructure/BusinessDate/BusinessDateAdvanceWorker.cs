using CreditSystem.Domain.Aggregates.BusinessDay;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CreditSystem.Infrastructure.BusinessDate;

/// <summary>
/// Transitorio (D-08): mientras no exista el cierre diario, en modo FollowSystemClock avanza la fecha contable un día
/// por evento hasta alcanzar la fecha del reloj tras el corte. Retirar cuando business-day-and-eod orqueste el avance.
/// </summary>
public class BusinessDateAdvanceWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BusinessDateOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<BusinessDateAdvanceWorker> _logger;

    public BusinessDateAdvanceWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<BusinessDateOptions> options,
        TimeProvider time,
        ILogger<BusinessDateAdvanceWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.AdvanceMode != BusinessDateAdvanceMode.FollowSystemClock)
        {
            _logger.LogInformation("Business date advance mode is {Mode}: worker idle", _options.AdvanceMode);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await AdvanceToSystemDateAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Business date advance worker failed");
            }

            try { await Task.Delay(TimeSpan.FromSeconds(_options.WorkerIntervalSeconds), stoppingToken); }
            catch (OperationCanceledException) { }
        }
    }

    public async Task AdvanceToSystemDateAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>();
        var repository = scope.ServiceProvider.GetRequiredService<IBusinessDayRepository>();

        await provider.GetAsync(ct); // garantiza que el ámbito esté abierto
        var target = SystemClockDate.Today(_time, _options);

        // Una vuelta por día pendiente: cada avance es un evento y la concurrencia optimista deja pasar a una instancia.
        while (true)
        {
            var aggregate = await repository.GetAsync(BusinessDayAggregate.DefaultScope, ct);
            if (aggregate is null || aggregate.CurrentDate >= target)
                return;

            var next = aggregate.CurrentDate.AddDays(1);
            aggregate.AdvanceTo(next, "system", "Avance automático: la fecha del reloj superó la fecha contable (FollowSystemClock)");
            try
            {
                await repository.SaveAsync(aggregate, ct);
                _logger.LogInformation("Business date advanced to {Date}", next);
            }
            catch (EventStore.ConcurrencyException)
            {
                _logger.LogInformation("Another instance advanced the business date first");
            }
        }
    }
}
