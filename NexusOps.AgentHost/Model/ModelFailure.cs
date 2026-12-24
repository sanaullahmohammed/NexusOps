using System.ClientModel;
using System.Text.Json;

namespace NexusOps.AgentHost.Model;

/// <summary>Why a call to the model failed (feature 043 FR-009, data-model.md): the kind, and the status code if there is one.</summary>
/// <param name="Kind">One of the constants of <see cref="ModelFailure"/>.</param>
/// <param name="Status">The provider's HTTP status, or null if it sent none.</param>
public sealed record ModelFailure(string Kind, int? Status = null)
{
    /// <summary>The provider answered with an error status.</summary>
    public const string Refused = "refused";

    /// <summary>The provider refused this prompt, for its content or its length. It says nothing about the model.</summary>
    public const string PromptRefused = "prompt_refused";

    /// <summary>No connection: the name was not found, the connection was refused, or it could not be secured.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>No answer within the time limit.</summary>
    public const string NoAnswer = "no_answer";

    /// <summary>The connection ended before the answer was complete.</summary>
    public const string BrokenOff = "broken_off";

    /// <summary>An answer that the provider itself marks as failed, or that cannot be read.</summary>
    public const string Failed = "failed";

    /// <summary>
    /// The only place that turns an exception of the model's client into a kind. It reads types and codes,
    /// and never a message: the provider's text can quote the prompt (research D5).
    /// </summary>
    public static ModelFailure From(Exception exception)
    {
        // After several tries the client throws all their exceptions together. The last one is the reason it gave up.
        while (exception is AggregateException { InnerExceptions: [.., var last] })
        {
            exception = last;
        }

        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case ClientResultException { Status: > 0 } refused:
                    return new(IsAboutThePrompt(refused) ? PromptRefused : Refused, refused.Status);
                case HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                    or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError }:
                    return new(Unreachable);
                case IOException:
                    return new(BrokenOff);
                case OperationCanceledException or TimeoutException:
                    return new(NoAnswer);
            }
        }

        return new(Failed);
    }

    private static bool IsAboutThePrompt(ClientResultException refused)
    {
        if (refused.Status != 400 || refused.GetRawResponse()?.Content is not { } body)
        {
            return false;
        }

        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String
                && code.GetString() is ("content_filter" or "context_length_exceeded");
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
