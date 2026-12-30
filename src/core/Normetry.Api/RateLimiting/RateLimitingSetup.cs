using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Normetry.Api.Auth;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Api.RateLimiting;

/// <summary>Named policies, for <c>[EnableRateLimiting]</c> and the YARP chat route.</summary>
public static class RateLimitPolicies
{
    /// <summary>A new document and a new version share one bucket.</summary>
    public const string Uploads = "uploads";

    /// <summary>
    /// The button that starts an inspection. The confirmation of a chat proposal that starts
    /// one spends from the same bucket (<see cref="InspectionStartLimiter"/>).
    /// </summary>
    public const string InspectionStart = "inspection-start";

    /// <summary>
    /// <c>POST /pending-actions/{id}/confirm</c>: one confirmation for each chat message the
    /// chat limit lets through, since a message proposes at most one action.
    /// </summary>
    public const string Confirm = "confirm";

    /// <summary>The YARP establishment route: conversations and their messages.</summary>
    public const string Chat = "chat";

    /// <summary>
    /// The MCP server (<c>/mcp</c>), which the chat calls several times per message with the
    /// user's delegated token. Its own bucket, outside the global limiter, so a busy chat never
    /// spends the allowance of the user's own requests.
    /// </summary>
    public const string Mcp = "mcp";
}

/// <summary>
/// The <c>RateLimiting</c> settings, validated when the API starts: requests per minute for one
/// user of one tenant, per policy.
/// </summary>
public sealed class RateLimitingOptions
{
    public const string Section = "RateLimiting";

    /// <summary>
    /// Every HTTP request. For a hub that is its negotiate and WebSocket upgrade, not the method
    /// calls made over the open connection.
    /// </summary>
    public int GlobalPerMinute { get; init; } = 120;

    public int UploadsPerMinute { get; init; } = 20;

    public int InspectionStartsPerMinute { get; init; } = 5;

    public int ChatPerMinute { get; init; } = 20;

    /// <summary>
    /// How many <c>/mcp</c> requests one chat message may make. The AI service makes at most
    /// eight (<c>server/discover</c>, <c>tools/list</c>, <c>describe_capabilities</c>, four tool
    /// calls and, for an action on a record, the second call of its tool, with the target the
    /// resolver picked); one is spare. Raise it with the AI service's cap on tool calls per turn.
    /// </summary>
    public int McpRequestsPerChatMessage { get; init; } = 9;

    /// <summary>
    /// The <c>/mcp</c> limit: every chat request the chat limit lets through in a minute may make
    /// a whole turn's requests, so a user within the chat limit never loses tools to this one.
    /// </summary>
    public int McpPerMinute => ChatPerMinute * McpRequestsPerChatMessage;

    public void Validate()
    {
        foreach (
            var (name, value) in new[]
            {
                (nameof(GlobalPerMinute), GlobalPerMinute),
                (nameof(UploadsPerMinute), UploadsPerMinute),
                (nameof(InspectionStartsPerMinute), InspectionStartsPerMinute),
                (nameof(ChatPerMinute), ChatPerMinute),
                (nameof(McpRequestsPerChatMessage), McpRequestsPerChatMessage),
            }
        )
        {
            if (value < 1)
            {
                throw new InvalidOperationException($"{Section}:{name} must be at least 1.");
            }
        }
    }
}

internal static class RateLimitingSetup
{
    public static readonly Error RateLimited = new(
        "rate_limited",
        "Too many requests. Try again later.",
        ErrorType.RateLimited
    );

    /// <summary>
    /// ASP.NET Core rate limiting, partitioned by tenant and user (<c>{tenant_id}:{sub}</c> of the
    /// validated token): a global limiter on every request but the MCP server's, plus the
    /// <see cref="RateLimitPolicies"/>, each its own bucket. Every limit is a token bucket holding
    /// a minute's allowance, refilled one token at a time over the minute, so a burst may spend it
    /// at once and then waits for the refill; no request is queued. A refusal is the 429 problem
    /// <c>rate_limited</c> with <c>Retry-After</c>. Counters live in memory, per instance.
    /// </summary>
    public static WebApplicationBuilder AddRateLimiting(this WebApplicationBuilder builder)
    {
        var options = builder.BindValidated<RateLimitingOptions>(
            RateLimitingOptions.Section,
            limits => limits.Validate()
        );

        builder.Services.AddSingleton(
            new InspectionStartLimiter(options.InspectionStartsPerMinute)
        );
        builder.Services.AddRateLimiter(limiter =>
        {
            // The MCP endpoint has its own bucket only: the chat makes several requests there
            // per message, which must not spend the allowance of the user's own requests.
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                IsMcp(context)
                    ? RateLimitPartition.GetNoLimiter("")
                    : Partition(context, options.GlobalPerMinute)
            );
            limiter.AddPolicy(RateLimitPolicies.Mcp, context =>
                Partition(context, options.McpPerMinute)
            );
            limiter.AddPolicy(RateLimitPolicies.Uploads, context =>
                Partition(context, options.UploadsPerMinute)
            );
            // The same bucket whether the middleware spends from it (the button) or the
            // confirmation of a chat proposal does.
            limiter.AddPolicy(RateLimitPolicies.InspectionStart, context =>
                Key(context.User) is { } key
                    ? RateLimitPartition.Get(
                        key,
                        context.RequestServices.GetRequiredService<InspectionStartLimiter>().Of
                    )
                    : RateLimitPartition.GetNoLimiter("")
            );
            limiter.AddPolicy(RateLimitPolicies.Confirm, context =>
                Partition(context, options.ChatPerMinute)
            );
            limiter.AddPolicy(RateLimitPolicies.Chat, context =>
                Partition(context, options.ChatPerMinute)
            );
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.SetRetryAfter(retryAfter);
                }
                return new ValueTask(
                    Result.Failure(RateLimited).ToProblemDetails().ExecuteAsync(context.HttpContext)
                );
            };
        });
        return builder;
    }

    // A request without a valid tenant and sub is not limited: authorization refuses it (401 or
    // 403) before any handler or database work, a shared bucket would let anyone turn other
    // callers' refusals into 429s, and neither a client header nor the address is a key a tenant
    // cannot share or forge.
    private static RateLimitPartition<string> Partition(HttpContext context, int perMinute) =>
        Key(context.User) is { } key
            ? RateLimitPartition.GetTokenBucketLimiter(key, _ => Bucket(perMinute))
            : RateLimitPartition.GetNoLimiter("");

    public static TokenBucketRateLimiterOptions Bucket(int perMinute) =>
        new()
        {
            TokenLimit = perMinute,
            TokensPerPeriod = 1,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1) / perMinute,
            QueueLimit = 0,
        };

    // By the endpoint's own policy, not by path: a path under /mcp that maps to nothing stays
    // under the global limiter.
    private static bool IsMcp(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName
        == RateLimitPolicies.Mcp;

    // The tenant id has a fixed form without ':', so two users never share a key.
    public static string? Key(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.TryGetCaller(out var tenantId, out var sub)
            ? $"{tenantId}:{sub}"
            : null;
}

/// <summary>
/// The buckets of <see cref="RateLimitPolicies.InspectionStart"/>, one per tenant and user, held
/// here and not by the middleware, so that two callers spend from the same one: the middleware
/// for the button's request, and <c>PendingActionsController</c> for the confirmation of a chat
/// proposal that starts an inspection, which is known only after the proposal was read.
/// </summary>
public sealed class InspectionStartLimiter(int perMinute) : IDisposable
{
    private readonly PartitionedRateLimiter<string> buckets = PartitionedRateLimiter.Create<
        string,
        string
    >(key =>
        RateLimitPartition.GetTokenBucketLimiter(key, _ => RateLimitingSetup.Bucket(perMinute))
    );

    /// <summary>
    /// Takes one start from the user's bucket. False when it is empty, with the wait the
    /// middleware would answer. A caller without a tenant and subject is not limited here either.
    /// </summary>
    public bool TryAcquire(ClaimsPrincipal user, out TimeSpan? retryAfter)
    {
        retryAfter = null;
        if (RateLimitingSetup.Key(user) is not { } key)
        {
            return true;
        }
        using var lease = buckets.AttemptAcquire(key);
        if (!lease.IsAcquired && lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
        {
            retryAfter = wait;
        }
        return lease.IsAcquired;
    }

    /// <summary>The user's bucket as the middleware's limiter of that partition.</summary>
    public RateLimiter Of(string key) => new View(buckets, key);

    public void Dispose() => buckets.Dispose();

    // ponytail: the middleware keeps one view per user for the life of the process (it never
    // reports idle, since the bucket is not its own to drop). A few bytes each; give it an idle
    // time if the number of users makes that matter.
    private sealed class View(PartitionedRateLimiter<string> buckets, string key) : RateLimiter
    {
        public override TimeSpan? IdleDuration => null;

        public override RateLimiterStatistics? GetStatistics() => buckets.GetStatistics(key);

        protected override RateLimitLease AttemptAcquireCore(int permitCount) =>
            buckets.AttemptAcquire(key, permitCount);

        protected override ValueTask<RateLimitLease> AcquireAsyncCore(
            int permitCount,
            CancellationToken cancellationToken
        ) => buckets.AcquireAsync(key, permitCount, cancellationToken);
    }
}
