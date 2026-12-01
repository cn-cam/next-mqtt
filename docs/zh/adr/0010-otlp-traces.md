# ADR 0010：不引入追踪 SDK 的 OTLP 追踪与 JSON 日志

- 状态：已接受
- 日期：2026-11-30

## 背景

运维需要从 CONNECT 一路跟踪消息经过路由、本地投递和跨节点转发。审计清单要求 OpenTelemetry 追踪、以 `clientId`、`nodeId`、`messageId` 关联的结构化日志，以及插件生命周期耗时。仓库规则要求运行时项目引入第三方 NuGet 前必须有 ADR（ADR 0001）。OpenTelemetry .NET SDK 是较大的依赖树并自带导出器，而 Broker 只需要三件事：带父子关系和标准 ID 的跨度、向采集器的 OTLP 导出、采样开关与批队列。`System.Diagnostics.ActivitySource` 已提供第一项，OTLP/HTTP JSON 是 OpenTelemetry 规范的稳定部分。

## 决定

使用内置 `ActivitySource` 做埋点，自己提供小型批导出器，把 OTLP/HTTP JSON POST 到 `/v1/traces`，不引用 OpenTelemetry SDK 或导出器包。追踪默认关闭，`Tracing:Enabled` 注册监听器；导出器使用有界队列，采集器慢时丢跨度，绝不阻塞发布；追踪上下文通过集群发布消息的可选 `traceParent` 字段传播；按 trace id 做头部采样；结构化日志使用 `ILogger` 作用域和内置 JSON 控制台格式化器。

## 影响

无需修补或审查追踪 SDK，导出器由本项目测试覆盖；不会自动埋点 ASP.NET Core、HTTP 客户端或运行时库，只有 Broker 调用 `BrokerTracing.Source` 的地方有跨度；不支持 OTLP/gRPC 与 protobuf，采集器需接受 OTLP/HTTP JSON；JSON 体积大于 protobuf，但批次有界且丢跨度而不反压；未来需要完整 SDK 时，接缝在导出器。

## 后续

1. 只有 Broker 增加数据库/客户端调用时才补相应埋点。
2. 通过 `/metrics` 暴露导出器丢弃计数。
3. JSON 体积成为问题时再评估 protobuf 或 gRPC。
