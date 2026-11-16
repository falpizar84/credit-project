using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Infrastructure.BusinessDate;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace CreditSystem.Infrastructure.HealthChecks;

/// <summary>
/// Avisa (Degraded) cuando la fecha contable se atrasa respecto al reloj fuera del modo Manual: significa que el
/// avance no está ocurriendo y los jobs de devengo y mora corren con una fecha vieja.
/// </summary>
public class BusinessDateHealthCheck : IHealthCheck
{
    private readonly IBusinessDateProvider _provider;
    private readonly IOptions<BusinessDateOptions> _options;
    private readonly TimeProvider _time;

    public BusinessDateHealthCheck(IBusinessDateProvider provider, IOptions<BusinessDateOptions> options, TimeProvider time)
    {
        _provider = provider;
        _options = options;
        _time = time;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var options = _options.Value;
            var current = await _provider.GetAsync(cancellationToken);

            if (options.AdvanceMode == BusinessDateAdvanceMode.Manual)
                return HealthCheckResult.Healthy($"Business date {current:yyyy-MM-dd} (manual mode)");

            var lag = SystemClockDate.Today(_time, options).DayNumber - current.DayNumber;
            return lag >= options.LagWarnDays
                ? HealthCheckResult.Degraded($"Business date {current:yyyy-MM-dd} is {lag} day(s) behind the system clock")
                : HealthCheckResult.Healthy($"Business date {current:yyyy-MM-dd}");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Failed to read the business date", ex);
        }
    }
}
