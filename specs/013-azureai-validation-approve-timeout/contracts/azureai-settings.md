# Contract: Azure AI settings

| Setting | appsettings key | Env var (standard binding) | Notes |
|---|---|---|---|
| Endpoint | `AzureAI:Endpoint` | `AzureAI__Endpoint` | absolute http(s) URI |
| Deployment | `AzureAI:DeploymentName` | `AzureAI__DeploymentName` | |
| API key | `AzureAI:ApiKey` | `AzureAI__ApiKey`, or the fallback alias `AZURE_AI_FOUNDRY_API_KEY` (documented CI/container path) | never in tracked files; user-secrets locally |

**Startup behaviour**: any missing / whitespace / `<…>` value, or non-http(s) Endpoint → host start fails with `OptionsValidationException`; message names every offending key (e.g. `AzureAI:Endpoint`, `AzureAI:DeploymentName`, `AzureAI:ApiKey`), never the key's value.

**Message format (exact)**:
- `AzureAI:Endpoint is required (missing or placeholder).` / `AzureAI:Endpoint must be an absolute http or https URL.` (the raw value is parsed as `System.Uri` does)
- `AzureAI:DeploymentName is required (missing or placeholder).`
- `AzureAI:ApiKey is required (missing or placeholder; set AzureAI__ApiKey, user-secrets, or the AZURE_AI_FOUNDRY_API_KEY fallback).`
