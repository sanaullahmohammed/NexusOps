using NexusOps.Contracts;
using NexusOps.InventoryService.Messaging;
using NexusOps.InventoryService.Consumers;
using NexusOps.InventoryService.Data;
using NexusOps.InventoryService.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<InventoryMutationOverlay>();

// Feature 037: rows that only the evaluation needs. Off unless configured.
var fixtures = new EvaluationFixtureSettings(builder.Configuration.GetValue<bool>(EvaluationFixtureData.EnabledKey));
builder.Services.AddSingleton(fixtures);

builder.Services.AddInventoryServiceBus(builder.Configuration);

var app = builder.Build();

if (fixtures.Enabled)
{
    app.Logger.LogWarning("evaluation_fixtures.enabled This service also answers for made-up evaluation data. Never use this setting in production.");
}

app.UseExceptionHandler();
app.MapDefaultEndpoints();
app.MapInventoryEndpoints();

app.Run();
