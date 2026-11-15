namespace CreditSystem.Infrastructure.Workers;

public class ProjectionDispatcherOptions
{
    public int IntervalSeconds { get; set; } = 5;
    public int BatchSize { get; set; } = 100;

    /// <summary>Segundos sin ser visible tras los que un evento bloqueado por una transacción abierta genera advertencia.</summary>
    public int VisibilityWarnAfterSeconds { get; set; } = 30;
}
