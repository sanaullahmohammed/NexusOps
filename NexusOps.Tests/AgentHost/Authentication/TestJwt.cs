using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NexusOps.Contracts.Identity;
using Xunit;

namespace NexusOps.Tests.AgentHost.Authentication;

/// <summary>
/// How a test presents itself to AgentHost (feature 025, research D16): <see cref="None"/> sends no
/// <c>Authorization</c> header, <see cref="Bearer"/> sends that token.
/// </summary>
public sealed record TestCredential(string? Token)
{
    /// <summary>No <c>Authorization</c> header at all.</summary>
    public static TestCredential None { get; } = new((string?)null);

    /// <summary><c>Authorization: Bearer {token}</c>.</summary>
    public static TestCredential Bearer(string token) => new(token);
}

/// <summary>
/// The invalid credentials of research E1. Each one must get the same 401, and nothing else may run.
/// </summary>
public enum InvalidCredential
{
    /// <summary>No header.</summary>
    Missing,

    /// <summary>The text <c>not-a-jwt</c>.</summary>
    Malformed,

    /// <summary>A token with <c>alg: none</c>.</summary>
    Unsigned,

    /// <summary>Signed by a key the host does not know.</summary>
    WrongKey,

    /// <summary><c>iss</c> is <c>someone-else</c>.</summary>
    WrongIssuer,

    /// <summary><c>aud</c> is <c>someone-else</c>.</summary>
    WrongAudience,

    /// <summary>Expired ten minutes ago, which is past the five-minute clock skew.</summary>
    Expired,

    /// <summary>Valid in every way but carries no <c>sub</c>.</summary>
    NoSubject
}

/// <summary>The role names the test tokens carry, as the default settings name them.</summary>
public static class Roles
{
    public const string Chat = "NexusOps.Chat";
    public const string Approver = "NexusOps.Approver";
}

/// <summary>
/// Real bearer tokens for offline tests (feature 025, research D16): settings in exactly the shape
/// <c>dotnet user-jwts</c> writes, and tokens minted with a random per-process key and signed the way
/// the handler expects. The real handler validates them, so a misconfigured default can't hide
/// behind a fake. There is no authority, so there is no network, and no secret in the repository.
/// </summary>
public static class TestJwt
{
    public const string Issuer = "dotnet-user-jwts";
    public const string Audience = "nexusops-agent-host";

    /// <summary>The key's identifier, fixed so a token's <c>kid</c> is stable.</summary>
    public const string Id = "5b0d2f1e";

    /// <summary>The same names as the top-level <see cref="NexusOps.Tests.AgentHost.Authentication.Roles"/>, for <c>TestJwt.Roles.Chat</c>.</summary>
    public static class Roles
    {
        public const string Chat = NexusOps.Tests.AgentHost.Authentication.Roles.Chat;
        public const string Approver = NexusOps.Tests.AgentHost.Authentication.Roles.Approver;
    }

    private const string SomeoneElse = "someone-else";

    private static readonly byte[] KeyBytes = RandomNumberGenerator.GetBytes(32);

    private static readonly SigningCredentials Credentials = Sign(KeyBytes, Id);

    private static readonly SigningCredentials OtherCredentials = Sign(RandomNumberGenerator.GetBytes(32), "some-other-key");

    private static readonly JsonWebTokenHandler Handler = new();

    /// <summary>
    /// In-memory configuration in the shape user-jwts writes (<c>ValidIssuer</c>, <c>ValidAudiences:0</c>,
    /// <c>SigningKeys:0:{Id,Issuer,Value,Length}</c>), plus the Development shape of
    /// <c>CallerAuthentication</c>: <c>role</c> and <c>unique_name</c>.
    /// </summary>
    public static Dictionary<string, string?> Settings() => new()
    {
        ["Authentication:Schemes:Bearer:ValidIssuer"] = Issuer,
        ["Authentication:Schemes:Bearer:ValidAudiences:0"] = Audience,
        ["Authentication:Schemes:Bearer:SigningKeys:0:Id"] = Id,
        ["Authentication:Schemes:Bearer:SigningKeys:0:Issuer"] = Issuer,
        ["Authentication:Schemes:Bearer:SigningKeys:0:Value"] = Convert.ToBase64String(KeyBytes),
        ["Authentication:Schemes:Bearer:SigningKeys:0:Length"] = KeyBytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["CallerAuthentication:RoleClaimType"] = "role",
        ["CallerAuthentication:NameClaimType"] = "unique_name"
    };

    /// <summary>A valid token for <paramref name="caller"/> carrying <paramref name="roles"/>, valid for one hour.</summary>
    public static string Token(CallerIdentity caller, params string[] roles) =>
        Token(caller, roles, _ => { });

    /// <summary>
    /// As the other overload, handing the claims to <paramref name="claims"/> before signing, so a test
    /// can add one (<c>oid</c>) or remove one.
    /// </summary>
    public static string Token(CallerIdentity caller, string[] roles, Action<IDictionary<string, object>> claims) =>
        Mint(caller, roles, claims, Credentials);

    /// <summary>One of the E1 invalid credentials. Every case otherwise carries both roles.</summary>
    public static TestCredential Credential(InvalidCredential kind)
    {
        var alice = TestCallers.Alice;
        string[] both = [Roles.Chat, Roles.Approver];
        return kind switch
        {
            InvalidCredential.Missing => TestCredential.None,
            InvalidCredential.Malformed => TestCredential.Bearer("not-a-jwt"),
            InvalidCredential.Unsigned => TestCredential.Bearer(Unsigned(alice, both)),
            InvalidCredential.WrongKey => TestCredential.Bearer(Mint(alice, both, _ => { }, OtherCredentials)),
            InvalidCredential.WrongIssuer => TestCredential.Bearer(Token(alice, both, c => c["iss"] = SomeoneElse)),
            InvalidCredential.WrongAudience => TestCredential.Bearer(Token(alice, both, c => c["aud"] = SomeoneElse)),
            InvalidCredential.Expired => TestCredential.Bearer(Token(alice, both, c =>
            {
                var now = DateTimeOffset.UtcNow;
                c["iat"] = now.AddMinutes(-70).ToUnixTimeSeconds();
                c["nbf"] = now.AddMinutes(-70).ToUnixTimeSeconds();
                c["exp"] = now.AddMinutes(-10).ToUnixTimeSeconds();
            })),
            InvalidCredential.NoSubject => TestCredential.Bearer(Token(alice, both, c => c.Remove("sub"))),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
    }

    /// <summary>Every <see cref="InvalidCredential"/>, for <c>[MemberData]</c>.</summary>
    public static TheoryData<InvalidCredential> AllInvalid
    {
        get
        {
            var data = new TheoryData<InvalidCredential>();
            foreach (var kind in Enum.GetValues<InvalidCredential>())
            {
                data.Add(kind);
            }

            return data;
        }
    }

    private static SigningCredentials Sign(byte[] key, string id) =>
        new(new SymmetricSecurityKey(key) { KeyId = id }, SecurityAlgorithms.HmacSha256);

    private static Dictionary<string, object> BuildClaims(CallerIdentity caller, string[] roles, Action<IDictionary<string, object>> callback)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object>
        {
            ["sub"] = caller.Subject,
            ["iss"] = caller.Issuer,
            ["aud"] = Audience,
            ["nbf"] = now.ToUnixTimeSeconds(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddHours(1).ToUnixTimeSeconds()
        };
        if (caller.DisplayName is not null)
        {
            claims["unique_name"] = caller.DisplayName;
        }

        // As user-jwts writes it (E2): one role is a string, several are a JSON array.
        if (roles.Length == 1)
        {
            claims["role"] = roles[0];
        }
        else if (roles.Length > 1)
        {
            claims["role"] = roles.ToList();
        }

        callback(claims);
        return claims;
    }

    private static string Mint(CallerIdentity caller, string[] roles, Action<IDictionary<string, object>> callback, SigningCredentials credentials) =>
        Handler.CreateToken(new SecurityTokenDescriptor
        {
            Claims = BuildClaims(caller, roles, callback),
            SigningCredentials = credentials
        });

    /// <summary>A token whose header says <c>alg: none</c> and whose signature is empty.</summary>
    private static string Unsigned(CallerIdentity caller, string[] roles)
    {
        static string B64(string json) => Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(json));
        var header = B64("""{"alg":"none","typ":"JWT"}""");
        var payload = B64(JsonSerializer.Serialize(BuildClaims(caller, roles, _ => { })));
        return $"{header}.{payload}.";
    }
}
