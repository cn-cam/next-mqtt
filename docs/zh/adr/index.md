# 架构决策记录

记录影响仓库结构、难以逆转的决定。

| ADR | 决定 |
| --- | --- |
| [0001](0001-modular-monolith.md) | 模块化单体，运行时无 NuGet 依赖 |
| [0002](0002-cluster-transport.md) | 签名 HTTP gossip，不引入共识存储 |
| [0003](0003-in-memory-state.md) | 0.1 使用内存状态 |
| [0004](0004-dashboard-stack.md) | Vue 3 不引入组件框架 |
| [0005](0005-extension-interfaces.md) | 扩展接口，不提供插件 ABI |
| [0006](0006-extension-host.md) | 第一方扩展宿主 |
| [0007](0007-kafka-bridge.md) | Kafka 桥接，一个经评审的客户端依赖 |
| [0008](0008-rabbitmq-bridge.md) | RabbitMQ 桥接，第二个经评审的依赖 |
| [0009](0009-integration-client-dependencies.md) | 集成客户端保持为固定版本包，不内联源码 |
| [0010](0010-otlp-traces.md) | 不引入追踪 SDK 的 OTLP 追踪与 JSON 日志 |
| [0011](0011-consistency.md) | 一致性与失败语义 |
| [0012](0012-storage-format-versioning.md) | 所有落盘格式带版本 |
| [0013](0013-plugin-reload.md) | 插件原子重载与有界生命周期回调 |
| [0014](0014-dashboard-managed-users.md) | 控制台管理账号与文件用户存储 |
| [0015](0015-dashboard-managed-acl.md) | 控制台管理 ACL 与实时快照 |

英文 ADR 为权威版本；本页与各 ADR 摘要保持同一结构。
