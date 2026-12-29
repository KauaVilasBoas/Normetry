using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Normetry.Application.Auditing;
using Normetry.Application.Documents.DeleteDocument;
using Normetry.Application.Establishments.CreateEstablishment;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Establishments;
using Normetry.Infrastructure.Auditing;
using Normetry.Infrastructure.Persistence;
using Normetry.IntegrationTests.Database;
using Xunit;

namespace Normetry.IntegrationTests.Auditing;

/// <summary>
/// ADR 017: every command that changes data leaves exactly one row in <c>core.audit_events</c>,
/// with the change when it succeeded and alone when it was refused or threw; nothing else leaves
/// one. Each test makes its own tenant, so it sees only its own rows.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AuditTrailTests
{
    /// <summary>Stands for anything a user typed; it must reach no row.</summary>
    private const string Marker = "Zephyrine Quolmsby";

    private static readonly Error Refusal = new("test.refused", Marker, ErrorType.Conflict);

    private readonly DatabaseFixture db;

    public AuditTrailTests(DatabaseFixture db)
    {
        db.SkipWithoutDocker();
        this.db = db;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client(TestTenants.Target target) =>
        db.Api.CreateClient(ApiFactory.CreateToken(target.Tenant.ToString(), target.Owner));

    /// <summary>A scope of the API for the tenant, like a request of <paramref name="sub"/> (or of nobody).</summary>
    private TenantScope Scope(Guid tenant, string? sub) =>
        TenantScope.Open(
            db.Api.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger.Instance,
            tenant,
            sub
        );

    private static TransactionBehavior<TCommand, TResult> Behavior<TCommand, TResult>(
        TenantScope scope
    )
        where TCommand : IRequest<TResult>
        where TResult : Result, IFailureFactory<TResult> =>
        ActivatorUtilities.CreateInstance<TransactionBehavior<TCommand, TResult>>(scope.Services);

    private async Task<long> CountAsync(Guid tenant, string table)
    {
        await using var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant);
        return await session.ScalarAsync<long>($"SELECT count(*) FROM core.{table}");
    }

    [Fact]
    public async Task A_command_that_succeeds_leaves_one_row_with_its_actor_action_target_and_ui()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        using var client = Client(target);

        var response = await client.PostAsJsonAsync(
            "/establishments",
            new
            {
                name = Marker,
                type = "Restaurant",
                jurisdiction = "US",
            },
            Ct
        );
        var created = await response.Content.ReadFromJsonAsync<Created>(Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var row = Assert.Single(await AuditRows.OfAsync(db, target.Tenant));
        Assert.Equal(
            (target.Tenant, target.Owner, "CreateEstablishment", "succeeded", "ui"),
            (row.TenantId, row.ActorSub, row.Action, row.Outcome, row.Channel)
        );
        // The id of what a creating command made comes from its result.
        Assert.Equal(("establishment", created!.Id), (row.TargetKind, row.TargetId));
        Assert.Equal((null, null), (row.ConversationId, row.PendingActionId));
        Assert.InRange(row.OccurredAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);
        Assert.DoesNotContain(await AuditRows.TextOfAsync(db, target.Tenant), text =>
            text.Contains(Marker)
        );
    }

    [Fact]
    public async Task A_created_target_inside_a_response_is_named_too()
    {
        var target = await TestTenants.NewTargetAsync(db);
        using var client = Client(target);

        var response = await client.PostAsync(
            $"/establishments/{target.Establishment}/inspections",
            null,
            Ct
        );
        var started = await response.Content.ReadFromJsonAsync<Created>(Ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var row = Assert.Single(await AuditRows.OfAsync(db, target.Tenant));
        Assert.Equal(
            ("StartInspection", "succeeded", "inspection", started!.Id),
            (row.Action, row.Outcome, row.TargetKind, row.TargetId)
        );
    }

    [Fact]
    public async Task A_refused_command_leaves_a_row_with_its_code_and_nothing_else_changes()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        var unknown = Guid.CreateVersion7();
        using var client = Client(target);

        using var noDocuments = await client.PostAsync(
            $"/establishments/{target.Establishment}/inspections",
            null,
            Ct
        );
        using var notFound = await client.DeleteAsync($"/documents/{unknown}", Ct);

        Assert.Equal(HttpStatusCode.Conflict, noDocuments.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        var rows = await AuditRows.OfAsync(db, target.Tenant);
        Assert.Equal(
            [
                // Refused before it made an inspection: the kind without an id.
                ("StartInspection", "no_indexed_documents", "inspection", null),
                ("DeleteDocument", "document.not_found", "document", unknown),
            ],
            rows.Select(row => (row.Action, row.Outcome, row.TargetKind, row.TargetId))
        );
        Assert.All(rows, row => Assert.Equal((target.Owner, "ui"), (row.ActorSub, row.Channel)));
        Assert.Equal(0, await CountAsync(target.Tenant, "inspections"));
        Assert.Equal(0, await CountAsync(target.Tenant, "inspection_counts"));
    }

    [Fact]
    public async Task What_a_refused_command_tracked_is_not_saved_with_its_audit_row()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var scope = Scope(target.Tenant, target.Owner);
        var core = scope.Services.GetRequiredService<CoreDbContext>();
        var command = new DeleteDocumentCommand(Guid.CreateVersion7());

        var result = await Behavior<DeleteDocumentCommand, Result>(scope)
            .HandleAsync(
                command,
                () =>
                {
                    core.Establishments.Add(
                        Establishment.Create(
                            target.Tenant,
                            "Never saved",
                            EstablishmentType.Restaurant,
                            Jurisdiction.US
                        )
                    );
                    return Task.FromResult(Result.Failure(Refusal));
                },
                Ct
            );

        Assert.Same(Refusal, result.Error);
        var row = Assert.Single(await AuditRows.OfAsync(db, target.Tenant));
        Assert.Equal(
            ("DeleteDocument", "test.refused", "document", command.Id),
            (row.Action, row.Outcome, row.TargetKind, row.TargetId)
        );
        Assert.Equal(1, await CountAsync(target.Tenant, "establishments"));
        // The code is kept, the message is not.
        Assert.DoesNotContain(await AuditRows.TextOfAsync(db, target.Tenant), text =>
            text.Contains(Marker)
        );
    }

    [Fact]
    public async Task An_exception_leaves_an_unexpected_row_without_its_message_and_is_rethrown()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var scope = Scope(target.Tenant, target.Owner);
        var core = scope.Services.GetRequiredService<CoreDbContext>();
        var command = new DeleteDocumentCommand(Guid.CreateVersion7());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Behavior<DeleteDocumentCommand, Result>(scope)
                .HandleAsync(
                    command,
                    () =>
                    {
                        core.Establishments.Add(
                            Establishment.Create(
                                target.Tenant,
                                "Never saved",
                                EstablishmentType.Restaurant,
                                Jurisdiction.US
                            )
                        );
                        throw new InvalidOperationException(Marker);
                    },
                    Ct
                )
        );

        Assert.Equal(Marker, error.Message);
        var row = Assert.Single(await AuditRows.OfAsync(db, target.Tenant));
        Assert.Equal(
            ("DeleteDocument", "unexpected", "document", command.Id, target.Owner),
            (row.Action, row.Outcome, row.TargetKind, row.TargetId, row.ActorSub)
        );
        Assert.Equal(1, await CountAsync(target.Tenant, "establishments"));
        Assert.DoesNotContain(await AuditRows.TextOfAsync(db, target.Tenant), text =>
            text.Contains(Marker)
        );
    }

    [Fact]
    public async Task Queries_invalid_input_denied_requests_and_bookkeeping_leave_no_row()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        var outsider = Guid.NewGuid().ToString();
        await TestTenants.AddUserAsync(db, target.Tenant, outsider);
        using var client = Client(target);
        using var denied = db.Api.CreateClient(
            ApiFactory.CreateToken(target.Tenant.ToString(), outsider)
        );

        // Queries, and the user sync behind /me (a command left out of the trail).
        using var list = await client.GetAsync("/establishments", Ct);
        using var me = await client.GetAsync("/me", Ct);
        using var quota = await client.GetAsync("/chat/quota", Ct);
        using var trail = await client.GetAsync("/audit-events", Ct);
        // Refused by validation, before anything was attempted.
        using var invalid = await client.PostAsJsonAsync(
            "/establishments",
            new
            {
                name = "",
                type = "Restaurant",
                jurisdiction = "US",
            },
            Ct
        );
        // Refused by authorization, before any command.
        using var forbidden = await denied.DeleteAsync($"/documents/{Guid.CreateVersion7()}", Ct);

        Assert.All([list, me, quota, trail], response => response.EnsureSuccessStatusCode());
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Empty(await AuditRows.OfAsync(db, target.Tenant));
    }

    /// <summary>The edge case of a row that cannot be written: here, a scope with no user.</summary>
    [Fact]
    public async Task A_refusal_or_an_exception_survives_an_audit_row_that_cannot_be_written()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var scope = Scope(target.Tenant, sub: null);
        var behavior = Behavior<DeleteDocumentCommand, Result>(scope);
        var command = new DeleteDocumentCommand(Guid.CreateVersion7());

        var result = await behavior.HandleAsync(
            command,
            () => Task.FromResult(Result.Failure(Refusal)),
            Ct
        );
        var error = await Assert.ThrowsAsync<NotSupportedException>(() =>
            behavior.HandleAsync(command, () => throw new NotSupportedException(Marker), Ct)
        );

        Assert.Same(Refusal, result.Error);
        Assert.Equal(Marker, error.Message);
        Assert.Empty(await AuditRows.OfAsync(db, target.Tenant));
    }

    /// <summary>Both are saved or neither: a change is never kept without its row.</summary>
    [Fact]
    public async Task A_command_whose_audit_row_cannot_be_written_does_not_take_effect()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var scope = Scope(target.Tenant, sub: null);
        var core = scope.Services.GetRequiredService<CoreDbContext>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Behavior<DeleteDocumentCommand, Result>(scope)
                .HandleAsync(
                    new DeleteDocumentCommand(Guid.CreateVersion7()),
                    () =>
                    {
                        core.Establishments.Add(
                            Establishment.Create(
                                target.Tenant,
                                "Never saved",
                                EstablishmentType.Restaurant,
                                Jurisdiction.US
                            )
                        );
                        return Task.FromResult(Result.Success());
                    },
                    Ct
                )
        );

        Assert.Equal(1, await CountAsync(target.Tenant, "establishments"));
        Assert.Empty(await AuditRows.OfAsync(db, target.Tenant));
    }

    [Theory]
    [InlineData("/establishments?channel=chat&conversationId={0}&pendingActionId={0}")]
    [InlineData("/establishments")]
    public async Task Nothing_a_client_sends_changes_the_channel(string path)
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        var id = Guid.NewGuid();
        using var client = Client(target);
        using var request = new HttpRequestMessage(HttpMethod.Post, string.Format(path, id))
        {
            Content = JsonContent.Create(
                new
                {
                    name = "Kitchen",
                    type = "Restaurant",
                    jurisdiction = "US",
                    channel = "chat",
                    conversationId = id,
                    pendingActionId = id,
                }
            ),
        };
        foreach (var header in new[] { "X-Audit-Channel", "X-Normetry-Channel", "Channel" })
        {
            request.Headers.Add(header, "chat");
        }
        request.Headers.Add("X-Normetry-Conversation-Id", id.ToString());
        request.Headers.Add("X-Normetry-Pending-Action-Id", id.ToString());

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var row = Assert.Single(await AuditRows.OfAsync(db, target.Tenant));
        Assert.Equal(("ui", null, null), (row.Channel, row.ConversationId, row.PendingActionId));
    }

    /// <summary>What #277's confirmation will do before it dispatches the proposed command.</summary>
    [Fact]
    public async Task A_chat_confirmation_makes_the_rows_chat_with_the_conversation_and_proposal()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        var (conversation, pendingAction) = (Guid.NewGuid(), Guid.NewGuid());
        await using var scope = Scope(target.Tenant, target.Owner);
        var dispatcher = scope.Services.GetRequiredService<IDispatcher>();

        scope
            .Services.GetRequiredService<AuditOrigin>()
            .ConfirmedInChat(conversation, pendingAction);
        var created = await dispatcher.SendAsync(
            new CreateEstablishmentCommand(
                "Kitchen",
                EstablishmentType.Restaurant,
                Jurisdiction.US
            ),
            Ct
        );
        var refused = await dispatcher.SendAsync(
            new DeleteDocumentCommand(Guid.CreateVersion7()),
            Ct
        );

        Assert.True(created.IsSuccess);
        Assert.False(refused.IsSuccess);
        var rows = await AuditRows.OfAsync(db, target.Tenant);
        Assert.Equal(
            [("CreateEstablishment", "succeeded"), ("DeleteDocument", "document.not_found")],
            rows.Select(row => (row.Action, row.Outcome))
        );
        Assert.All(rows, row =>
            Assert.Equal(
                ("chat", conversation, pendingAction),
                (row.Channel, row.ConversationId, row.PendingActionId)
            )
        );
    }

    /// <summary>
    /// SC-005: every audited command, built with the marker in every text it carries (strings,
    /// lists of strings, a file's name, type and bytes), is recorded as succeeded, with a result
    /// holding the marker too, and as refused. No column of any row holds the marker.
    /// </summary>
    [Fact]
    public async Task No_text_of_any_audited_command_reaches_a_row()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        var commands = typeof(Normetry.Application.AssemblyMarker)
            .Assembly.GetTypes()
            .Where(type =>
                type is { IsClass: true, IsAbstract: false }
                && typeof(IAuditedCommand).IsAssignableFrom(type)
            )
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToArray();

        await using (var scope = Scope(target.Tenant, target.Owner))
        {
            var audit = scope.Services.GetRequiredService<CommandAudit>();
            var core = scope.Services.GetRequiredService<CoreDbContext>();
            foreach (var type in commands)
            {
                var command = Filled(type);
                await using var transaction = await core.Database.BeginTransactionAsync(Ct);
                audit.Succeeded(command, SuccessOf(type));
                await core.SaveChangesAsync(Ct);
                await transaction.CommitAsync(Ct);
                await audit.RefusedAsync(command, "test.refused");
            }
        }

        var rows = await AuditRows.OfAsync(db, target.Tenant);
        Assert.Equal(14, commands.Length); // a new audited command is covered without a change here
        Assert.Equal(
            commands.SelectMany(type =>
                new[] { (ActionOf(type), "succeeded"), (ActionOf(type), "test.refused") }
            ),
            rows.Select(row => (row.Action, row.Outcome))
        );
        // A creating command's id came out of the filled result; nothing else of it did.
        Assert.All(rows.Where(row => row.Outcome == "succeeded"), row =>
            Assert.NotNull(row.TargetId)
        );
        Assert.DoesNotContain(await AuditRows.TextOfAsync(db, target.Tenant), text =>
            text.Contains("Zephyrine") || text.Contains("Quolmsby")
        );
    }

    private static string ActionOf(Type command) => command.Name[..^"Command".Length];

    /// <summary>A successful result of the command's own result type, filled like the command.</summary>
    private static Result SuccessOf(Type command)
    {
        var value = command
            .GetInterfaces()
            .Where(contract =>
                contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(ICommand<>)
            )
            .Select(contract => contract.GetGenericArguments()[0])
            .SingleOrDefault();
        return value is null
            ? Result.Success()
            : (Result)
                typeof(Result<>)
                    .MakeGenericType(value)
                    .GetMethod(nameof(Result<>.Success))!
                    .Invoke(null, [Filled(value)])!;
    }

    /// <summary>
    /// An instance of <paramref name="type"/> with the marker in every string and in every byte
    /// array, a new id in every Guid and something in every list, through its longest constructor.
    /// </summary>
    private static object Filled(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
        {
            return Marker;
        }
        if (type == typeof(Guid))
        {
            return Guid.NewGuid();
        }
        if (type == typeof(byte[]))
        {
            return Encoding.UTF8.GetBytes(Marker);
        }
        if (type == typeof(DateOnly))
        {
            return new DateOnly(2031, 1, 1);
        }
        if (type == typeof(DateTimeOffset))
        {
            return DateTimeOffset.UnixEpoch;
        }
        if (type.IsEnum)
        {
            return Enum.GetValues(type).GetValue(0)!;
        }
        if (type.IsPrimitive)
        {
            return Convert.ChangeType(1, type);
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            var item = type.GetGenericArguments()[0];
            var list = Array.CreateInstance(item, 1);
            list.SetValue(Filled(item), 0);
            return list;
        }
        var constructor = type.GetConstructors(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            )
            .OrderByDescending(candidate => candidate.GetParameters().Length)
            // Not a record's copy constructor.
            .First(candidate =>
                candidate.GetParameters() is not [{ ParameterType: var only }] || only != type
            );
        return constructor.Invoke([
            .. constructor.GetParameters().Select(parameter => Filled(parameter.ParameterType)),
        ]);
    }

    private sealed record Created(Guid Id);
}
