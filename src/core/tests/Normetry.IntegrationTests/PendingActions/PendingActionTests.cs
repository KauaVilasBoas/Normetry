using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Normetry.Domain.Identity;
using Normetry.IntegrationTests.Auditing;
using Normetry.IntegrationTests.Database;
using Normetry.IntegrationTests.Inspections;
using Normetry.IntegrationTests.Logging;
using Normetry.IntegrationTests.Mcp;
using Xunit;
using static Normetry.IntegrationTests.Database.TestTenants;
using static Normetry.IntegrationTests.Inspections.InspectionEndpointTests;

namespace Normetry.IntegrationTests.PendingActions;

/// <summary>
/// ADR 018's confirmation rule, end to end: the chat's write tool (<c>start_inspection</c> on
/// <c>/mcp</c>, with a delegated token) stores a proposal and changes nothing else; only the
/// user's own sign-in confirms it, at most once, and then the button's command runs under the
/// audit channel <c>chat</c>. Each test makes its own tenants and users.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PendingActionTests
{
    private const string Tool = "start_inspection";
    private const string Marker = "Zephyrine Quolmsby";

    private readonly DatabaseFixture db;

    public PendingActionTests(DatabaseFixture db)
    {
        db.SkipWithoutDocker();
        this.db = db;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_tool_stores_a_proposal_and_changes_nothing_else()
    {
        var target = await NewTargetAsync(db);
        var conversation = Guid.NewGuid();

        var proposal = await ProposeAsync(target, target.Owner, conversation);

        var id = proposal.GetProperty("id").GetGuid();
        Assert.Equal(
            (Tool, "Start a simulated inspection", "Pending"),
            (
                proposal.GetProperty("action").GetString(),
                proposal.GetProperty("title").GetString(),
                proposal.GetProperty("status").GetString()
            )
        );
        // Written by the core from the establishment's row: the tool takes no argument.
        Assert.Equal(
            [("Establishment", "Kitchen"), ("Regulation", "FDA Food Code 2026")],
            proposal
                .GetProperty("details")
                .EnumerateArray()
                .Select(detail =>
                    (
                        detail.GetProperty("label").GetString()!,
                        detail.GetProperty("value").GetString()!
                    )
                )
        );
        Assert.InRange(
            proposal.GetProperty("expiresAt").GetDateTimeOffset(),
            DateTimeOffset.UtcNow.AddMinutes(9),
            DateTimeOffset.UtcNow.AddMinutes(10)
        );
        Assert.True(IsNull(proposal, "decidedAt"));
        Assert.True(IsNull(proposal, "result"));
        Assert.Equal(
            ["id", "action", "title", "details", "status", "expiresAt", "decidedAt", "result"],
            proposal.EnumerateObject().Select(property => property.Name)
        );
        // SC-001: nothing but the proposal.
        await AssertNothingRanAsync(target.Tenant);
        await using (var session = await SessionAsync(target.Tenant))
        {
            Assert.Equal(
                [$"{id} {target.Owner} {target.Establishment} {conversation} {Tool} {{}} Pending"],
                await session.ColumnAsync<string>(
                    """
                    SELECT concat_ws(' ', id, user_sub, establishment_id, conversation_id, action,
                        arguments, status)
                    FROM core.pending_actions
                    """
                )
            );
        }
        var row = Assert.Single(await AuditRows.OfAsync(db, target.Tenant));
        Assert.Equal(
            ("ProposePendingAction", "succeeded", "pending_action", id, target.Owner),
            (row.Action, row.Outcome, row.TargetKind, row.TargetId!.Value, row.ActorSub)
        );
        Assert.Equal(
            ("chat", conversation, id),
            (row.Channel, row.ConversationId, row.PendingActionId)
        );
    }

    [Fact]
    public async Task A_confirmation_runs_the_buttons_command_once_and_is_audited_as_chat()
    {
        var target = await NewTargetAsync(db);
        var conversation = Guid.NewGuid();
        var id = await ProposedIdAsync(target, target.Owner, conversation);
        using var client = User(target.Tenant, target.Owner);

        using var response = await ConfirmAsync(client, id);
        // The same action on the screen, which the running inspection refuses.
        using var button = await client.PostAsync(StartPath(target), null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var confirmed = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var result = confirmed.GetProperty("result");
        var inspection = result.GetProperty("id").GetGuid();
        Assert.Equal(
            (id, "Confirmed", "inspection", target.Establishment),
            (
                confirmed.GetProperty("id").GetGuid(),
                confirmed.GetProperty("status").GetString(),
                result.GetProperty("kind").GetString(),
                result.GetProperty("establishmentId").GetGuid()
            )
        );
        Assert.Equal(JsonValueKind.String, confirmed.GetProperty("decidedAt").ValueKind);
        await using (var session = await SessionAsync(target.Tenant))
        {
            // What the button leaves: the inspection, its message and its count.
            Assert.Equal(
                [$"{inspection} Requested {target.Owner}"],
                await session.ColumnAsync<string>(
                    "SELECT concat_ws(' ', id, status, requested_by) FROM core.inspections"
                )
            );
            Assert.Equal(1L, await RowsAsync(session, "outbox_messages"));
            Assert.Equal(
                $"Confirmed {inspection}",
                await session.ScalarAsync<string>(
                    "SELECT concat_ws(' ', status, result_id) FROM core.pending_actions"
                )
            );
        }
        Assert.Equal(1, await InspectionEndpointTests.CountAsync(db, target.Tenant));
        await AssertProblemAsync(button, HttpStatusCode.Conflict, "inspection_running");
        var rows = await AuditRows.OfAsync(db, target.Tenant);
        Assert.Equal(
            [
                ("ProposePendingAction", "succeeded", "chat", conversation, id),
                ("StartInspection", "succeeded", "chat", conversation, id),
                ("StartInspection", "inspection_running", "ui", null, null),
            ],
            rows.Select(row =>
                (row.Action, row.Outcome, row.Channel, row.ConversationId, row.PendingActionId)
            )
        );
        Assert.Equal(("inspection", inspection), (rows[1].TargetKind, rows[1].TargetId));
        Assert.All(rows, row => Assert.Equal(target.Owner, row.ActorSub));
    }

    public enum Refused
    {
        AnotherUser,
        AnotherTenant,
        Expired,
        Cancelled,
        PermissionRemoved,
    }

    /// <summary>SC-002: every refusal runs nothing and leaves the proposal as it was.</summary>
    [Theory]
    [InlineData(Refused.AnotherUser, HttpStatusCode.NotFound, "pending_action.not_found")]
    [InlineData(Refused.AnotherTenant, HttpStatusCode.NotFound, "pending_action.not_found")]
    [InlineData(Refused.Expired, HttpStatusCode.Conflict, "pending_action.expired")]
    [InlineData(Refused.Cancelled, HttpStatusCode.Conflict, "pending_action.already_decided")]
    [InlineData(Refused.PermissionRemoved, HttpStatusCode.Forbidden, "permission.denied")]
    public async Task A_confirmation_that_is_refused_runs_nothing(
        Refused refused,
        HttpStatusCode status,
        string code
    )
    {
        var target = await NewTargetAsync(db);
        var conversation = Guid.NewGuid();
        // The proposal's user holds exactly what the tool and the confirmation need.
        var user = Guid.NewGuid().ToString();
        var profile = await GrantAsync(
            db,
            target.Tenant,
            user,
            Permissions.Chat.Ask,
            Permissions.Inspections.Run,
            Permissions.Mcp.StartInspection
        );
        var id = await ProposedIdAsync(target, user, conversation);
        var (tenant, caller) = (target.Tenant, user);
        switch (refused)
        {
            case Refused.AnotherUser:
                // The tenant's Owner may do everything, except decide for someone else.
                caller = target.Owner;
                break;
            case Refused.AnotherTenant:
                (tenant, _, caller) = await NewTargetAsync(db);
                break;
            case Refused.Expired:
                await ExpireAsync(target.Tenant, id);
                break;
            case Refused.Cancelled:
                using (var own = User(target.Tenant, user))
                using (var cancelled = await CancelAsync(own, id))
                {
                    Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
                }
                break;
            case Refused.PermissionRemoved:
                await SetPermissionsAsync(db.Api, target.Tenant, profile, Permissions.Chat.Ask);
                break;
        }
        var before = await StatusAsync(target.Tenant, id);
        using var client = User(tenant, caller);

        using var response = await ConfirmAsync(client, id);

        await AssertProblemAsync(response, status, code);
        await AssertNothingRanAsync(target.Tenant);
        Assert.Equal(before, await StatusAsync(target.Tenant, id));
        // The attempt of the proposal's own user is on record, as chat; a stranger's finds no
        // proposal and leaves nothing, in either tenant.
        var attempts = (await AuditRows.OfAsync(db, target.Tenant))
            .Where(row => row.Action == "StartInspection")
            .Select(row => (row.Outcome, row.Channel, row.ConversationId, row.PendingActionId));
        Assert.Equal(
            status == HttpStatusCode.NotFound ? [] : [(code, "chat", conversation, id)],
            attempts
        );
        Assert.DoesNotContain(await AuditRows.OfAsync(db, tenant), row =>
            row.Action == "StartInspection" && row.Channel == "ui"
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_second_confirmation_is_refused_and_the_action_runs_once(bool concurrent)
    {
        var target = await NewTargetAsync(db);
        var id = await ProposedIdAsync(target, target.Owner, Guid.NewGuid());
        using var client = User(target.Tenant, target.Owner);

        HttpResponseMessage[] responses;
        if (concurrent)
        {
            responses = await Task.WhenAll(ConfirmAsync(client, id), ConfirmAsync(client, id));
        }
        else
        {
            responses = [await ConfirmAsync(client, id), await ConfirmAsync(client, id)];
        }

        var (won, lost) =
            responses[0].StatusCode == HttpStatusCode.OK
                ? (responses[0], responses[1])
                : (responses[1], responses[0]);
        Assert.Equal(HttpStatusCode.OK, won.StatusCode);
        await AssertProblemAsync(lost, HttpStatusCode.Conflict, "pending_action.already_decided");
        await using var session = await SessionAsync(target.Tenant);
        Assert.Equal(1L, await RowsAsync(session, "inspections"));
        Assert.Equal(1L, await RowsAsync(session, "outbox_messages"));
        Assert.Equal(1, await InspectionEndpointTests.CountAsync(db, target.Tenant));
    }

    [Fact]
    public async Task A_refusal_of_the_command_leaves_the_proposal_pending_and_is_audited_as_chat()
    {
        // Nothing to inspect yet: the button's own refusal.
        var target = await NewTargetAsync(db, indexed: false);
        var conversation = Guid.NewGuid();
        var id = await ProposedIdAsync(target, target.Owner, conversation);
        using var client = User(target.Tenant, target.Owner);

        using var refused = await ConfirmAsync(client, id);

        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "no_indexed_documents");
        await AssertNothingRanAsync(target.Tenant);
        Assert.Equal("Pending", await StatusAsync(target.Tenant, id));
        var row = (await AuditRows.OfAsync(db, target.Tenant))[^1];
        Assert.Equal(
            ("StartInspection", "no_indexed_documents", "inspection", null),
            (row.Action, row.Outcome, row.TargetKind, row.TargetId)
        );
        Assert.Equal(
            ("chat", conversation, id),
            (row.Channel, row.ConversationId, row.PendingActionId)
        );

        // Still pending, so the same card confirms once the reason is gone.
        await AddDocumentAsync(db, target, "Indexed");
        using var confirmed = await ConfirmAsync(client, id);

        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal("Confirmed", await StatusAsync(target.Tenant, id));
    }

    [Fact]
    public async Task The_chats_own_token_cannot_confirm_cancel_or_list()
    {
        var target = await NewTargetAsync(db);
        var conversation = Guid.NewGuid();
        var id = await ProposedIdAsync(target, target.Owner, conversation);
        using var chat = db.Api.CreateClient(Delegated(db.Api, target, target.Owner, conversation));

        using var confirm = await ConfirmAsync(chat, id);
        using var cancel = await CancelAsync(chat, id);
        using var list = await chat.GetAsync($"/pending-actions?conversationId={conversation}", Ct);

        Assert.All([confirm, cancel, list], response =>
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode)
        );
        await AssertNothingRanAsync(target.Tenant);
        Assert.Equal("Pending", await StatusAsync(target.Tenant, id));
    }

    [Theory]
    [InlineData(Permissions.Mcp.StartInspection)]
    [InlineData(Permissions.Inspections.Run)]
    public async Task A_caller_lacking_the_tools_or_the_actions_permission_gets_no_proposal(
        string lacking
    )
    {
        var target = await NewTargetAsync(db);
        var user = Guid.NewGuid().ToString();
        await GrantAsync(db, target.Tenant, user, [.. Permissions.All.Except([lacking])]);
        await using var client = await McpServerTests.ConnectAsync(
            db.Api,
            Delegated(db.Api, target, user, Guid.NewGuid())
        );

        var listed = await client.ListToolsAsync(cancellationToken: Ct);
        await Assert.ThrowsAnyAsync<McpException>(() =>
            client.CallToolAsync(Tool, cancellationToken: Ct).AsTask()
        );

        Assert.DoesNotContain(listed, tool => tool.Name == Tool);
        await using var session = await SessionAsync(target.Tenant);
        Assert.Equal(0L, await RowsAsync(session, "pending_actions"));
        Assert.Empty(await AuditRows.OfAsync(db, target.Tenant));
    }

    /// <summary>The gateway mints a token only for an establishment it loaded; the tool checks again.</summary>
    [Fact]
    public async Task A_token_naming_another_tenants_establishment_stores_nothing()
    {
        var target = await NewTargetAsync(db);
        var other = await NewTargetAsync(db);
        await using var client = await McpServerTests.ConnectAsync(
            db.Api,
            Delegated(db.Api, target, target.Owner, Guid.NewGuid(), other.Establishment)
        );

        var result = await client.CallToolAsync(Tool, cancellationToken: Ct);

        Assert.True(result.IsError);
        Assert.Contains("establishment.not_found", Text(result));
        foreach (var tenant in new[] { target.Tenant, other.Tenant })
        {
            await using var session = await SessionAsync(tenant);
            Assert.Equal(0L, await RowsAsync(session, "pending_actions"));
        }
    }

    [Fact]
    public async Task A_user_cannot_pile_up_more_pending_proposals_than_the_cap()
    {
        var target = await NewTargetAsync(db);
        var conversation = Guid.NewGuid();
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await ProposedIdAsync(target, target.Owner, conversation));
        }
        await using var client = await McpServerTests.ConnectAsync(
            db.Api,
            Delegated(db.Api, target, target.Owner, conversation)
        );

        var sixth = await client.CallToolAsync(Tool, cancellationToken: Ct);

        Assert.True(sixth.IsError);
        Assert.Contains("pending_action.too_many", Text(sixth));
        await using (var session = await SessionAsync(target.Tenant))
        {
            Assert.Equal(5L, await RowsAsync(session, "pending_actions"));
        }
        var row = (await AuditRows.OfAsync(db, target.Tenant))[^1];
        Assert.Equal(
            ("ProposePendingAction", "pending_action.too_many", "chat", conversation, null),
            (row.Action, row.Outcome, row.Channel, row.ConversationId, row.TargetId)
        );
        // The cap counts what still waits: an expired one and a decided one make room.
        await ExpireAsync(target.Tenant, ids[0]);
        using (var own = User(target.Tenant, target.Owner))
        using (var cancelled = await CancelAsync(own, ids[1]))
        {
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        }
        await ProposedIdAsync(target, target.Owner, conversation);
        await ProposedIdAsync(target, target.Owner, conversation);
        Assert.True((await client.CallToolAsync(Tool, cancellationToken: Ct)).IsError);
    }

    [Fact]
    public async Task A_cancellation_runs_nothing_and_is_audited_as_chat()
    {
        var target = await NewTargetAsync(db);
        var conversation = Guid.NewGuid();
        var id = await ProposedIdAsync(target, target.Owner, conversation);
        var stranger = Guid.NewGuid().ToString();
        await GrantAsync(db, target.Tenant, stranger, [.. Permissions.All]);
        using var client = User(target.Tenant, target.Owner);
        using var other = User(target.Tenant, stranger);

        using var notTheirs = await CancelAsync(other, id);
        using var cancelled = await CancelAsync(client, id);
        using var again = await CancelAsync(client, id);

        await AssertProblemAsync(notTheirs, HttpStatusCode.NotFound, "pending_action.not_found");
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var body = await cancelled.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(
            (id, "Cancelled"),
            (body.GetProperty("id").GetGuid(), body.GetProperty("status").GetString())
        );
        Assert.Equal(JsonValueKind.String, body.GetProperty("decidedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("result").ValueKind);
        await AssertProblemAsync(again, HttpStatusCode.Conflict, "pending_action.already_decided");
        await AssertNothingRanAsync(target.Tenant);
        Assert.Equal(
            [
                ("ProposePendingAction", "succeeded", target.Owner, "chat", conversation, id),
                // Unknown to the stranger, so there is no conversation to name.
                ("CancelPendingAction", "pending_action.not_found", stranger, "ui", null, null),
                ("CancelPendingAction", "succeeded", target.Owner, "chat", conversation, id),
                (
                    "CancelPendingAction",
                    "pending_action.already_decided",
                    target.Owner,
                    "chat",
                    conversation,
                    id
                ),
            ],
            (await AuditRows.OfAsync(db, target.Tenant)).Select(row =>
                (
                    row.Action,
                    row.Outcome,
                    row.ActorSub,
                    row.Channel,
                    row.ConversationId,
                    row.PendingActionId
                )
            )
        );
    }

    [Fact]
    public async Task An_expired_proposal_is_not_cancelled_and_stays_on_record_as_expired()
    {
        var target = await NewTargetAsync(db);
        var conversation = Guid.NewGuid();
        var id = await ProposedIdAsync(target, target.Owner, conversation);
        await ExpireAsync(target.Tenant, id);
        using var client = User(target.Tenant, target.Owner);

        using var cancel = await CancelAsync(client, id);
        var listed = await ListAsync(client, conversation);

        await AssertProblemAsync(cancel, HttpStatusCode.Conflict, "pending_action.expired");
        // Stored as Pending: Expired is what a read derives from the expiry.
        Assert.Equal("Pending", await StatusAsync(target.Tenant, id));
        Assert.Equal("Expired", Assert.Single(listed).GetProperty("status").GetString());
    }

    /// <summary>SC-003, and what a reopened conversation asks for.</summary>
    [Fact]
    public async Task The_list_holds_only_the_callers_own_proposals_of_the_conversation()
    {
        var target = await NewTargetAsync(db);
        var other = await NewTargetAsync(db);
        var (conversation, another) = (Guid.NewGuid(), Guid.NewGuid());
        var colleague = Guid.NewGuid().ToString();
        await GrantAsync(db, target.Tenant, colleague, [.. Permissions.All]);
        var first = await ProposedIdAsync(target, target.Owner, conversation);
        var second = await ProposedIdAsync(target, target.Owner, conversation);
        await ProposedIdAsync(target, target.Owner, another);
        await ProposedIdAsync(target, colleague, conversation);
        // The same conversation id in another tenant.
        await ProposedIdAsync(other, other.Owner, conversation);
        using var client = User(target.Tenant, target.Owner);
        using (var confirmed = await ConfirmAsync(client, first))
        {
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        }

        var listed = await ListAsync(client, conversation);
        using var withoutConversation = await client.GetAsync("/pending-actions", Ct);

        Assert.Equal(
            [(first, "Confirmed", false), (second, "Pending", true)],
            listed.Select(item =>
                (
                    item.GetProperty("id").GetGuid(),
                    item.GetProperty("status").GetString()!,
                    item.GetProperty("result").ValueKind == JsonValueKind.Null
                )
            )
        );
        Assert.Equal(HttpStatusCode.BadRequest, withoutConversation.StatusCode);
    }

    /// <summary>
    /// FR-010: the card's text holds the establishment's name, which a user typed. It travels in
    /// the tool's result and in the responses, and reaches no log line and no trace tag.
    /// </summary>
    [Fact]
    public async Task No_text_of_a_proposal_reaches_a_log_line_or_a_trace_tag()
    {
        using var logs = new LogCapture();
        await using var api = db.Api.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logs.Attach)
        );
        var target = await NewTargetAsync(db);
        await using (var session = await SessionAsync(target.Tenant))
        {
            await session.ExecuteAsync(
                "UPDATE core.establishments SET name = $1 WHERE id = $2",
                $"Kitchen of {Marker}",
                target.Establishment
            );
            await session.CommitAsync();
        }
        var conversation = Guid.NewGuid();
        using var client = api.CreateClient(
            ApiFactory.CreateToken(target.Tenant.ToString(), target.Owner)
        );

        var proposal = await ProposeAsync(target, target.Owner, conversation, api);
        var cancelled = await ProposeAsync(target, target.Owner, conversation, api);
        var listed = await client.GetStringAsync(
            $"/pending-actions?conversationId={conversation}",
            Ct
        );
        using var cancel = await CancelAsync(client, cancelled.GetProperty("id").GetGuid());
        using var confirm = await ConfirmAsync(client, proposal.GetProperty("id").GetGuid());

        // The marker did travel.
        Assert.Contains(Marker, proposal.GetRawText());
        Assert.Contains(Marker, listed);
        Assert.Contains(Marker, await cancel.Content.ReadAsStringAsync(Ct));
        Assert.Contains(Marker, await confirm.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Contains(logs.Lines, line => line.Contains($"MCP tool call {Tool} Allowed"));
        // "Quolmsby" alone also catches an encoded space.
        Assert.DoesNotContain(logs.Lines, line =>
            line.Contains("Quolmsby", StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain(logs.Tags, tag =>
            tag.Contains("Quolmsby", StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain(await AuditRows.TextOfAsync(db, target.Tenant), text =>
            text.Contains("Quolmsby")
        );
    }

    /// <summary>A delegated token as the gateway mints it for a message of <paramref name="conversation"/>.</summary>
    private static string Delegated(
        WebApplicationFactory<Program> api,
        Target target,
        string sub,
        Guid conversation,
        Guid? establishment = null
    ) =>
        McpServerTests.DelegatedToken(
            api,
            target.Tenant,
            sub,
            establishment: establishment ?? target.Establishment,
            customize: token => token.Claims["conversation_id"] = conversation.ToString()
        );

    /// <summary>Calls the tool as the chat does; returns the proposal it answers.</summary>
    private async Task<JsonElement> ProposeAsync(
        Target target,
        string sub,
        Guid conversation,
        WebApplicationFactory<Program>? api = null
    )
    {
        api ??= db.Api;
        await using var client = await McpServerTests.ConnectAsync(
            api,
            Delegated(api, target, sub, conversation)
        );
        var result = await client.CallToolAsync(Tool, cancellationToken: Ct);
        Assert.NotEqual(true, result.IsError);
        return JsonDocument.Parse(Text(result)).RootElement;
    }

    private async Task<Guid> ProposedIdAsync(Target target, string sub, Guid conversation) =>
        (await ProposeAsync(target, sub, conversation)).GetProperty("id").GetGuid();

    private HttpClient User(Guid tenant, string sub) =>
        db.Api.CreateClient(ApiFactory.CreateToken(tenant.ToString(), sub));

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid id) =>
        client.PostAsync($"/pending-actions/{id}/confirm", null, Ct);

    private static Task<HttpResponseMessage> CancelAsync(HttpClient client, Guid id) =>
        client.PostAsync($"/pending-actions/{id}/cancel", null, Ct);

    private static async Task<JsonElement[]> ListAsync(HttpClient client, Guid conversation) =>
        [
            .. (
                await client.GetFromJsonAsync<JsonElement>(
                    $"/pending-actions?conversationId={conversation}",
                    Ct
                )
            ).EnumerateArray(),
        ];

    private Task<Session> SessionAsync(Guid tenant) =>
        Session.BeginAsync(db.ConnectionString("app_core"), tenant);

    private static Task<long> RowsAsync(Session session, string table) =>
        session.ScalarAsync<long>($"SELECT count(*) FROM core.{table}");

    private async Task<string> StatusAsync(Guid tenant, Guid id)
    {
        await using var session = await SessionAsync(tenant);
        return await session.ScalarAsync<string>(
            "SELECT status FROM core.pending_actions WHERE id = $1",
            id
        );
    }

    /// <summary>Moves the proposal's ten minutes into the past.</summary>
    private async Task ExpireAsync(Guid tenant, Guid id)
    {
        await using var session = await SessionAsync(tenant);
        await session.ExecuteAsync(
            """
            UPDATE core.pending_actions
            SET created_at = now() - interval '11 minutes', expires_at = now() - interval '1 minute'
            WHERE id = $1
            """,
            id
        );
        await session.CommitAsync();
    }

    /// <summary>No inspection, no message to the AI service and no start counted.</summary>
    private async Task AssertNothingRanAsync(Guid tenant)
    {
        await using var session = await SessionAsync(tenant);
        Assert.Equal(0L, await RowsAsync(session, "inspections"));
        Assert.Equal(0L, await RowsAsync(session, "outbox_messages"));
        Assert.Equal(0L, await RowsAsync(session, "inspection_counts"));
    }

    private static bool IsNull(JsonElement item, string property) =>
        item.GetProperty(property).ValueKind == JsonValueKind.Null;

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));
}
