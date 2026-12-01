using Normetry.Infrastructure.Messaging;
using RabbitMQ.Client;

namespace Normetry.IntegrationTests.Messaging;

/// <summary>
/// The core's side of the contract's topology (<c>src/shared/contracts/messages/README.md</c>),
/// declared by a test as the broker's definitions would (<c>deploy/rabbitmq/definitions.json</c>):
/// the services declare nothing. <c>BrokerPermissionsTests</c> declares it again over the real
/// definitions, so the two cannot drift apart.
/// </summary>
internal static class TestTopology
{
    public const string DeadLetter = "normetry.dead-letter";
    public const string DocumentStatusDeadLetterQueue = "core.document-status.dead-letter";
    public const string InspectionStatusDeadLetterQueue = "core.inspection-status.dead-letter";

    /// <summary>A message gets five deliveries, then goes to the dead-letter queue.</summary>
    public const int DeliveryLimit = 4;

    public static readonly string[] DocumentStatusRoutingKeys =
    [
        Application.Documents.DocumentIngestionStarted.RoutingKey,
        Application.Documents.DocumentIndexed.RoutingKey,
        Application.Documents.DocumentIngestionFailed.RoutingKey,
    ];

    public static readonly string[] InspectionStatusRoutingKeys =
    [
        Application.Inspections.InspectionStarted.RoutingKey,
        Application.Inspections.InspectionProgressed.RoutingKey,
        Application.Inspections.InspectionCompleted.RoutingKey,
        Application.Inspections.InspectionFailed.RoutingKey,
    ];

    /// <summary>Both exchanges. Idempotent, as long as the arguments match the contract.</summary>
    public static async Task DeclareExchangesAsync(
        IChannel channel,
        CancellationToken cancellationToken
    )
    {
        await channel.ExchangeDeclareAsync(
            Topology.Events,
            ExchangeType.Topic,
            durable: true,
            cancellationToken: cancellationToken
        );
        await channel.ExchangeDeclareAsync(
            DeadLetter,
            ExchangeType.Direct,
            durable: true,
            cancellationToken: cancellationToken
        );
    }

    /// <summary>The document status queue, its dead-letter queue and their bindings.</summary>
    public static Task DeclareDocumentStatusQueueAsync(
        IChannel channel,
        CancellationToken cancellationToken
    ) =>
        DeclareConsumedQueueAsync(
            channel,
            Topology.DocumentStatusQueue,
            DocumentStatusDeadLetterQueue,
            DocumentStatusRoutingKeys,
            cancellationToken
        );

    /// <summary>The inspection status queue, its dead-letter queue and their bindings.</summary>
    public static Task DeclareInspectionStatusQueueAsync(
        IChannel channel,
        CancellationToken cancellationToken
    ) =>
        DeclareConsumedQueueAsync(
            channel,
            Topology.InspectionStatusQueue,
            InspectionStatusDeadLetterQueue,
            InspectionStatusRoutingKeys,
            cancellationToken
        );

    /// <summary>A consumed queue's arguments: quorum, dead-lettered under its own name.</summary>
    public static Dictionary<string, object?> ConsumedQueueArguments(string queue) =>
        new()
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = DeadLetter,
            ["x-dead-letter-routing-key"] = queue,
            ["x-delivery-limit"] = DeliveryLimit,
        };

    /// <summary>A queue the core consumes, its dead-letter queue and their bindings.</summary>
    private static async Task DeclareConsumedQueueAsync(
        IChannel channel,
        string queue,
        string deadLetterQueue,
        string[] routingKeys,
        CancellationToken cancellationToken
    )
    {
        await DeclareExchangesAsync(channel, cancellationToken);
        await channel.QueueDeclareAsync(
            queue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: ConsumedQueueArguments(queue),
            cancellationToken: cancellationToken
        );
        foreach (var key in routingKeys)
        {
            await channel.QueueBindAsync(
                queue,
                Topology.Events,
                key,
                cancellationToken: cancellationToken
            );
        }
        await channel.QueueDeclareAsync(
            deadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" },
            cancellationToken: cancellationToken
        );
        await channel.QueueBindAsync(
            deadLetterQueue,
            DeadLetter,
            queue,
            cancellationToken: cancellationToken
        );
    }
}
