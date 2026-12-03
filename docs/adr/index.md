# Architecture decision records

Decisions that shape the repository and are expensive to reverse.

| ADR | Decision |
| --- | --- |
| [0001](0001-modular-monolith.md) | Modular monolith, no runtime NuGet dependencies |
| [0002](0002-cluster-transport.md) | Signed HTTP gossip instead of a consensus store |
| [0003](0003-in-memory-state.md) | In-memory state for 0.1 |
| [0004](0004-dashboard-stack.md) | Vue 3 without a component framework |
| [0005](0005-extension-interfaces.md) | Extension interfaces, no plugin ABI |
| [0006](0006-extension-host.md) | First-party in-process extension host |
| [0007](0007-kafka-bridge.md) | Kafka bridge with one reviewed client dependency |
| [0008](0008-rabbitmq-bridge.md) | RabbitMQ bridge with a second reviewed dependency |
| [0009](0009-integration-client-dependencies.md) | Keep integration clients as pinned packages, do not vendor |
| [0010](0010-otlp-traces.md) | OTLP traces and JSON logs without a tracing SDK |
| [0011](0011-consistency.md) | Consistency and failure semantics |
| [0012](0012-storage-format-versioning.md) | Version every on-disk format |
| [0013](0013-plugin-reload.md) | Atomic plugin reload and bounded lifecycle callbacks |
| [0014](0014-dashboard-managed-users.md) | Dashboard-managed accounts with a file-backed user store |
| [0015](0015-dashboard-managed-acl.md) | Dashboard-managed ACL rules with a live snapshot |

English ADRs are authoritative. The Chinese, Japanese and Korean sites summarise
them.
