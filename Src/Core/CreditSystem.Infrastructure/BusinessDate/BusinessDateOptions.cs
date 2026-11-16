namespace CreditSystem.Infrastructure.BusinessDate;

public enum BusinessDateAdvanceMode
{
    /// <summary>La fecha contable solo avanza por el endpoint administrativo.</summary>
    Manual,

    /// <summary>
    /// Transitorio hasta <c>business-day-and-eod</c>: un worker avanza la fecha cuando el reloj real cruza el corte,
    /// un día por evento. Se retira cuando el cierre diario orqueste el avance.
    /// </summary>
    FollowSystemClock
}

public class BusinessDateOptions
{
    public BusinessDateAdvanceMode AdvanceMode { get; set; } = BusinessDateAdvanceMode.FollowSystemClock;

    /// <summary>Desplazamiento respecto a UTC de la hora de corte (medianoche local). Costa Rica = -6.</summary>
    public int CutoffUtcOffsetHours { get; set; } = -6;

    /// <summary>Cada cuánto revisa el worker si debe avanzar.</summary>
    public int WorkerIntervalSeconds { get; set; } = 60;

    /// <summary>Vigencia de la caché en memoria de la fecha (segundos). El avance local la invalida.</summary>
    public int CacheSeconds { get; set; } = 5;

    /// <summary>Días de atraso a partir de los cuales el health check avisa (modo distinto de Manual).</summary>
    public int LagWarnDays { get; set; } = 1;
}
