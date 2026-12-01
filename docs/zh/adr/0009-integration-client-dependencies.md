# ADR 0009：集成客户端保持为固定版本包，不内联源码

- 状态：已接受
- 日期：2026-11-25

## 背景

Kafka 与 RabbitMQ 桥接依赖 `Confluent.Kafka`（ADR 0007）与 `RabbitMQ.Client`（ADR 0008）。两者许可都允许把源码复制进仓库：

| 包 | 许可 | 源码内联可行？ |
| --- | --- | --- |
| `Confluent.Kafka` | Apache-2.0 | 只有 C# 包装层。协议实现在 `librdkafka`，按平台以 BSD-2-Clause 的 `librdkafka.redist` 分发。 |
| `RabbitMQ.Client` | Apache-2.0 OR MPL-2.0 | 可以：纯托管 C#，源码可以复制。 |

请求是拉取源码并当作本地库，使实现“受源码控制且没有第三方依赖”。

## 决定

两者都保持为固定版本的 NuGet 依赖，**不内联**。

1. **内联 Kafka 达不到目标。** 复制包装层却仍加载原生 `librdkafka`，只是表面上受源码控制；真正实现协议的仍是二进制，仍要按架构构建或下载。
2. **内联 RabbitMQ.Client 会把安全修补责任转移给本项目。** AMQP 客户端很大，有自身依赖下限，并持续修复协议与安全问题；fork 必须手工跟踪这些修复，功能上不如固定版本包。
3. **供应链已经受控。** 版本集中在 `Directory.Packages.props`，许可义务记录在 `NOTICE` 与 `docs/legal/third-party-licenses.md`，桥接是可选的：两者都关闭时 Broker 没有第三方运行时依赖。
4. **两者都可通过自有接缝替换。** 桥接只通过很小的接口（`ProduceAsync`、`BasicPublishAsync`）接触客户端，未来自研客户端可以替换包而不影响路由。

## 影响

升级客户端只改一个文件的版本，不需要合并源码；`dotnet restore` 需要 NuGet 源，离线构建使用本地镜像（`NEXTMQTT_NUGET_MIRROR`）而不是内联树；审查者可以从 `Directory.Packages.props` 审计确切版本，合规工作流保持品牌与许可文件诚实；若未来要求完全源码可见的构建，路径是只内联 `RabbitMQ.Client`（纯托管），Kafka 仍保留为单独评审的原生包，届时本 ADR 会被取代。

## 后续

1. 保持版本固定，不使用浮动范围。
2. 任一包改变许可模式时重新检查许可。
3. 如果客户要求零外部运行时二进制的构建，重新评估。
