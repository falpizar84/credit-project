namespace CreditSystem.Tests.Application.Jobs;

/// <summary>Reloj controlable para pruebas de jobs que dependen de la fecha.</summary>
public sealed class FixedTimeProvider : TimeProvider, CreditSystem.Domain.Abstractions.Services.IBusinessDateProvider
{
    private DateTimeOffset _now;

    public FixedTimeProvider(DateTime utcNow) => _now = new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));

    public void Set(DateTime utcNow) => _now = new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));

    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>La fecha contable de las pruebas de jobs es la fecha del reloj fijo.</summary>
    public Task<DateOnly> GetAsync(CancellationToken ct = default) => Task.FromResult(DateOnly.FromDateTime(_now.UtcDateTime));
}
