using System.Security.Cryptography;
using System.Text;
using DotNet.Testcontainers.Builders;
using Normetry.AppHost;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;
using Xunit;

namespace Normetry.IntegrationTests.Messaging;

/// <summary>
/// A broker started the way the AppHost starts it: it imports <c>deploy/rabbitmq/definitions.json</c>,
/// completed by <see cref="BrokerDefinitions.Complete"/> with passwords of the run, and holds the
/// two service users. Without Docker the tests are skipped, except in CI, where they fail.
/// </summary>
public sealed class DefinitionsBrokerFixture : IAsyncLifetime
{
    public const string Admin = "admin";
    private const int AmqpPort = 5672;

    private readonly Dictionary<string, string> passwords = new()
    {
        [BrokerDefinitions.CoreUser] = NewPassword(),
        [BrokerDefinitions.AiUser] = NewPassword(),
        [Admin] = NewPassword(),
    };
    private RabbitMqContainer? container;
    private string? skipReason;

    public async ValueTask InitializeAsync()
    {
        var deploy = Path.Combine(AppContext.BaseDirectory, "rabbitmq");
        var definitions = BrokerDefinitions.Complete(
            await File.ReadAllTextAsync(Path.Combine(deploy, BrokerDefinitions.FileName)),
            passwords[BrokerDefinitions.CoreUser],
            passwords[BrokerDefinitions.AiUser],
            Admin,
            passwords[Admin]
        );
        try
        {
            container = new RabbitMqBuilder("rabbitmq:4.3-alpine")
                .WithUsername(Admin)
                .WithPassword(passwords[Admin])
                .WithResourceMapping(
                    Encoding.UTF8.GetBytes(definitions),
                    FilePath.Of($"{BrokerDefinitions.Directory}/{BrokerDefinitions.FileName}")
                )
                .WithResourceMapping(
                    await File.ReadAllBytesAsync(
                        Path.Combine(deploy, BrokerDefinitions.ConfigFileName)
                    ),
                    FilePath.Of(
                        $"{BrokerDefinitions.ConfigDirectory}/{BrokerDefinitions.ConfigFileName}"
                    )
                )
                .Build();
            await container.StartAsync(TestContext.Current.CancellationToken);
        }
        catch (DockerUnavailableException error)
            when (Environment.GetEnvironmentVariable("CI") is null)
        {
            skipReason = $"Docker is not available: {error.Message}";
        }
    }

    public void SkipWithoutDocker()
    {
        if (skipReason is not null)
        {
            Assert.Skip(skipReason);
        }
    }

    /// <summary>A connection as one of the users of the definitions.</summary>
    public Task<IConnection> ConnectAsync(string user) =>
        new ConnectionFactory
        {
            Uri = new Uri(
                $"amqp://{user}:{passwords[user]}@{container!.Hostname}:{container.GetMappedPublicPort(AmqpPort)}"
            ),
        }.CreateConnectionAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (container is not null)
        {
            await container.DisposeAsync();
        }
    }

    private static string NewPassword() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
}
