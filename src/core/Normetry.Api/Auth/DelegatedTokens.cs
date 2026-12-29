using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Normetry.Api.Auth;

/// <summary>
/// The delegated token of ADR 018: what lets the AI service call the MCP server (<c>/mcp</c>) as
/// the user of one chat message, and nothing else. The gateway mints one per message and sends it
/// in <c>X-Normetry-Delegated-Token</c>; the user's own token never leaves the core. It names the
/// user, the tenant, the establishment the core loaded under RLS and the conversation, lives five
/// minutes, and only the <see cref="Scheme"/> scheme, which only <c>/mcp</c> names, accepts it.
/// </summary>
internal sealed class DelegatedTokens(TimeProvider time)
{
    /// <summary>The authentication scheme of <c>/mcp</c>, and of nothing else.</summary>
    public const string Scheme = "McpDelegated";

    public const string Issuer = "normetry-core";

    public const string Audience = "normetry-mcp";

    /// <summary>The token's <c>azp</c>: the product's own chat, the one client of <c>/mcp</c>.</summary>
    public const string Client = "normetry-chat";

    /// <summary>The <c>scope</c> every MCP tool requires.</summary>
    public const string ToolsScope = "mcp:tools";

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private static readonly JsonWebTokenHandler Handler = new()
    {
        SetDefaultTimesOnTokenCreation = false,
    };

    // ponytail: the key lives in this process's memory, so only this API instance accepts the
    // tokens it mints, and a restart drops the ones in flight (five minutes at most). More than
    // one instance needs a shared key from configuration (a secret, rotated).
    private readonly SymmetricSecurityKey key = new(RandomNumberGenerator.GetBytes(32));

    /// <summary>The key that signs and validates. It never leaves the process.</summary>
    public SecurityKey Key => key;

    /// <summary>
    /// A token for one chat message. Every value comes from the caller's validated token and from
    /// the establishment the gateway loaded under RLS, never from a body or a client header.
    /// </summary>
    public string Mint(string subject, Guid tenantId, Guid establishmentId, Guid conversationId)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return Handler.CreateToken(
            new SecurityTokenDescriptor
            {
                Issuer = Issuer,
                Audience = Audience,
                IssuedAt = now,
                NotBefore = now,
                Expires = now + Lifetime,
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
                Claims = new Dictionary<string, object>
                {
                    [JwtClaimNames.Subject] = subject,
                    [JwtClaimNames.AuthorizedParty] = Client,
                    [JwtClaimNames.TenantId] = tenantId.ToString(),
                    [JwtClaimNames.EstablishmentId] = establishmentId.ToString(),
                    [JwtClaimNames.ConversationId] = conversationId.ToString(),
                    [JwtClaimNames.Scope] = ToolsScope,
                    [JwtClaimNames.TokenId] = Guid.NewGuid().ToString(),
                },
            }
        );
    }

    /// <summary>
    /// The <see cref="Scheme"/> scheme: this issuer, this audience, this key with HS256, a
    /// lifetime read on the clock that minted it, and exactly one <c>azp</c>, the chat's. Nothing
    /// comes from settings or from an authority, and the token is read from the
    /// <c>Authorization</c> header only.
    /// </summary>
    public void Configure(JwtBearerOptions options)
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = Issuer,
            ValidAudience = Audience,
            IssuerSigningKey = key,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            LifetimeValidator = IsAlive,
            NameClaimType = JwtClaimNames.Subject,
        };
        // The binder for Authentication:Schemes:McpDelegated ran first: no setting may add an
        // authority, whose metadata would add issuers and keys.
        options.Authority = null;
        options.MetadataAddress = null!;
        options.Configuration = null;
        options.ConfigurationManager = null;
        options.ClearForwarding();
        options.MapInboundClaims = false;
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context => AuthSetup.RejectUnlistedClient(context, [Client]),
        };
    }

    // The same process mints and validates, so there is no clock skew to allow for.
    private bool IsAlive(
        DateTime? notBefore,
        DateTime? expires,
        SecurityToken token,
        TokenValidationParameters parameters
    )
    {
        var now = time.GetUtcNow().UtcDateTime;
        return expires > now && !(notBefore > now);
    }
}
