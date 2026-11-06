using Asp.Versioning;
using Crm.Application;
using Crm.Domain.Abstractions.Persistence;
using Crm.Infrastructure.Adapters.Outbound.EntityFramework;
using Crm.Infrastructure.Adapters.Outbound.EntityFramework.Repositories;
using Crm.WebApi.Endpoints;
using Crm.WebApi.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Crm.Tests.Api;

/// <summary>
/// Host HTTP en memoria con los endpoints reales del RiskEngine, MediatR (validación incluida), EF y PostgreSQL real.
/// Replica el versionado <c>api/v1</c> de Program.cs y omite mensajería, outbox y telemetría.
/// </summary>
internal sealed class RiskEngineApiHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    public HttpClient Client { get; }
    public IServiceProvider Services => _app.Services;

    private RiskEngineApiHost(WebApplication app)
    {
        _app = app;
        Client = app.GetTestClient();
    }

    public static async Task<RiskEngineApiHost> StartAsync(string connectionString)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        var dataSourceBuilder = new NpgsqlDataSourceBuilder(connectionString);
        dataSourceBuilder.EnableDynamicJson();
        var dataSource = dataSourceBuilder.Build();

        builder.Services.AddApplication();
        builder.Services.AddDbContext<CrmDbContext>(o => o
            .UseNpgsql(dataSource)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));
        builder.Services.AddScoped<IRiskRulesRepository, RiskRulesRepository>();
        builder.Services.AddScoped<IRiskMatrixRepository, RiskMatrixRepository>();
        builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
        builder.Services.AddApiVersionExtension();
        builder.Services.AddProblemDetails();

        // Solo los endpoints del RiskEngine: el resto necesita auth y mensajería que no forman parte de este alcance.
        var endpointTypes = typeof(IEndpoint).Assembly.DefinedTypes
            .Where(t => t is { IsAbstract: false, IsInterface: false }
                        && t.IsAssignableTo(typeof(IEndpoint))
                        && t.Namespace == "Crm.WebApi.Endpoints.RiskEngine");
        foreach (var type in endpointTypes)
            builder.Services.AddTransient(typeof(IEndpoint), type);

        var app = builder.Build();

        var apiVersionSet = app.NewApiVersionSet()
            .HasApiVersion(new ApiVersion(1))
            .ReportApiVersions()
            .Build();
        app.MapEndpoints(app.MapGroup("api/v{version:apiVersion}").WithApiVersionSet(apiVersionSet));
        app.UseExceptionHandler();

        await app.StartAsync();
        return new RiskEngineApiHost(app);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }
}
