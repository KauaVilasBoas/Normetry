# 014. Let the broker declare the topology and give each service its own user

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

The core and the AI service exchange events through RabbitMQ (ADR 005). Both connected with the same broker user, and each declared the exchanges and queues it used. Consumers trust the `tenantId` of a message's envelope, so anyone holding that one credential could publish a forged status event or a `DocumentDeleted` for any tenant (#91).

RabbitMQ limits a user with two kinds of rules: vhost permissions (configure, write and read regular expressions over exchange and queue names) and topic permissions (a regular expression over the routing keys the user may publish to a topic exchange). A user who may configure can declare a new exchange, bind it into `normetry.events` and publish any routing key through it, which gets around the topic permissions.

## Decision

- The broker declares the whole topology from `deploy/rabbitmq/definitions.json`, loaded at every start: both exchanges, the four queues, their dead-letter queues and the bindings. The services declare nothing; they only look up what they use.
- Each service connects as its own user. `normetry-core` and `normetry-ai` may configure nothing, may write only to `normetry.events`, may read only their own queues, and may publish only their own routing keys (topic permissions on `normetry.events`).
- The file holds no password. The AppHost generates each user's password, keeps it in its user secrets, writes the salted hashes into the copy it gives the broker, and hands each service the AMQP URI of its own user.
- Consumers keep validating the envelope as before. The broker limits who can publish a routing key; it does not replace the checks on tenant, establishment and message version.

## Consequences

- A leaked credential of one service can publish only that service's events, and cannot read or redirect the other service's queues.
- A topology change touches `definitions.json` in the same pull request as the contract. `BrokerPermissionsTests` loads the file and checks that it declares the contract's queues and that each user publishes only its own routing keys, consumes only its own queues, and declares or binds nothing.
- Passwords live in the broker's data volume once generated, so changing one means recreating the users.
- The deploy needs the same split. On Azure Service Bus, which has no per-routing-key permission, that is one entity per direction and a managed identity per service with Data Sender or Data Receiver only on its own entities. A deploy that keeps RabbitMQ loads the same file with hashes made from its secret store.

## Alternatives considered

- **Keep one user and sign each message** — every consumer would need key handling and verification code, for a risk the broker can already stop.
- **Let each service keep declaring, with configure limited to its own names** — a service that may declare an exchange can bind it into `normetry.events` and route any key through it, and two services that declare leave the topology defined in two places.
- **Create the users with `rabbitmqctl` or the management API after start** — the services could connect before the users exist, and the setup would need its own wait and retry; a definitions file is applied before the broker accepts connections.
