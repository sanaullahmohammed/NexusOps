using NexusOps.AppHost;
using NexusOps.Contracts.Bus;

var builder = DistributedApplication.CreateBuilder(args);

// A snapshot one second after a change, in place of the 60 s that WithDataVolume sets (feature 043 D3). The
// signal to stop never reaches Redis here: the container's first process is a shell, so Docker ends it by force
// after 10 s, and what was not saved is lost. Two warnings:
//  - never switch on the append-only file with an argument. Redis then starts EMPTY over an existing volume;
//  - this line has to come after WithDataVolume, which sets its own interval.
var redis = builder.AddRedis("redis")
    .WithDataVolume()
    .WithPersistence(TimeSpan.FromSeconds(1), 1);

var rabbitmq = builder.AddRabbitMQ("rabbitmq")
    .WithManagementPlugin()
    .WithDataVolume();

var postgres = builder.AddPostgres("postgres")
    .WithDataVolume();

var workflowOrchestratorDb = postgres.AddDatabase("workfloworchestrator");

var orderService = builder.AddProject<Projects.NexusOps_OrderService>("order-service")
    .WithHttpHealthCheck("/health")
    .WaitFor(rabbitmq);

var inventoryService = builder.AddProject<Projects.NexusOps_InventoryService>("inventory-service")
    .WithHttpHealthCheck("/health")
    .WaitFor(rabbitmq);

var productService = builder.AddProject<Projects.NexusOps_ProductService>("product-service")
    .WithHttpHealthCheck("/health")
    .WaitFor(rabbitmq);

var workflowOrchestrator = builder.AddProject<Projects.NexusOps_WorkflowOrchestrator>("workflow-orchestrator")
    .WithHttpHealthCheck("/health")
    .WithReference(workflowOrchestratorDb)
    .WaitFor(rabbitmq)
    .WaitFor(workflowOrchestratorDb);

// Minimal Node.js/TypeScript/amqplib consumer (feature 006) — logs a simulated email for every
// OrderActionSaga terminal outcome. No build step: Node 24's native TypeScript support runs
// src/index.ts directly (research.md Decision 10).
var notificationService = builder.AddNodeApp("notification-service", "../notification-service", "src/index.ts")
    .WithNpm()
    .WithHttpEndpoint(env: "PORT")
    .WithHttpHealthCheck("/health")
    .WaitFor(rabbitmq);

var agentHost = builder.AddProject<Projects.NexusOps_AgentHost>("agent-host")
    .WithHttpHealthCheck("/health")
    .WithExternalHttpEndpoints()
    .WithReference(orderService)
    .WithReference(inventoryService)
    .WithReference(productService)
    .WithReference(redis)
    .WaitFor(orderService)
    .WaitFor(inventoryService)
    .WaitFor(productService)
    .WaitFor(redis)
    .WaitFor(rabbitmq);

// Feature 028: no project references rabbitmq itself (its admin user stays with Aspire's health check
// and the operator). Each bus participant gets a RabbitMQ user of its own, with only the rights the
// bus declaration gives it, and reads it as ConnectionStrings:rabbitmq. Each project above keeps its
// own WaitFor(rabbitmq).
BusWiring.ConfigureBusIdentities(builder, rabbitmq, new Dictionary<string, IResourceBuilder<IResourceWithEnvironment>>
{
    [BusParticipant.OrderService] = orderService,
    [BusParticipant.InventoryService] = inventoryService,
    [BusParticipant.ProductService] = productService,
    [BusParticipant.WorkflowOrchestrator] = workflowOrchestrator,
    [BusParticipant.NotificationService] = notificationService,
    [BusParticipant.AgentHost] = agentHost,
});

var server = builder.AddProject<Projects.NexusOps_Server>("server")
    .WithHttpHealthCheck("/health")
    .WithExternalHttpEndpoints();

var webfrontend = builder.AddViteApp("webfrontend", "../frontend")
    .WithHttpHealthCheck("/")
    .WithReference(server)
    .WaitFor(server);

server.PublishWithContainerFiles(webfrontend, "wwwroot");

builder.Build().Run();
