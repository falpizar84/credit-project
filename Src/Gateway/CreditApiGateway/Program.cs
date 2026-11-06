using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var app = builder.Build();

app.MapReverseProxy();

app.MapScalarApiReference(options =>
{
    options.Title = "Credit API Gateway";
    options.AddDocument("credit", "Credit System", "/swagger/credit/v1/swagger.json", isDefault: true);
    options.AddDocument("crm", "CRM", "/swagger/crm/v1/swagger.json");
});

app.Run();
