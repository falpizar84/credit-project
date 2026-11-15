using CreditSystem.Application.Behaviors;
using CreditSystem.Application.Configuration;
using CreditSystem.Application.Job;
using CreditSystem.Domain.Services;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CreditSystem.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
        => services.AddMediatRConfiguration()
                    .AddJobsConfiguration()
                    .AddConfigurationService(configuration);
    

    private static IServiceCollection AddMediatRConfiguration(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        // MediatR
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(assembly));

        // FluentValidation
        services.AddValidatorsFromAssembly(assembly);

        // Behaviors
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));

        return services;
    }

    private static IServiceCollection AddJobsConfiguration(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IInterestAccrualJob, InterestAccrualJob>();
        services.AddScoped<IPaymentMissedJob, PaymentMissedJob>();
        
        services.AddScoped<IRevolvingInterestAccrualJob, RevolvingInterestAccrualJob>();
        services.AddScoped<IStatementGenerationJob, StatementGenerationJob>();
        services.AddScoped<IRevolvingPaymentMissedJob, RevolvingPaymentMissedJob>();
        services.AddScoped<IRiskClassificationJob, RiskClassificationJob>();
        services.AddScoped<RiskClassificationService>();
        return services;
    }

    private static IServiceCollection AddConfigurationService(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LateFeeConfiguration>(
            configuration.GetSection("LateFee"));
        
        services.Configure<RevolvingLateFeeConfiguration>(
            configuration.GetSection("RevolvingLateFee"));

        return services;
    }
}