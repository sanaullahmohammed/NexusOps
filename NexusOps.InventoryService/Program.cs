using NexusOps.InventoryService.Messaging;
using NexusOps.InventoryService.Consumers;
using NexusOps.InventoryService.Data;
using NexusOps.InventoryService.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<InventoryMutationOverlay>();

builder.Services.AddInventoryServiceBus(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.MapDefaultEndpoints();
app.MapInventoryEndpoints();

app.Run();
