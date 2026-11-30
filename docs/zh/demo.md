# 演示环境

一套单节点、权限收紧的实例，用于在不搭建生产环境的情况下体验 NextMQTT。匿名客户端只能
访问 `demo/#`，Dashboard 需要管理员密码，存储仅在内存中，容器重建后数据全部丢失。

## GitHub Codespaces

[在 Codespace 中打开仓库](https://codespaces.new/cn-cam/next-mqtt)。Devcontainer 会在
首次启动时构建并运行 `deploy/demo/docker-compose.yml`。

- Dashboard：转发端口 8080，用户名 `admin`，密码 `nextmqtt-demo`。
- MQTT over WebSocket：端口 8083，路径 `/mqtt`。
- MQTT over TCP：端口 1883，仅 Codespace 终端内可访问。

要从 Codespace 外部连接，在 Ports 面板复制 8083 的转发地址，然后使用
`wss://<地址>/mqtt`。Codespaces 端口默认私有；只有在你愿意公开演示时才改为 public。

## 运行内容

| 端口 | 用途 |
| --- | --- |
| 1883 | MQTT over TCP，仅 Codespace 或 Docker 网络内可用 |
| 8080 | Dashboard 与管理 API |
| 8083 | MQTT over WebSocket，路径 `/mqtt` |

匿名访问同时受 ACL 与限流约束：

- 只能发布和订阅 `demo/#`，其他主题一律拒绝；
- 每个 IP 每秒 10 次 CONNECT，突发 20；
- 每个客户端每秒 20 条 PUBLISH，突发 40；
- 单包上限 64 KiB，每个会话最多排队 200 条消息。

## 试用

打开 Dashboard，进入 Debugger 页面，用任意客户端 ID 连接 `wss://<地址>/mqtt`。订阅
`demo/#`，再向 `demo/hello` 发布消息。

在 Codespace 终端中也可以下载 NextMQTT CLI：

```bash
curl -L -o nextmqtt.tar.gz \
  https://github.com/cn-cam/next-mqtt/releases/latest/download/nextmqtt-linux-x64.tar.gz
tar -xzf nextmqtt.tar.gz -C .
./cli/nextmqtt sub --host 127.0.0.1 --topic 'demo/#' --qos 1
./cli/nextmqtt pub --host 127.0.0.1 --topic demo/hello --message hi --qos 1
```

## 公网演示

如果只想暴露 MQTT over WebSocket、不发布 Broker 端口，使用公网覆盖文件。Caddy 负责
TLS 终结并把 `/mqtt` 转发给 WebSocket 监听；Dashboard 留在主机回环地址，通过 SSH
隧道访问。

```bash
DEMO_HOST=demo.example.com \
NEXTMQTT_ADMIN_PASSWORD='<强密码>' \
docker compose -f deploy/demo/docker-compose.yml \
               -f deploy/demo/docker-compose.public.yml up -d
```

主机防火墙只放行 80/443（以及 SSH）。Dashboard 在主机上通过
`http://127.0.0.1:8080` 访问，例如 `ssh -L 8080:127.0.0.1:8080 user@host`。

## 安全说明

- 演示环境不是生产加固版本：内存存储、匿名访问和公开的默认密码。
- 对外暴露前必须修改 `NEXTMQTT_ADMIN_PASSWORD`；公网覆盖文件缺少该变量会拒绝启动。
- 不要发布 8080 端口；管理 API 可以断开客户端并修改 Broker 状态。
- Codespaces 端口在你修改可见性之前保持私有。
