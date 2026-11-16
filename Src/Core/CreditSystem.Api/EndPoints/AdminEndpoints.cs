using CreditSystem.Application.Commands.AdvanceBusinessDate;
using CreditSystem.Application.Job;
using CreditSystem.Application.Queries.GetBusinessDate;
using CreditSystem.Infrastructure.BusinessDate;
using MediatR;
using Microsoft.Extensions.Options;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Aggregates.RevolvingCredit.Events;
using CreditSystem.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace CreditSystem.Api.EndPoints;

public record AdvanceBusinessDateRequest(DateOnly ToDate, string Reason);

public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/admin")
            .WithTags("Admin")
            .WithOpenApi();

        // GET|POST /api/v1/admin/business-date - Fecha contable (D-08)
        group.MapGet("/business-date", GetBusinessDate)
            .WithName("GetBusinessDate")
            .WithSummary("Current business date, advance mode and last advance")
            .Produces(StatusCodes.Status200OK);

        group.MapPost("/business-date/advance", AdvanceBusinessDate)
            .WithName("AdvanceBusinessDate")
            .WithSummary("Advance the business date forward (never backward)")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest);

        // POST /api/admin/jobs/interest-accrual - Ejecutar manualmente
        group.MapPost("/jobs/interest-accrual", RunInterestAccrualJob)
            .WithName("RunInterestAccrualJob")
            .WithSummary("Manually trigger interest accrual job")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status500InternalServerError);

        // POST /api/admin/loans/{id}/accrue-interest - Acumular interés a un préstamo específico
        group.MapPost("/loans/{id:guid}/accrue-interest", AccrueInterestForLoan)
            .WithName("AccrueInterestForLoan")
            .WithSummary("Manually accrue interest for a specific loan")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
        
        group.MapPost("/jobs/payment-missed", RunPaymentMissedJob)
            .WithName("RunPaymentMissedJob")
            .WithSummary("Manually trigger payment missed detection job")
            .Produces(StatusCodes.Status200OK);
        
        // POST /api/admin/jobs/revolving-interest-accrual
        group.MapPost("/jobs/revolving-interest-accrual", RunRevolvingInterestAccrualJob)
            .WithName("RunRevolvingInterestAccrualJob")
            .WithSummary("Manually trigger revolving interest accrual job")
            .Produces(StatusCodes.Status200OK);

// POST /api/admin/jobs/statement-generation
        group.MapPost("/jobs/statement-generation", RunStatementGenerationJob)
            .WithName("RunStatementGenerationJob")
            .WithSummary("Manually trigger statement generation job")
            .Produces(StatusCodes.Status200OK);

// POST /api/admin/jobs/revolving-payment-missed
        group.MapPost("/jobs/revolving-payment-missed", RunRevolvingPaymentMissedJob)
            .WithName("RunRevolvingPaymentMissedJob")
            .WithSummary("Manually trigger revolving payment missed job")
            .Produces(StatusCodes.Status200OK);

// POST /api/admin/revolving-credits/{id}/accrue-interest
        group.MapPost("/revolving-credits/{id:guid}/accrue-interest", AccrueInterestForCreditLine)
            .WithName("AccrueInterestForCreditLine")
            .WithSummary("Manually accrue interest for a specific credit line")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

// POST /api/admin/revolving-credits/{id}/generate-statement
        group.MapPost("/revolving-credits/{id:guid}/generate-statement", GenerateStatementForCreditLine)
            .WithName("GenerateStatementForCreditLine")
            .WithSummary("Manually generate statement for a specific credit line")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
    }
    
    private static async Task<IResult> GetBusinessDate(
        [FromServices] IMediator mediator,
        [FromServices] IOptions<BusinessDateOptions> options,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetBusinessDateQuery(), cancellationToken);
        return Results.Ok(new
        {
            BusinessDate = result.CurrentDate,
            AdvanceMode = options.Value.AdvanceMode.ToString(),
            CutoffUtcOffsetHours = options.Value.CutoffUtcOffsetHours,
            LastAdvance = result.LastAdvance
        });
    }

    private static async Task<IResult> AdvanceBusinessDate(
        [FromBody] AdvanceBusinessDateRequest request,
        HttpContext httpContext,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var by = httpContext.Request.Headers.TryGetValue("X-User-Id", out var uid) && !string.IsNullOrWhiteSpace(uid)
            ? uid.ToString()
            : "admin";

        var result = await mediator.Send(new AdvanceBusinessDateCommand
        {
            ToDate = request.ToDate,
            Reason = request.Reason,
            AdvancedBy = by
        }, cancellationToken);

        return result.Success
            ? Results.Ok(new { PreviousDate = result.PreviousDate, BusinessDate = result.NewDate })
            : Results.BadRequest(new { Error = result.Error });
    }

    private static async Task<IResult> RunPaymentMissedJob(
        [FromServices] IPaymentMissedJob job,
        CancellationToken cancellationToken)
    {
        await job.ExecuteAsync(cancellationToken);
        return Results.Ok(new { Message = "Payment missed job completed" });
    }

    private static async Task<IResult> RunInterestAccrualJob(
        [FromServices] IInterestAccrualJob job,
        CancellationToken cancellationToken)
    {
        await job.ExecuteAsync(cancellationToken);
        return Results.Ok(new { Message = "Interest accrual job completed" });
    }

    private static async Task<IResult> AccrueInterestForLoan(
        Guid id,
        [FromServices] ILoanContractRepository repository,
        CancellationToken cancellationToken)
    {
        var aggregate = await repository.GetByIdAsync(id, cancellationToken);

        if (aggregate == null)
            return Results.NotFound();

        // D-08: el devengo usa la fecha contable (la que el repositorio fijó al cargar), no el reloj del sistema.
        var asOf = aggregate.BusinessDate.Date;
        var periodStart = aggregate.State.LastInterestAccrualDate?.Date
            ?? aggregate.State.DisbursedAt?.Date
            ?? asOf.AddDays(-1);
        var statusBefore = aggregate.State.Status;

        if (!aggregate.TryAccrueInterest(asOf))
        {
            var reason = statusBefore != CreditSystem.Domain.Enums.ContractStatus.Active
                ? $"El préstamo no está Active (estado: {statusBefore})"
                : aggregate.State.CurrentBalance.Amount <= 0
                    ? "El préstamo no tiene saldo"
                    : $"Ya devengado hasta {periodStart:yyyy-MM-dd}; la fecha contable es {asOf:yyyy-MM-dd}";

            return Results.Ok(new
            {
                LoanId = id,
                Skipped = true,
                Reason = reason,
                BusinessDate = asOf,
                AccruedInterest = aggregate.State.AccruedInterest.Amount
            });
        }

        await repository.SaveAsync(aggregate, cancellationToken);

        return Results.Ok(new
        {
            LoanId = id,
            Skipped = false,
            AccruedInterest = aggregate.State.AccruedInterest.Amount,
            PeriodStart = periodStart,
            PeriodEnd = asOf,
            BusinessDate = asOf
        });
    }

    private static async Task<IResult> RunRevolvingInterestAccrualJob(
    [FromServices] IRevolvingInterestAccrualJob job,
    CancellationToken cancellationToken)
{
    await job.ExecuteAsync(cancellationToken);
    return Results.Ok(new { Message = "Revolving interest accrual job completed" });
}

private static async Task<IResult> RunStatementGenerationJob(
    [FromServices] IStatementGenerationJob job,
    CancellationToken cancellationToken)
{
    await job.ExecuteAsync(cancellationToken);
    return Results.Ok(new { Message = "Statement generation job completed" });
}

private static async Task<IResult> RunRevolvingPaymentMissedJob(
    [FromServices] IRevolvingPaymentMissedJob job,
    CancellationToken cancellationToken)
{
    await job.ExecuteAsync(cancellationToken);
    return Results.Ok(new { Message = "Revolving payment missed job completed" });
}

private static async Task<IResult> AccrueInterestForCreditLine(
    Guid id,
    [FromServices] IRevolvingCreditRepository repository,
    CancellationToken cancellationToken)
{
    var aggregate = await repository.GetByIdAsync(id, cancellationToken);

    if (aggregate == null)
        return Results.NotFound();

    // D-08: fecha contable, no reloj del sistema; idempotente por fecha como el job.
    var asOf = aggregate.BusinessDate.Date;
    var periodStart = aggregate.State.LastInterestAccrualDate?.Date
        ?? aggregate.State.ActivatedAt?.Date
        ?? asOf.AddDays(-1);

    if (!aggregate.TryAccrueInterest(asOf))
    {
        return Results.Ok(new
        {
            CreditLineId = id,
            Skipped = true,
            Reason = $"Sin interés por devengar (saldo cero, línea no activa o ya devengado hasta {periodStart:yyyy-MM-dd}); la fecha contable es {asOf:yyyy-MM-dd}",
            BusinessDate = asOf,
            AccruedInterest = aggregate.State.AccruedInterest.Amount
        });
    }

    await repository.SaveAsync(aggregate, cancellationToken);

    return Results.Ok(new
    {
        CreditLineId = id,
        Skipped = false,
        AccruedInterest = aggregate.State.AccruedInterest.Amount,
        PeriodStart = periodStart,
        PeriodEnd = asOf,
        BusinessDate = asOf
    });
}

private static async Task<IResult> GenerateStatementForCreditLine(
    Guid id,
    [FromServices] IRevolvingCreditRepository repository,
    CancellationToken cancellationToken)
{
    var aggregate = await repository.GetByIdAsync(id, cancellationToken);

    if (aggregate == null)
        return Results.NotFound();

    try
    {
        aggregate.GenerateStatement(aggregate.BusinessDate);
    }
    catch (DomainException ex)
    {
        return Results.BadRequest(new { Error = ex.Message });
    }

    var events = aggregate.UncommittedEvents.ToList();
    await repository.SaveAsync(aggregate, cancellationToken);

    var statementEvent = events.OfType<StatementGenerated>().First();

    return Results.Ok(new
    {
        CreditLineId = id,
        StatementId = statementEvent.StatementId,
        StatementDate = statementEvent.StatementDate,
        DueDate = statementEvent.DueDate,
        NewBalance = statementEvent.NewBalance.Amount,
        MinimumPayment = statementEvent.MinimumPayment.Amount
    });
}
}