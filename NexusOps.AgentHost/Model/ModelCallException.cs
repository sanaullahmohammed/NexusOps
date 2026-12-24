namespace NexusOps.AgentHost.Model;

/// <summary>
/// A call to the model failed (feature 043). It carries the kind and the status only. The original exception
/// is left out on purpose, also as an inner one: its text quotes the provider, and the provider can quote
/// the prompt (research D5).
/// </summary>
public sealed class ModelCallException(ModelFailure failure) : Exception($"The call to the model failed: {failure.Kind}.")
{
    public ModelFailure Failure { get; } = failure;
}
