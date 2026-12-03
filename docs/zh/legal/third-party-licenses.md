# 第三方许可

核心 Broker、协议编解码与 HTTP API 只使用 .NET 10 平台。Kafka 与 RabbitMQ 桥接增加两个可选、经评审的运行时依赖；两者都关闭时，Broker 没有第三方 NuGet 依赖。

## 构建与测试工具

不随运行时分发：

| 组件 | 版本 | 许可 | 范围 |
| --- | --- | --- | --- |
| xunit | 2.9.x | Apache-2.0 | 仅测试 |
| xunit.runner.visualstudio | 3.1.x | Apache-2.0 | 仅测试 |
| Microsoft.NET.Test.Sdk | 18.x | MIT | 仅测试 |
| coverlet.collector | 10.x | MIT | 仅测试 |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.x | MIT | 仅测试 |
| dotnet-reportgenerator-globaltool | 5.6.x | Apache-2.0 | 覆盖率报告生成 |
| Vue | 3.5.x | MIT | 控制台 |
| Vue Router | 4.x | MIT | 控制台 |
| Pinia | 3.x | MIT | 控制台 |
| Vite | 7.x | MIT | 控制台构建 |
| VitePress | 1.6.x | MIT | 文档站 |

## 随运行时分发

控制台是静态 bundle；下列服务端包由 Broker 进程加载，JavaScript 包编译进 bundle。

| 组件 | 版本 | 许可 | 用途 |
| --- | --- | --- | --- |
| Vue | 3.5.x | MIT | UI 框架 |
| Vue Router | 4.x | MIT | 客户端路由 |
| Pinia | 3.x | MIT | 会话与 UI 状态 |
| Confluent.Kafka | 2.6.x | Apache-2.0 | 可选 Kafka 桥接的服务端生产者（ADR 0007） |
| RabbitMQ.Client | 7.3.x | Apache-2.0（从 Apache-2.0 OR MPL-2.0 中选择） | 可选 RabbitMQ 桥接（ADR 0008） |
| mqtt (MQTT.js) | 5.16.x | MIT | 调试器使用的浏览器 MQTT 3.1.1 / 5.0 客户端 |
| mqtt-packet | 9.x | MIT | 报文编码与解码 |
| readable-stream | 4.x | MIT | 流实现 |
| ws | 8.x | MIT | WebSocket 传输（浏览器构建） |
| worker-timers | 8.x | MIT | 后台标签页节流下仍可用的 keep-alive 定时器 |
| buffer / process / events | 6.x / 0.11.x / 3.x | MIT | 浏览器 polyfill |
| ieee754 | 1.2.x | BSD-3-Clause | `buffer` 使用的数值辅助 |
| split2 | 4.x | ISC | 流分帧 |
| lru-cache | 10.x | ISC | 客户端缓存 |

`web/package-lock.json` 中其余传递依赖均为 MIT、ISC、BSD-2-Clause、BSD-3-Clause 或 0BSD，均与 Apache-2.0 兼容。`typescript`（Apache-2.0）与 Vite 工具链只在构建时运行，不随产品分发。

容器基础镜像（`mcr.microsoft.com/dotnet/...`、`node:...`、如使用的 `nginx`）按各自许可分发，未内联到本仓库。

新增依赖时必须更新此表，并确认许可与 Apache-2.0 兼容。
