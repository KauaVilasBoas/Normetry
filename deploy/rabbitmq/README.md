# RabbitMQ definitions

`definitions.json` holds what the broker between the core and the AI service needs: the topology of
`src/shared/contracts/messages/README.md` (both exchanges, the four queues with their dead-letter
queues, the bindings) and one user per service with what it may do. `90-normetry.conf` tells the
broker to import the file at every start, before it accepts connections. The import does not
overwrite what the broker already holds.

| User | Configure | Write | Read | Topic write on `normetry.events` |
|---|---|---|---|---|
| `normetry-core` | nothing | `normetry.events` | `core.document-status`, `core.inspection-status` | `document.uploaded`, `document.deleted`, `inspection.requested` (any version) |
| `normetry-ai` | nothing | `normetry.events` | `ai.documents`, `ai.inspections` | the three document and four inspection result keys (any version) |

The broker checks the extra routing keys of the `CC` and `BCC` headers against the same topic
permission, so a service cannot reach the other service's queues through them either.

The services declare nothing. A user allowed to declare an exchange could bind it into
`normetry.events` and publish any routing key through it, so declaring stays with the broker. A
change to the contract's topology changes this file in the same pull request; the core's
`BrokerPermissionsTests` load it and fail when it no longer matches.

## Passwords

The file holds none: each service user's `password_hash` is empty, so nobody can sign in with it as
it is. Whoever starts the broker fills in the hashes (RabbitMQ's salted SHA-256, see
`BrokerDefinitions.Complete` in `src/core/Normetry.AppHost`) and adds an administrator, since a new
broker that imports definitions creates no default user.

- Locally, the AppHost does this when it creates the container: it generates `rabbitmq-password`
  (the administrator, used only by its health check), `rabbitmq-core-password` and
  `rabbitmq-ai-password`, keeps them in its user secrets, writes the completed file and the
  configuration into `/etc/rabbitmq/`, and hands the core and the AI service the AMQP URI of their
  own user. The data volume keeps the users, so the passwords must not change once generated.
- The tests do the same with passwords of the run (`DefinitionsBrokerFixture` in the core,
  `tests/test_rabbitmq.py` in the AI service).

## Deploy

ADR 005 plans Azure Service Bus in production, which has no per-routing-key permission. The same
split holds there with one entity per direction (a topic or queue for core → ai messages, another
for ai → core) and a managed identity per service: `Azure Service Bus Data Sender` only on the
entity it publishes to and `Azure Service Bus Data Receiver` only on its own subscription or queue,
with no connection string or shared access key in either service.

A deploy that keeps RabbitMQ loads this file the same way, with the hashes made from secrets kept in
Key Vault (or GitHub Actions secrets) by the deploy pipeline. A broker already running gets the same
users from `rabbitmqctl add_user`, `set_permissions -p / <user> '^$' '^normetry\.events$' '<read>'`
and `set_topic_permissions -p / <user> normetry.events '<write>' '^$'`, with the regular expressions
of `definitions.json`, or from `POST /api/definitions` when the management plugin is on.
