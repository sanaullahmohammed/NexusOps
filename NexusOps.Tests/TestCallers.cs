using NexusOps.Contracts.Identity;
using NexusOps.Tests.AgentHost.Authentication;

namespace NexusOps.Tests;

/// <summary>
/// Four distinct callers for tests of feature 025, all from the one issuer the test tokens use. The
/// subject and the display name are each person's name in lower case.
/// </summary>
public static class TestCallers
{
    public static readonly CallerIdentity Alice = new(TestJwt.Issuer, "alice", "alice");
    public static readonly CallerIdentity Bob = new(TestJwt.Issuer, "bob", "bob");
    public static readonly CallerIdentity Carol = new(TestJwt.Issuer, "carol", "carol");
    public static readonly CallerIdentity Dave = new(TestJwt.Issuer, "dave", "dave");
}
