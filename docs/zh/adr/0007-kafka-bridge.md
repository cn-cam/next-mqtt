# ADR 0007：带客户端依赖的 Kafka 桥接

- 状态：已接受
- 日期：2026-11-25

## 背景

ADR 0001 规定运行时 NuGet 包必须经过 ADR 与许可审查。NATS 桥接不需要依赖，因为其协议是文本命令集；Kafka 是带版本协商、元数据发现、批处理和压缩的二进制协议，自己正确实现生产者需要数周工作，并会成为维护负担。

## 决定

1. 引入 `Confluent.Kafka`（Apache-2.0）作为唯一运行时 NuGet 依赖，仅供 `NextMqtt.Broker` 的 Kafka 桥接使用。
2. 桥接沿用现有集成形状：主题过滤器、有界队列、单个后台生产者、集群内仅源节点转发，以及与 webhook/NATS 相同的计数与日志。
3. 配置位于 `Integrations:Kafka`（`BootstrapServers`、`TopicPrefix`、`Filter`、`MaxQueue`、`ClientId`、`LingerMs`、`Compression`）。
4. `Enabled` 为 false 或客户端无法连接集群时，Broker 仍正常启动；桥接在后台重试，而不是让启动失败。
5. 镜像体积：客户端大约增加 3 MB，可以接受，并记录在 `docs/legal/third-party-licenses.md`。

## 影响

“无运行时依赖”变成“Kafka 桥接有一个经评审的依赖”，NOTICE 与许可清单必须列出；桥接是可选的，不启用只承担镜像体积；Kafka 协议升级交给客户端库；若依赖停止维护，可以移除桥接而不触碰 Broker 核心。

## 后续

1. 添加包与许可表条目。
2. 实现生产者，按与 NATS 相同的点/下划线规则映射主题。
3. 增加由 `NEXTMQTT_KAFKA_BOOTSTRAP` 控制的集成测试，以及配置与主题映射的单元测试。
