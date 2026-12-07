# Quickstart: verifying 013

```bash
dotnet test NexusOps.deployable.slnf          # new tests are credential-free
dotnet build NexusOps.IntegrationTests        # compile-only

# Fail-fast, no credentials (Production env: no user secrets, AzureAI absent)
ASPNETCORE_ENVIRONMENT=Production ConnectionStrings__redis=localhost:6379 \
  ConnectionStrings__rabbitmq=amqp://guest:guest@localhost:5672 \
  dotnet run --project NexusOps.AgentHost --no-launch-profile
# expect: exits at startup (non-zero) naming AzureAI:Endpoint, AzureAI:DeploymentName, AzureAI:ApiKey.
# NOTE: if AZURE_AI_FOUNDRY_API_KEY is set in your shell, it legitimately supplies ApiKey via the
# fallback and only Endpoint/DeploymentName are named; prefix with `env -u AZURE_AI_FOUNDRY_API_KEY` to see all three.

# Placeholder in Development, overridden via env var
ASPNETCORE_ENVIRONMENT=Development AzureAI__Endpoint="<your-endpoint>" … dotnet run --project NexusOps.AgentHost --no-launch-profile
# expect: exits naming AzureAI:Endpoint
```

Valid setup: set `AzureAI__Endpoint`, `AzureAI__DeploymentName`, `AzureAI__ApiKey` (or user-secrets / `AZURE_AI_FOUNDRY_API_KEY`).
