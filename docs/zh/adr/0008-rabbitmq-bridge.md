# ADR 0008：带第二个经评审依赖的 RabbitMQ 桥接

- 状态：已接受
- 日期：2026-11-25

## 背景

ADR 0007 为 Kafka 桥接批准了 `Confluent.Kafka`。运维人员也运行 RabbitMQ，并希望把 MQTT 主题路由到 topic exchange。手写 AMQP 0-9-1（帧、通道、交换机声明、发布确认、心跳）比 NATS 文本协议更容易出错。

## 决定

1. 引入 `RabbitMQ.Client` 7.3.0，许可为 `Apache-2.0 OR MPL-2.0`。项目按 **Apache-2.0** 使用，与仓库许可证一致，不增加额外义务。
2. 桥接沿用 NATS 与 Kafka 的形状：主题过滤器、有界队列、后台工作线程、集群内仅源节点转发。
3. 消息发布到持久 `topic` exchange，`BasicProperties.Persistent = true` 且**启用发布确认**，只有 RabbitMQ 接受后才计入已转发。
4. 代理缺失不阻塞启动：工作线程每两秒重试，重连时重新声明 exchange。
5. Kafka 与 RabbitMQ 可以同时启用，二者都是可选且互相独立。

## 影响

现在有两个运行时 NuGet 依赖，都记录在 NOTICE 与 `docs/legal/third-party-licenses.md`；路由键映射与 NATS 一致（`/` → `.`，不安全字符 → `_`），一套心智模型覆盖所有桥接；RabbitMQ 重启时持久 exchange 与持久消息会保留排队数据，消费者仍需自己维护队列绑定。

## 后续

1. 添加包与许可表行。
2. 记录 `Integrations:Rabbit`。
3. 保留受保护的冒烟测试（`NEXTMQTT_RABBIT_URL`），以便按需用真实代理验证。
