# Contract: authentication settings

AgentHost reads two sections ([research.md](../research.md) D1, D5):
- `Authentication:Schemes:Bearer`, which ASP.NET Core's JwtBearer handler binds by itself;
- `CallerAuthentication`, which is new and is this service's own.

Both are validated at startup, and AgentHost refuses to start while either is wrong (FR-004). No setting
turns authentication off in any environment.

## `Authentication:Schemes:Bearer` (bound by the framework)

Configure **exactly one** of the two modes.

**Production: an OIDC issuer.**
```json
{
  "Authentication": {
    "Schemes": {
      "Bearer": {
        "Authority": "https://login.example.com/realms/ops",
        "ValidAudiences": [ "nexusops-agent-host" ]
      }
    }
  }
}
```

**Local development, as `dotnet user-jwts` writes it.** The issuer and audience are committed in
`appsettings.Development.json`. The signing key goes to AgentHost's user secrets.
```json
{
  "Authentication": {
    "Schemes": {
      "Bearer": {
        "ValidAudiences": [ "nexusops-agent-host" ],
        "ValidIssuer": "dotnet-user-jwts",
        "SigningKeys": [ { "Id": "…", "Issuer": "dotnet-user-jwts", "Value": "<base64>", "Length": 32 } ]
      }
    }
  }
}
```

| Key | Mode | Meaning |
|---|---|---|
| `Authority` | production | The issuer's base URL. Metadata and signing keys are discovered from it. It must be `https`, unless `RequireHttpsMetadata` is `false`. The validator checks this at startup, because the handler's own check runs only on the first request |
| `ValidAudiences:n`, or `ValidAudience` | both | At least one. Tokens whose `aud` matches none are refused |
| `ValidIssuer`, or `ValidIssuers:n` | local; optional with `Authority` | Required with `SigningKeys`, and must include every key's `Issuer` |
| `SigningKeys:n:{Id,Issuer,Value,Length}` | local | A symmetric key. `Value` is base64. Written by `dotnet user-jwts` to user secrets, **never** to a tracked file |
| `RequireHttpsMetadata` | production | Framework default `true` |

`MapInboundClaims`, `IncludeErrorDetails` and the claim types are set **in code**, after this section is
bound, so values for them here have no effect (D2).

Environment-variable forms:
- `Authentication__Schemes__Bearer__Authority`;
- `Authentication__Schemes__Bearer__ValidAudiences__0`;
- `Authentication__Schemes__Bearer__ValidIssuer`.

## `CallerAuthentication` (new)

Every key is optional, and its default applies when it is absent. Environment-variable form:
`CallerAuthentication__<Key>`.

```json
{
  "CallerAuthentication": {
    "SubjectClaimType": "sub",
    "NameClaimType": "name",
    "RoleClaimType": "roles",
    "ChatRole": "NexusOps.Chat",
    "ApproverRole": "NexusOps.Approver"
  }
}
```

| Key | Default | Development | Meaning |
|---|---|---|---|
| `SubjectClaimType` | `sub` | `sub` | The claim holding the caller's stable identifier. Matched together with `iss` (D3). **Entra: set `oid`**, because Entra's `sub` differs per client application. Use the same care with any issuer that issues pairwise subjects |
| `NameClaimType` | `name` | `unique_name` | The claim holding a display name. Recorded for audit, never compared |
| `RoleClaimType` | `roles` | `role` | The claim holding role names. Entra emits app roles as `roles`, and `dotnet user-jwts --role` emits `role` |
| `ChatRole` | `NexusOps.Chat` | same | The role that permits chatting and ending one's own session |
| `ApproverRole` | `NexusOps.Approver` | same | The role that permits approving and rejecting |

## The committed `appsettings.Development.json`

The file is tracked, and it must stay byte-identical when a developer runs `dotnet user-jwts create`
(research D18, E2). It is therefore committed in user-jwts' own serialisation:
- 2-space indentation, and arrays expanded one element per line;
- `<` and `>` in the AzureAI placeholders written as the JSON escapes `\u003C` and `\u003E`;
- **no trailing newline**.

Its sections are:
- `AzureAI`, with the existing two placeholders;
- `Authentication:Schemes:Bearer`, with `ValidAudiences` `["nexusops-agent-host"]` and `ValidIssuer`
  `"dotnet-user-jwts"`;
- `CallerAuthentication`, with `RoleClaimType` `"role"` and `NameClaimType` `"unique_name"`.

The exact bytes are the fixed point recorded in E2. Editors must not reformat the file.

## Startup validation

`CallerAuthenticationOptionsValidator` and `ValidateOnStart` report **every** failure in one
`OptionsValidationException`, as `AzureAIOptionsValidator` and `ChatGuardrailOptionsValidator` do. A
value of the form `<…>` counts as missing. Values are never echoed. Each row below names its keys.

| Condition | Message (outline) |
|---|---|
| no audience | `Authentication:Schemes:Bearer:ValidAudiences is required (at least one audience).` |
| neither `Authority` nor `SigningKeys` | `Authentication:Schemes:Bearer needs Authority (an OIDC issuer) or SigningKeys (local development). For local development, run: dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name <your-name> --role NexusOps.Chat --role NexusOps.Approver --valid-for 1d` |
| both `Authority` and `SigningKeys` | `Authentication:Schemes:Bearer must set Authority or SigningKeys, not both: a local signing key must never be trusted next to a production issuer.` |
| `Authority`, or `MetadataAddress` when set, not an absolute `https` URL while `RequireHttpsMetadata` is not `false` | `Authentication:Schemes:Bearer:Authority must be an absolute https URL, unless RequireHttpsMetadata is false.` (`:MetadataAddress` likewise) |
| a `SigningKeys:n` entry without `Issuer` or a base64 `Value` | `Authentication:Schemes:Bearer:SigningKeys:n needs Issuer and a base64 Value.` |
| `SigningKeys` with no `ValidIssuer` or `ValidIssuers` | `Authentication:Schemes:Bearer:ValidIssuer is required with SigningKeys.` |
| a key's `Issuer` not among the valid issuers | `Authentication:Schemes:Bearer:SigningKeys:n:Issuer must be one of the valid issuers; otherwise no key is loaded and every token is refused.` |
| a `CallerAuthentication` key present but blank or a placeholder | `CallerAuthentication:<Key> must not be empty.` |

The framework has the same `https` rule, but applies it only when it first builds the handler's options,
on the first request, not at startup. The validator therefore repeats it, so the mistake stops startup and
is named with every other failure.
