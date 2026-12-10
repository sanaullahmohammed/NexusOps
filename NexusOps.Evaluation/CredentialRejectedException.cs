using System.Net;

namespace NexusOps.Evaluation;

/// <summary>Thrown when AgentHost refuses a chat for its credential (<c>401</c> not accepted, <c>403</c>
/// lacking the chat role). It stops the run: every later case would be refused the same way.</summary>
public sealed class CredentialRejectedException(HttpStatusCode statusCode)
    : Exception($"AgentHost refused the bearer token with status {(int)statusCode}.")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}
