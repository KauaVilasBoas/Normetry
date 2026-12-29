using Normetry.AppHost;
using static Normetry.AppHost.AppHostConstants;

var builder = DistributedApplication.CreateBuilder(args);

var internalToken = builder.AddGeneratedSecret("internal-token");
var passwords = builder.AddDatabasePasswords();
var broker = builder.AddNormetryRabbitMQ();

var postgres = builder.AddNormetryPostgres(passwords);

// Fixed port so the token issuer (http://localhost:8180/realms/normetry) is stable across runs.
// Plain http even when the dev certificate is trusted: Aspire would otherwise serve this endpoint
// over https and change the issuer the API (appsettings.json) and the web app expect.
var keycloak = builder
    .AddKeycloak("keycloak", port: 8180)
    .WithoutHttpsCertificate()
    .WithBindMount(
        $"{DeployDirectory}/keycloak/themes/normetry",
        "/opt/keycloak/themes/normetry",
        isReadOnly: true
    )
    .WithArgs(
        "--spi-theme--static-max-age=-1",
        "--spi-theme--cache-themes=false",
        "--spi-theme--cache-templates=false"
    )
    .WithRealmImport($"{DeployDirectory}/keycloak/normetry-realm.json");

// Azurite (Azure Blob Storage locally; the same SDK reaches Azure in production). The AppHost
// creates the documents container on startup; the data volume keeps the uploaded files, which
// core.document_versions points to.
var storage = builder.AddAzureStorage("storage").RunAsEmulator(azurite => azurite.WithDataVolume());
var blobs = storage.AddBlobs("blobs");
storage.AddBlobContainer("documents-container", DocumentsContainer);

var coreMigrate = builder.AddCoreMigrations(postgres, passwords.CoreOwner);
var aiMigrate = builder.AddAiMigrations(postgres, passwords.AiOwner);
builder.AddCorpusIngest(postgres, passwords.CorpusIngestor, aiMigrate);
var ai = builder
    .AddAiService(postgres, passwords.AppAi, internalToken, broker, blobs, aiMigrate)
    .WithInternalTokenHealthCheck(internalToken);
var api = builder.AddCoreApi(
    postgres,
    passwords.AppCore,
    passwords.CoreDispatcher,
    internalToken,
    keycloak,
    ai,
    broker,
    blobs,
    coreMigrate
);

// The chat calls the core's MCP server (/mcp) with the delegated token of each message (ADR 018).
// The API already references the AI service, so this is only the address: the AI service does
// not wait for the API, and answers without tools until it is up.
ai.WithEnvironment("NORMETRY_CORE_URL", api.GetEndpoint("http"));
builder.AddWebApp(api, keycloak);

builder.Build().Run();
