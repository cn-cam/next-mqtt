# REST API

管理 API 由 `Server:Http:Port`（默认 8080）提供，前缀为 `/api/v1`。控制台使用
同一组端点，其 **系统 → API 控制台** 页面可以用当前登录会话调用下面每个端点。

## 认证

公开端点：

- `GET /healthz`、`GET /readyz`
- `GET /api/v1/health`、`GET /api/v1/ready`、`GET /api/v1/version`
- `POST /api/v1/auth/login`
- `Admin:MetricsRequireAuth=false` 时的 `GET /metrics`

其余端点需要以下之一：

```http
Authorization: Bearer <token>
```

```http
X-API-Key: <api-key>
```

令牌由登录颁发，按 `Admin:TokenLifetimeMinutes` 过期。API Key 按 SHA-256 摘要
匹配。

### 登录

```bash
TOKEN=$(curl -s http://localhost:8080/api/v1/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"admin","password":"change-me-now"}' | jq -r .token)
```

```json
{
  "token": "eyJhbGciOiJIUzI1NiIs...",
  "expiresAt": "2026-11-24T13:00:00Z",
  "username": "admin"
}
```

### 错误

错误结构固定：

```json
{ "code": "unauthorized", "message": "A valid bearer token or API key is required." }
```

| 状态码 | 含义 |
| --- | --- |
| 400 | 请求体或主题非法 |
| 401 | 缺少或无效的令牌/API Key |
| 404 | 资源不存在 |
| 409 | 集群消息已处理过 |
| 413 | 请求体过大 |
| 500 | 未处理的服务端错误 |

## 端点

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| GET | `/api/v1/health` | 版本与存活状态 |
| GET | `/api/v1/ready` | 就绪状态与会话数 |
| GET | `/api/v1/version` | 产品、运行时与环境 |
| POST | `/api/v1/auth/login` | 颁发控制台令牌 |
| GET | `/api/v1/auth/me` | 当前主体 |
| GET | `/api/v1/stats` | 计数器与 60 秒发布序列 |
| GET | `/api/v1/clients` | 分页的客户端/会话 |
| GET | `/api/v1/clients/{clientId}` | 单个客户端 |
| DELETE | `/api/v1/clients/{clientId}` | 断开客户端 |
| GET | `/api/v1/subscriptions` | 分页的订阅 |
| GET | `/api/v1/retained` | 分页的保留消息 |
| DELETE | `/api/v1/retained?topic=...` | 删除一条保留消息 |
| POST | `/api/v1/publish` | 通过 Broker 发布 |
| GET | `/api/v1/cluster` | 成员快照 |
| GET | `/api/v1/logs` | 最近的日志，可按级别与文本过滤 |
| GET | `/api/v1/plugins` | 已加载的插件与生效的钩子 |
| POST | `/api/v1/plugins/reload` | 重新扫描插件目录并替换钩子 |
| GET | `/api/v1/users` | 列出 MQTT 用户名密码账号 |
| POST | `/api/v1/users` | 创建 MQTT 账号 |
| PUT | `/api/v1/users/{username}` | 更新 MQTT 账号 |
| DELETE | `/api/v1/users/{username}` | 删除 MQTT 账号 |
| GET | `/api/v1/acl` | 读取默认策略与有序 ACL 规则 |
| PUT | `/api/v1/acl` | 替换默认策略与有序 ACL 规则 |
| GET | `/api/v1/config` | 生效的安全配置 |
| GET | `/metrics` | Prometheus 指标 |

### 日志

```http
GET /api/v1/logs?level=Warning&search=cluster&limit=200
```

```json
{
  "entries": [
    {
      "timestamp": "2026-11-25T20:00:52.123+00:00",
      "level": "Warning",
      "category": "NextMqtt.Broker.Clustering.ClusterRouter",
      "message": "Cluster node node-b timed out and was removed",
      "exception": null
    }
  ],
  "total": 42,
  "capacity": 2000,
  "level": "Warning"
}
```

`level` 接受 `trace`、`debug`、`information`/`info`、`warning`/`warn`、`error`、
`critical`/`fatal`。条目保存在有界的内存环形缓冲区中，因此 `total` 可能大于
`capacity`。

### 插件

```http
GET /api/v1/plugins
```

```json
{
  "enabled": true,
  "directory": "plugins",
  "contractVersion": 1,
  "authenticator": "ProbeAuth.DenyAllAuthenticator",
  "authorizer": null,
  "authenticatorLoaded": true,
  "authorizerLoaded": false,
  "instances": 1,
  "reloads": 0,
  "failedReloads": 0,
  "lastError": null,
  "plugins": [
    { "name": "probe-auth", "version": "1.0.0", "directory": "/app/plugins/probe-auth", "assembly": "ProbeAuth" }
  ]
}
```

`POST /api/v1/plugins/reload` 会重新读取配置中的 `Plugins` 段，并以严格模式加载新宿主。
清单、契约版本、程序集或初始化任一失败时，新宿主被丢弃，旧宿主与钩子保持生效，响应通过
`failedReloads` 与 `lastError` 报告原因。成功后替换认证器与授权器，再释放并卸载旧宿主。
磁盘上已消失的插件会在下次成功重载时回退到内置实现；正在处理的请求仍用旧实例完成。

实现 `IPluginLifecycle` 的插件在构造后收到 `Initialize(PluginContext)`，在加载
上下文卸载前收到 `Dispose()`，因此文件、线程与套接字可以被确定性地释放。两个回调都受
`LifecycleTimeoutSeconds` 限制；超时会拒绝该插件并卸载其上下文，但同步回调无法强制
中止。启动时 `Initialize` 抛异常的插件会被跳过并记录日志，重载时则会让整次重载失败。

### 用户

用户端点管理 MQTT 的用户名密码账号，TCP、WebSocket 与 TLS 连接共用同一套账号。
控制台的 **系统 → 用户** 页面使用相同的 API。

```http
GET /api/v1/users
```

```json
[
  {
    "username": "device-1",
    "roles": ["devices"],
    "isSuperuser": false,
    "enabled": true,
    "createdAt": "2026-12-03T09:00:00+00:00",
    "updatedAt": "2026-12-03T09:00:00+00:00"
  }
]
```

创建账号时密码至少 8 个字符：

```http
POST /api/v1/users
Content-Type: application/json

{
  "username": "device-1",
  "password": "a-long-password",
  "roles": ["devices"],
  "isSuperuser": false,
  "enabled": true
}
```

`PUT /api/v1/users/{username}` 可更新密码、角色、超级用户标记或启用状态；未提供的
字段保持不变，密码留空表示继续使用当前密码。用户名区分大小写、不能改名，也不能包含
斜杠。删除账号
不会断开已经建立的会话，但该账号的新登录会失败。

账号保存在 `Storage:Users:Path`（默认 `data/users.json`），认证器在每次 CONNECT
时读取，因此修改立即生效，无需重启。API 从不返回密码哈希。集群中处理变更的节点会
通过签名集群通道把完整账号集合推送给在线节点。

### ACL

ACL 端点管理内置授权器使用的发布与订阅规则。控制台的 **系统 → ACL** 页面使用同一
组 API。

```http
GET /api/v1/acl
```

```json
{
  "defaultPolicy": "deny",
  "rules": [
    {
      "effect": "allow",
      "action": "both",
      "topic": "devices/${clientid}/#",
      "username": "device-*"
    }
  ]
}
```

`PUT /api/v1/acl` 一次替换整个文档，避免逐条修改造成顺序不确定：

```http
PUT /api/v1/acl
Content-Type: application/json

{
  "defaultPolicy": "deny",
  "rules": [
    { "effect": "deny", "action": "publish", "topic": "audit/#" },
    { "effect": "allow", "action": "both", "topic": "devices/${username}/#" }
  ]
}
```

规则从上到下求值，第一条匹配的规则生效；全部不匹配时使用默认策略。`effect` 为
`allow` 或 `deny`，`action` 为 `publish`、`subscribe` 或 `both`，主题支持
`${username}` 与 `${clientid}`。用户名和客户端 ID 支持 `*`、`?` 通配符，最多
1,000 条规则。

身份 glob `*` 也会匹配匿名客户端。替换规则会重新校验已有订阅，并移除不再允许的订阅。

文档保存在 `Storage:Acl:Path`（默认 `data/acl.json`），授权器在每次检查时读取最新
快照，因此修改无需重启即可生效。集群中处理变更的节点会通过签名通道把完整规则集推送
给在线节点。插件授权器加载期间优先使用插件；插件卸载后，内置规则会重新生效。

### 客户端列表

```http
GET /api/v1/clients?search=device&page=1&pageSize=50
```

```json
{
  "items": [
    {
      "clientId": "device-1",
      "username": "device-1",
      "protocolVersion": "5.0",
      "connected": true,
      "remoteAddress": "10.0.0.12:52133",
      "connectedAt": "2026-11-24T12:00:00Z",
      "lastSeen": "2026-11-24T12:00:30Z",
      "sessionExpiryInterval": 3600,
      "subscriptions": 4,
      "inflightMessages": 0,
      "queuedMessages": 0,
      "isSuperuser": false
    }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 50
}
```

搜索匹配客户端 ID、用户名与来源地址。页大小限制在 1–200。

### 断开客户端

```bash
curl -X DELETE http://localhost:8080/api/v1/clients/device-1 \
  -H "Authorization: Bearer $TOKEN"
```

找到客户端返回 `204`，否则 `404`。

### 订阅

```http
GET /api/v1/subscriptions?search=sensors&page=1&pageSize=100
```

每项包含 `clientId`、`filter`、`sharedGroup`、`qos`、`noLocal`、
`retainAsPublished`、`retainHandling` 与 `identifier`。

### 保留消息

```http
GET /api/v1/retained?search=sensors&page=1&pageSize=100
```

```json
{
  "items": [
    { "topic": "sensors/demo", "payloadBytes": 4, "qoS": "AtLeastOnce", "storedAt": "..." }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 100
}
```

按查询参数删除（主题包含 `/`，需要编码）：

```bash
curl -X DELETE "http://localhost:8080/api/v1/retained?topic=sensors%2Fdemo" \
  -H "Authorization: Bearer $TOKEN"
```

### 发布

```bash
curl -X POST http://localhost:8080/api/v1/publish \
  -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{
    "topic": "devices/demo/command",
    "payload": "{\"action\":\"reboot\"}",
    "encoding": "plain",
    "qos": 1,
    "retain": false
  }'
```

```json
{ "topic": "devices/demo/command", "bytes": 18, "qos": 1, "retain": false }
```

- `encoding` 为 `plain`（UTF-8）或 `base64`。
- `qos` 必须是 0、1 或 2。
- `retain` 会把消息存为最后已知值。
- 这是管理发布，不受客户端 ACL 规则限制。

### 集群

```json
{
  "nodeId": "node-a",
  "status": "clustered",
  "nodes": [
    {
      "nodeId": "node-a",
      "address": "http://node-a:8080",
      "status": "alive",
      "lastSeen": "2026-11-24T12:00:00Z",
      "isSelf": true
    }
  ]
}
```

### 统计

`stats` 包含单调计数器、仪表值与 `messagesPerSecond`（60 个一秒桶的数组）。
`collectedAt` 是服务端时间戳。`droppedByReason` 按稳定标签拆分丢弃数，
`deliveryLatency` 与 `authenticationLatency` 是直方图快照（边界、累计计数、总数与总和），
同时包含会话接管、副本恢复与副本推送计数。

## 集群内部 API

以下是节点间专用端点，使用 `X-NextMQTT-Timestamp` 与 `X-NextMQTT-Signature`
签名（对 `timestamp.body` 做十六进制 HMAC-SHA256）：

- `POST /internal/cluster/heartbeat`
- `POST /internal/cluster/publish`
- `POST /internal/cluster/leave`
- `POST /internal/cluster/retained`
- `POST /internal/cluster/session/claim`

它们不受管理令牌鉴权保护，必须在边缘屏蔽。
