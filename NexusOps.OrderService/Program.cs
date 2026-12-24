using NexusOps.Contracts;
using NexusOps.OrderService.Messaging;
using NexusOps.OrderService.Consumers;
using NexusOps.OrderService.Data;
using NexusOps.OrderService.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddProblemDetails();

// Endpoints resolve "today" once per request through TimeProvider and pass it to the seed, so
// date-derived values stay plausible over time and stay deterministic under test.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<OrderMutationOverlay>();

// Feature 037: rows that only the evaluation needs. Off unless configured.
var fixtures = new EvaluationFixtureSettings(builder.Configuration.GetValue<bool>(EvaluationFixtureData.EnabledKey));
builder.Services.AddSingleton(fixtures);

builder.Services.AddOrderServiceBus(builder.Configuration);

var app = builder.Build();

if (fixtures.Enabled)
{
    app.Logger.LogWarning("evaluation_fixtures.enabled This service also answers for made-up evaluation data. Never use this setting in production.");
}

app.UseExceptionHandler();
app.MapDefaultEndpoints();
app.MapOrderEndpoints();

app.Run();
