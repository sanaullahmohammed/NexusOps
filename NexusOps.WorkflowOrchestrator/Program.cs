using Microsoft.EntityFrameworkCore;
using NexusOps.WorkflowOrchestrator.Messaging;
using NexusOps.WorkflowOrchestrator.OrderAction;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.AddNpgsqlDbContext<OrderInvestigationDbContext>("workfloworchestrator");
builder.AddNpgsqlDbContext<OrderActionDbContext>("workfloworchestrator");

builder.Services.AddWorkflowOrchestratorBus(builder.Configuration);
builder.Services.AddBusReplies(builder.Configuration);

var app = builder.Build();

// Applies pending EF Core migrations on startup -- Aspire provisions the empty database, but
// nothing else runs `dotnet ef database update` against it. Each saga owns its own migration set
// in its own DbContext (data-model.md); a future saga applies its own migrations independently.
// Order matters here: OrderActionDbContext's own InboxState/OutboxState/OutboxMessage migration
// (feature 006) is a plain, non-idempotent CREATE TABLE, while OrderInvestigationDbContext's
// equivalent migration is CREATE TABLE IF NOT EXISTS (008-order-investigation-outbox research.md
// Decision 4 -- both contexts share these physical tables). Running OrderAction first means it
// always creates them normally; OrderInvestigation's migration then finds them already present and
// no-ops. Should OrderAction ever be deleted (which would also need this file's other OrderAction
// references removed -- see ISSUES.md QUA-7; no such deletion is recorded as having been run),
// OrderInvestigation's migration becomes the one that actually creates the tables -- self-healing
// either way, but only if OrderAction runs first whenever it exists.
using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<OrderActionDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<OrderInvestigationDbContext>().Database.MigrateAsync();
}

// Unlike AgentHost and the domain services, this host structurally cannot do anything without the
// bus, so its readiness is supposed to reflect bus connectivity (research.md Decision 7).
app.MapDefaultEndpoints(includeMassTransitInReadiness: true);

app.Run();
