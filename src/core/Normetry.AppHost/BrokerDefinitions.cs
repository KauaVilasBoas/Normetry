using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Normetry.AppHost;

/// <summary>
/// The broker's definitions (<c>deploy/rabbitmq/definitions.json</c>): the contract's topology, one
/// user per service and what each may do. The file holds no password: <see cref="Complete"/> adds
/// each service user's hash and the administrator, and the broker imports the result at start
/// (<c>deploy/rabbitmq/90-normetry.conf</c>). Linked into the integration tests, which load the
/// same definitions.
/// </summary>
internal static class BrokerDefinitions
{
    public const string CoreUser = "normetry-core";
    public const string AiUser = "normetry-ai";

    /// <summary>Where the configuration file tells the broker to read the definitions.</summary>
    public const string Directory = "/etc/rabbitmq";

    public const string FileName = "definitions.json";

    /// <summary>The broker reads every file here; the configuration file goes in it.</summary>
    public const string ConfigDirectory = "/etc/rabbitmq/conf.d";

    public const string ConfigFileName = "90-normetry.conf";

    private const string HashingAlgorithm = "rabbit_password_hashing_sha256";
    private const int SaltBytes = 4;

    /// <summary>
    /// The definitions with each service user's password hash, plus an administrator with every
    /// permission (the AppHost's health check; a test's own setup). A blank node that imports
    /// definitions creates no default user, so the administrator has to be in them.
    /// </summary>
    public static string Complete(
        string definitions,
        string corePassword,
        string aiPassword,
        string adminUser,
        string adminPassword
    )
    {
        var root = JsonNode.Parse(definitions)!.AsObject();
        var users = root["users"]!.AsArray();
        SetPassword(users, CoreUser, corePassword);
        SetPassword(users, AiUser, aiPassword);
        users.Add(
            new JsonObject
            {
                ["name"] = adminUser,
                ["password_hash"] = Hash(adminPassword),
                ["hashing_algorithm"] = HashingAlgorithm,
                ["tags"] = new JsonArray("administrator"),
            }
        );
        root["permissions"]!
            .AsArray()
            .Add(
                new JsonObject
                {
                    ["user"] = adminUser,
                    ["vhost"] = "/",
                    ["configure"] = ".*",
                    ["write"] = ".*",
                    ["read"] = ".*",
                }
            );
        return root.ToJsonString();
    }

    private static void SetPassword(JsonArray users, string name, string password)
    {
        var user = users.SingleOrDefault(user => (string?)user?["name"] == name)
            ?? throw new InvalidOperationException($"The broker definitions have no user {name}.");
        user["password_hash"] = Hash(password);
    }

    /// <summary>
    /// RabbitMQ's SHA-256 password hash: base64 of a random 4-byte salt followed by the SHA-256 of
    /// the salt and the UTF-8 password.
    /// </summary>
    private static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = SHA256.HashData([.. salt, .. Encoding.UTF8.GetBytes(password)]);
        return Convert.ToBase64String([.. salt, .. hash]);
    }
}
