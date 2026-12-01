using Normetry.AppHost;
using Normetry.Application.Documents;
using Normetry.Application.Inspections;
using Normetry.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Xunit;

namespace Normetry.IntegrationTests.Messaging;

/// <summary>
/// Each service's broker user, as the AppHost's definitions create it, may publish only its own
/// routing keys and consume only its own queues; anything else closes the channel with
/// ACCESS_REFUSED. Neither may declare or bind anything: a user that could declare an exchange
/// could bind it to <c>normetry.events</c> and publish through it, past the routing-key check.
/// </summary>
public sealed class BrokerPermissionsTests : IClassFixture<DefinitionsBrokerFixture>
{
    private const string Core = BrokerDefinitions.CoreUser;
    private const string Ai = BrokerDefinitions.AiUser;

    private static readonly string[] CoreKeys =
    [
        DocumentUploaded.RoutingKey,
        DocumentDeleted.RoutingKey,
        InspectionRequested.RoutingKey,
    ];

    private static readonly string[] AiKeys =
    [
        .. TestTopology.DocumentStatusRoutingKeys,
        .. TestTopology.InspectionStatusRoutingKeys,
    ];

    private static readonly string[] CoreQueues =
    [
        Topology.DocumentStatusQueue,
        Topology.InspectionStatusQueue,
    ];

    private static readonly string[] AiQueues = ["ai.documents", "ai.inspections"];

    /// <summary>Nobody consumes them but an operator, as the administrator.</summary>
    private static readonly string[] DeadLetterQueues =
    [
        .. CoreQueues.Concat(AiQueues).Select(queue => $"{queue}.dead-letter"),
    ];

    private readonly DefinitionsBrokerFixture broker;

    public BrokerPermissionsTests(DefinitionsBrokerFixture broker)
    {
        broker.SkipWithoutDocker();
        this.broker = broker;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, string, bool> Publishes() =>
        Cases(Core, CoreKeys, AiKeys).Concat(Cases(Ai, AiKeys, CoreKeys)).ToTheoryData();

    public static TheoryData<string, string, bool> Consumes() =>
        Cases(Core, CoreQueues, [.. AiQueues, .. DeadLetterQueues])
            .Concat(Cases(Ai, AiQueues, [.. CoreQueues, .. DeadLetterQueues]))
            .ToTheoryData();

    [Theory]
    [MemberData(nameof(Publishes))]
    public async Task A_service_user_publishes_only_its_own_routing_keys(
        string user,
        string routingKey,
        bool allowed
    )
    {
        // Mandatory and confirmed: an allowed key must also reach the other service's queue.
        var refusal = await ReplyCodeAsync(user, channel =>
            channel
                .BasicPublishAsync(
                    Topology.Events,
                    routingKey,
                    mandatory: true,
                    new BasicProperties(),
                    "{}"u8.ToArray(),
                    Ct
                )
                .AsTask()
        );

        Assert.Equal(allowed ? null : Constants.AccessRefused, refusal);
    }

    /// <summary>
    /// Each user's own routing key on every other exchange, and the other service's queue on the
    /// default exchange, which routes by queue name past the topic permissions.
    /// </summary>
    public static TheoryData<string, string, string> OtherExchanges() =>
        new()
        {
            { Core, TestTopology.DeadLetter, DocumentUploaded.RoutingKey },
            { Core, "amq.topic", DocumentUploaded.RoutingKey },
            { Core, "amq.direct", DocumentUploaded.RoutingKey },
            { Core, "", "ai.documents" },
            { Ai, TestTopology.DeadLetter, InspectionCompleted.RoutingKey },
            { Ai, "amq.topic", InspectionCompleted.RoutingKey },
            { Ai, "amq.direct", InspectionCompleted.RoutingKey },
            { Ai, "", Topology.DocumentStatusQueue },
        };

    [Theory]
    [MemberData(nameof(OtherExchanges))]
    public async Task A_service_user_publishes_to_no_other_exchange(
        string user,
        string exchange,
        string routingKey
    )
    {
        var refusal = await ReplyCodeAsync(user, channel =>
            channel
                .BasicPublishAsync(
                    exchange,
                    routingKey,
                    mandatory: false,
                    new BasicProperties(),
                    "{}"u8.ToArray(),
                    Ct
                )
                .AsTask()
        );

        Assert.Equal(Constants.AccessRefused, refusal);
    }

    [Theory]
    [MemberData(nameof(Consumes))]
    public async Task A_service_user_consumes_only_its_own_queues(
        string user,
        string queue,
        bool allowed
    )
    {
        var refusal = await ReplyCodeAsync(user, channel =>
            channel.BasicConsumeAsync(
                queue,
                autoAck: false,
                new AsyncEventingBasicConsumer(channel),
                Ct
            )
        );

        Assert.Equal(allowed ? null : Constants.AccessRefused, refusal);
    }

    [Theory]
    [InlineData(Core, "core.document-status")]
    [InlineData(Ai, "ai.documents")]
    public async Task A_service_user_declares_and_binds_nothing(string user, string ownQueue)
    {
        Func<IChannel, Task>[] actions =
        [
            // An exchange of its own, which it could bind into normetry.events.
            channel =>
                channel.ExchangeDeclareAsync(ownQueue, ExchangeType.Fanout, cancellationToken: Ct),
            channel =>
                channel.QueueDeclareAsync(
                    ownQueue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: TestTopology.ConsumedQueueArguments(ownQueue),
                    cancellationToken: Ct
                ),
            channel =>
                channel.QueueBindAsync(ownQueue, Topology.Events, "#", cancellationToken: Ct),
            channel =>
                channel.ExchangeBindAsync(
                    Topology.Events,
                    TestTopology.DeadLetter,
                    "#",
                    cancellationToken: Ct
                ),
        ];

        foreach (var action in actions)
        {
            Assert.Equal(Constants.AccessRefused, await ReplyCodeAsync(user, action));
        }
    }

    /// <summary>
    /// Sender-selected distribution: the <c>CC</c> and <c>BCC</c> headers add routing keys to a
    /// publish, and the broker checks each against the topic permission too.
    /// </summary>
    public static TheoryData<string, string, bool> SenderSelected() =>
        new()
        {
            { "CC", InspectionFailed.RoutingKey, true },
            { "BCC", InspectionFailed.RoutingKey, true },
            { "CC", DocumentDeleted.RoutingKey, false },
            { "BCC", DocumentDeleted.RoutingKey, false },
        };

    [Theory]
    [MemberData(nameof(SenderSelected))]
    public async Task The_cc_and_bcc_routing_keys_need_the_topic_permission_too(
        string header,
        string extraKey,
        bool allowed
    )
    {
        var messageId = Guid.NewGuid().ToString();

        // The AI service's own key, with another key in the header.
        var refusal = await ReplyCodeAsync(Ai, channel =>
            channel
                .BasicPublishAsync(
                    Topology.Events,
                    InspectionCompleted.RoutingKey,
                    mandatory: true,
                    new BasicProperties
                    {
                        MessageId = messageId,
                        Headers = new Dictionary<string, object?>
                        {
                            [header] = new List<object?> { extraKey },
                        },
                    },
                    "{}"u8.ToArray(),
                    Ct
                )
                .AsTask()
        );

        Assert.Equal(allowed ? null : Constants.AccessRefused, refusal);
        Assert.False(await DeliveredAsync("ai.documents", messageId));
    }

    /// <summary>
    /// Reads the queues and routes through the bindings as the administrator, but declares
    /// nothing new: the class shares one broker, and a binding added here would hide one missing
    /// from the definitions.
    /// </summary>
    [Fact]
    public async Task The_definitions_declare_the_contracts_queues_and_bindings()
    {
        await using var connection = await broker.ConnectAsync(DefinitionsBrokerFixture.Admin);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true
            ),
            Ct
        );
        foreach (var queue in CoreQueues.Concat(AiQueues))
        {
            // Passive first: a declaration of a missing queue would create it.
            await channel.QueueDeclarePassiveAsync(queue, Ct);
            await channel.QueueDeclarePassiveAsync($"{queue}.dead-letter", Ct);
            // Declared again with the contract's arguments: any difference closes the channel
            // with PRECONDITION_FAILED.
            await DeclareAsync(channel, queue, TestTopology.ConsumedQueueArguments(queue));
            await DeclareAsync(
                channel,
                $"{queue}.dead-letter",
                new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }
            );
            // Mandatory: a missing dead-letter binding returns the message and throws.
            await channel.BasicPublishAsync(
                TestTopology.DeadLetter,
                queue,
                mandatory: true,
                new BasicProperties(),
                "{}"u8.ToArray(),
                Ct
            );
        }

        (string Key, string Queue)[] bindings =
        [
            .. CoreKeys.Select(key =>
                (key, key == InspectionRequested.RoutingKey ? "ai.inspections" : "ai.documents")
            ),
            .. TestTopology.DocumentStatusRoutingKeys.Select(key =>
                (key, Topology.DocumentStatusQueue)
            ),
            .. TestTopology.InspectionStatusRoutingKeys.Select(key =>
                (key, Topology.InspectionStatusQueue)
            ),
        ];
        foreach (var (key, queue) in bindings)
        {
            var messageId = Guid.NewGuid().ToString();
            await channel.BasicPublishAsync(
                Topology.Events,
                key,
                mandatory: true,
                new BasicProperties { MessageId = messageId },
                "{}"u8.ToArray(),
                Ct
            );
            Assert.True(await DeliveredAsync(queue, messageId), $"{key} does not reach {queue}");
        }
    }

    private static Task<QueueDeclareOk> DeclareAsync(
        IChannel channel,
        string queue,
        IDictionary<string, object?> arguments
    ) =>
        channel.QueueDeclareAsync(
            queue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments,
            cancellationToken: Ct
        );

    /// <summary>
    /// Whether <paramref name="queue"/> holds the message <paramref name="messageId"/>, read as
    /// the administrator. A confirmed publish is already enqueued, so draining the queue (other
    /// tests' messages too) finds it or proves it absent.
    /// </summary>
    private async Task<bool> DeliveredAsync(string queue, string messageId)
    {
        await using var connection = await broker.ConnectAsync(DefinitionsBrokerFixture.Admin);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
        var found = false;
        while (await channel.BasicGetAsync(queue, autoAck: true, Ct) is { } message)
        {
            found |= message.BasicProperties.MessageId == messageId;
        }
        return found;
    }

    /// <summary>
    /// Runs <paramref name="action"/> as <paramref name="user"/> on a channel with publisher
    /// confirms, and returns the reply code the broker closed the channel with, or null when the
    /// action went through.
    /// </summary>
    private async Task<int?> ReplyCodeAsync(string user, Func<IChannel, Task> action)
    {
        await using var connection = await broker.ConnectAsync(user);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true
            ),
            Ct
        );
        try
        {
            await action(channel);
            return null;
        }
        catch (Exception) when (channel.CloseReason is { } reason)
        {
            return reason.ReplyCode;
        }
    }

    private static IEnumerable<(string User, string Name, bool Allowed)> Cases(
        string user,
        string[] own,
        string[] others
    ) => own.Select(name => (user, name, true)).Concat(others.Select(name => (user, name, false)));
}

file static class TheoryDataExtensions
{
    public static TheoryData<string, string, bool> ToTheoryData(
        this IEnumerable<(string User, string Name, bool Allowed)> cases
    )
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var (user, name, allowed) in cases)
        {
            data.Add(user, name, allowed);
        }
        return data;
    }
}
