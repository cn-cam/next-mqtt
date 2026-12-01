# ADR 0001：模块化单体，运行时无 NuGet 依赖

- 状态：已接受
- 日期：2026-11-24

## 背景

Broker 需要高吞吐网络、协议帧、HTTP API 与控制台。拆成独立服务会增加运维成本和延迟；引入运行时 VM 或外部数据库也会让部署变重。

## 决定

交付一个 ASP.NET Core 进程，由四个程序集组成：`NextMqtt.Core`（协议与主题）、`NextMqtt.Broker`（Broker 引擎）、`NextMqtt.Server`（宿主与管理面）、`NextMqtt.Cli`（客户端工具）。运行时只使用 .NET 10 共享框架，第三方 NuGet 仅限测试；新增运行时依赖需要 ADR 与许可审查。

## 影响

部署只需一个镜像，无外部数据库；模块边界由项目引用和命名空间约束；0.1 不提供插件 ABI；控制台单独构建后复制到 `wwwroot`。
