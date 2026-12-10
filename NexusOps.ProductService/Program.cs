using NexusOps.ProductService.Messaging;
using NexusOps.ProductService.Consumers;
using NexusOps.ProductService.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddProblemDetails();

builder.Services.AddProductServiceBus(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.MapDefaultEndpoints();
app.MapProductEndpoints();

app.Run();
