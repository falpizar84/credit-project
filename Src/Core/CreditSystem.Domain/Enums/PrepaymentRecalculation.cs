namespace CreditSystem.Domain.Enums;

/// <summary>Qué se recalcula del plan cuando un pago abona a capital más allá de lo exigible.</summary>
public enum PrepaymentRecalculation
{
    /// <summary>La cuota se mantiene y se eliminan las últimas cuotas (por defecto).</summary>
    ReduceTerm,

    /// <summary>El plazo se mantiene y baja el monto de las cuotas restantes.</summary>
    ReduceInstallment
}
