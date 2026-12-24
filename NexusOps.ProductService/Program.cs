using NexusOps.Contracts;
using NexusOps.ProductService.Messaging;
using NexusOps.ProductService.Consumers;
using NexusOps.ProductService.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddProblemDetails();

// Feature 037: rows that only the evaluation needs. Off unless configured.
var fixtures = new EvaluationFixtureSettings(builder.Configuration.GetValue<bool>(EvaluationFixtureData.EnabledKey));
builder.Services.AddSingleton(fixtures);

builder.Services.AddProductServiceBus(builder.Configuration);

var app = builder.Build();

if (fixtures.Enabled)
{
    app.Logger.LogWarning("evaluation_fixtures.enabled This service also answers for made-up evaluation data. Never use this setting in production.");
}

app.UseExceptionHandler();
app.MapDefaultEndpoints();
app.MapProductEndpoints();

app.Run();
