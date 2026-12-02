namespace CreditSystem.Domain.Enums;

/// <summary>Estado de una cuota del plan: pendiente, con abonos parciales, pagada o vencida sin cubrir.</summary>
public enum InstallmentStatus
{
    Pending,
    Partial,
    Paid,
    PastDue
}
