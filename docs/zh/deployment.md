# 部署

NextMQTT 提供多架构容器镜像、Kustomize 清单与 Helm Chart。同一个镜像既可单机
运行，也可作为集群成员；集群完全由配置开启。

::: warning 默认在内存中
未配置存储时，会话、离线队列与保留消息都在内存中。需要在滚动升级中保留状态时，
请先启用保留日志、会话快照与副本文件存储。inflight QoS 握手始终由客户端重传。
:::

## 选择部署形态

| 形态 | Docker Compose | Kubernetes | 说明 |
| --- | --- | --- | --- |
| 单节点 | 仓库根目录 `docker-compose.yml` | Helm：`replicaCount=1`、`cluster.enabled=false`、`autoscaling.enabled=false`、`podDisruptionBudget.enabled=false` | 最简单；无故障切换 |
| 三节点集群 | `deploy/compose/docker-compose.cluster.yml` | Kustomize 或 Helm `replicaCount=3` | 会话副本与跨节点路由 |

Kafka 与 RabbitMQ 在两种形态下都可选，也可同时使用。环境变量与 Helm 值见[集成](#集成)。

## 容器镜像

```bash
docker pull ghcr.io/cn-cam/next-mqtt:latest
```

标签：

- `latest`：`main` 分支最新稳定构建
- `0.36.0` / `0.35`：发布标签
- `sha-<commit>`：不可变提交构建

平台：`linux/amd64`、`linux/arm64`。

### 本地构建

```bash
docker build -f deploy/docker/Dockerfile -t nextmqtt:local .
```

构建阶段会编译 Vue 控制台、发布 .NET 服务，并把前端 bundle 复制到 `wwwroot`；
运行时以 UID 10001 非 root 用户启动。

### 运行

```bash
docker run -d --name nextmqtt \
  -p 1883:1883 \
  -p 8080:8080 \
  -p 8083:8083 \
  -e NEXTMQTT_ADMIN_PASSWORD='change-me-now' \
  -e NEXTMQTT_ALLOW_ANONYMOUS=false \
  ghcr.io/cn-cam/next-mqtt:latest
```

镜像内置基于 `/healthz` 的 `HEALTHCHECK`。

| 端口 | 用途 |
| --- | --- |
| 1883 | MQTT TCP |
| 8883 | MQTT TLS（需启用） |
| 8080 | API、控制台、指标 |
| 8083 | MQTT WebSocket |
| 8084 | HTTPS/WSS（需证书） |

MQTT TLS 与控制台 HTTPS 只有在配置证书与 `Server:Tls` / `Server:Http` 后才会开启；
环境变量与挂载方式见 [TLS](/zh/tls)。

## Docker Compose

### 单节点

```bash
cp .env.example .env
# 修改管理密码与令牌密钥
docker compose up -d --no-build
```

Compose 文件不再包含 `build:` 段；`--no-build` 确保只使用已拉取的镜像。`NEXTMQTT_VERSION`
应设为 `latest` 或你实际拉取的标签。

### 三节点集群

```bash
cd deploy/compose
cp .env.example .env
# 修改密码、令牌密钥与 NEXTMQTT_CLUSTER_SECRET
docker compose -f docker-compose.cluster.yml up -d --no-build
```

`NEXTMQTT_CLUSTER_SECRET` 必须在所有节点上一致，且至少 16 个字符。

集群 Compose 把控制台发布在 **8080–8082**，HTTPS 发布在 **8086–8088**（容器内仍是
8084）。node-a 使用 `https://<证书域名>:8086/`；8084 只在容器网络内可达。完整宿主
机端口表见 `deploy/compose/README.md`。

控制台与其 REST API 是**节点本地**的：每个节点只显示自己持有的会话，只有所有节点
使用相同的 `NEXTMQTT_ADMIN_TOKEN_SECRET` 时令牌才会被全集群接受。需要单一公网入口时，
叠加 dashboard override：

```bash
cd deploy/compose
docker compose -f docker-compose.cluster.yml \
               -f docker-compose.dashboard.yml up -d --no-build
```

它在 **8443** 上统一终止 TLS，并用 `ip_hash` 转发到 node-a/b/c，使浏览器固定在一个
节点。生产环境应使用带粘性会话的 ingress 或负载均衡，并保持 8086–8088 私有。

验证成员：

```bash
TOKEN=$(curl -s -X POST http://localhost:8080/api/v1/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"admin","password":"change-me-now"}' | jq -r .token)

curl -s http://localhost:8080/api/v1/cluster \
  -H "Authorization: Bearer $TOKEN" | jq .
```

## Kubernetes（Kustomize）

清单包含 3 副本 StatefulSet、headless Service、MQTT/HTTP Service、Ingress、PDB、
HPA 与 NetworkPolicy。

```bash
kubectl create namespace nextmqtt

# 不要直接使用仓库里的占位 Secret
kubectl -n nextmqtt create secret generic nextmqtt-secrets \
  --from-literal=admin-password='change-me-now' \
  --from-literal=token-secret="$(openssl rand -base64 32)" \
  --from-literal=cluster-secret="$(openssl rand -base64 32)"

kubectl apply -k deploy/kubernetes

kubectl -n nextmqtt get pods,svc
kubectl -n nextmqtt port-forward svc/nextmqtt-http 8080:8080
```

默认 Ingress 域名是 `nextmqtt.example.com`，请修改
`deploy/kubernetes/ingress.yaml`。

集群成员地址由 Pod DNS 推导：

```text
http://nextmqtt-0.nextmqtt-headless.nextmqtt.svc.cluster.local:8080
http://nextmqtt-1.nextmqtt-headless.nextmqtt.svc.cluster.local:8080
http://nextmqtt-2.nextmqtt-headless.nextmqtt.svc.cluster.local:8080
```

### 创建的资源

| 资源 | 用途 |
| --- | --- |
| `StatefulSet/nextmqtt` | 3 个具有稳定 DNS 名称的 Broker Pod |
| `Service/nextmqtt-headless` | 对端发现与集群寻址 |
| `Service/nextmqtt-mqtt` | MQTT TCP/TLS/WS，类型 LoadBalancer |
| `Service/nextmqtt-http` | Ingress 背后的控制台/API |
| `ConfigMap/nextmqtt-config` | 非敏感设置 |
| `Secret/nextmqtt-secrets` | 管理员、令牌、集群与可选 RabbitMQ 密码 |
| `Ingress` | 控制台与 WebSocket 路由 |
| `PodDisruptionBudget` | 中断期间至少保留 2 个节点 |
| `HorizontalPodAutoscaler` | CPU 70% 时 3–9 个 Pod |
| `NetworkPolicy` | 放行 MQTT/HTTP 端口 |
| `ServiceAccount` | 不挂载 API 令牌 |

## Kubernetes（Helm）

```bash
helm install nextmqtt deploy/helm/next-mqtt \
  --namespace nextmqtt --create-namespace \
  --set admin.password='change-me-now' \
  --set admin.tokenSecret="$(openssl rand -base64 32)" \
  --set cluster.secret="$(openssl rand -base64 32)" \
  --set ingress.enabled=true \
  --set ingress.host=mqtt.example.com
```

常用覆盖项：

| 值 | 默认 | 说明 |
| --- | --- | --- |
| `replicaCount` | `3` | 初始集群规模 |
| `image.tag` | Chart appVersion | 镜像标签 |
| `auth.allowAnonymous` | `true` | 生产请关闭 |
| `acl.defaultPolicy` | `Allow` | 生产建议改为 `Deny` |
| `cluster.enabled` | `true` | 是否启用集群 |
| `mqtt.type` | `LoadBalancer` | MQTT Service 类型 |
| `ingress.enabled` | `false` | 是否暴露控制台 |
| `autoscaling.enabled` | `true` | 是否启用 HPA |
| `podDisruptionBudget.enabled` | `true` | 保持 2 个节点可用 |
| `existingSecret` | `""` | 使用自建 Secret |

未设置 `existingSecret` 时，Chart 会创建包含 `admin-password`、`token-secret`、
`cluster-secret` 三个键的 Secret。启用 RabbitMQ 时还需要 `rabbitmq-password` 键。

单节点 Kubernetes 使用同一个 Chart，但关闭集群扩缩容：

```bash
helm install nextmqtt deploy/helm/next-mqtt \
  --namespace nextmqtt --create-namespace \
  --set replicaCount=1 \
  --set cluster.enabled=false \
  --set autoscaling.enabled=false \
  --set podDisruptionBudget.enabled=false \
  --set admin.password='change-me-now' \
  --set admin.tokenSecret="$(openssl rand -base64 32)"
```

### 升级

```bash
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set image.tag=0.36.0
```

挂载文件存储且副本足够新时，滚动重启会保留持久会话；否则内存中的会话会丢失。
请逐个节点 drain，并确认客户端能重连。

## 集成

Kafka 与 RabbitMQ 是出站桥接，不替代 MQTT 投递，可以同时运行。只有最初接收发布的
节点负责转发，因此集群不会重复发送。过滤、前缀与主题映射见[配置](/zh/configuration#集成)。

### Compose

单节点与三节点 Compose 使用同一组变量，写在 Compose 文件同目录的 `.env` 中。

| 桥接 | 变量 | 默认 |
| --- | --- | --- |
| Kafka | `NEXTMQTT_KAFKA_ENABLED` | `false` |
| Kafka | `NEXTMQTT_KAFKA_BOOTSTRAP` | `127.0.0.1:9092` |
| Kafka | `NEXTMQTT_KAFKA_PREFIX` | `mqtt.` |
| Kafka | `NEXTMQTT_KAFKA_FILTER` | `#` |
| RabbitMQ | `NEXTMQTT_RABBIT_ENABLED` | `false` |
| RabbitMQ | `NEXTMQTT_RABBIT_HOST` | `127.0.0.1` |
| RabbitMQ | `NEXTMQTT_RABBIT_PORT` | `5672` |
| RabbitMQ | `NEXTMQTT_RABBIT_USER` | `guest` |
| RabbitMQ | `NEXTMQTT_RABBIT_PASSWORD` | `guest` |
| RabbitMQ | `NEXTMQTT_RABBIT_EXCHANGE` | `nextmqtt` |
| RabbitMQ | `NEXTMQTT_RABBIT_FILTER` | `#` |

容器里的 `127.0.0.1` 指容器自身。宿主机上的 Kafka/RabbitMQ 用
`host.docker.internal`；同一 Compose 项目内用服务名。

### Helm

| 值 | 默认 | 说明 |
| --- | --- | --- |
| `integrations.kafka.enabled` | `false` | 是否启用 Kafka 桥接 |
| `integrations.kafka.bootstrapServers` | `""` | Kafka bootstrap 地址 |
| `integrations.kafka.topicPrefix` | `mqtt.` | 主题前缀 |
| `integrations.kafka.filter` | `#` | 转发的 MQTT 过滤器 |
| `integrations.rabbitmq.enabled` | `false` | 是否启用 RabbitMQ 桥接 |
| `integrations.rabbitmq.hostName` | `""` | RabbitMQ 主机 |
| `integrations.rabbitmq.port` | `5672` | AMQP 端口 |
| `integrations.rabbitmq.username` | `guest` | RabbitMQ 用户 |
| `integrations.rabbitmq.password` | `guest` | 写入 Chart Secret |
| `integrations.rabbitmq.exchange` | `nextmqtt` | 持久 topic exchange |
| `integrations.rabbitmq.filter` | `#` | 转发的 MQTT 过滤器 |

```bash
# 仅 Kafka
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set integrations.kafka.enabled=true \
  --set integrations.kafka.bootstrapServers=kafka:9092

# 仅 RabbitMQ
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set integrations.rabbitmq.enabled=true \
  --set integrations.rabbitmq.hostName=rabbitmq \
  --set integrations.rabbitmq.password='<password>'

# 两者同时
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set integrations.kafka.enabled=true \
  --set integrations.kafka.bootstrapServers=kafka:9092 \
  --set integrations.rabbitmq.enabled=true \
  --set integrations.rabbitmq.hostName=rabbitmq \
  --set integrations.rabbitmq.password='<password>'
```

使用 `existingSecret` 时，在该 Secret 中加入 `rabbitmq-password`，不要把密码写在命令行。

### Kustomize

编辑 `deploy/kubernetes/configmap.yaml`：

```yaml
NEXTMQTT_INTEGRATIONS__KAFKA__ENABLED: "true"
NEXTMQTT_INTEGRATIONS__KAFKA__BOOTSTRAPSERVERS: "kafka.default.svc:9092"
NEXTMQTT_INTEGRATIONS__RABBIT__ENABLED: "true"
NEXTMQTT_INTEGRATIONS__RABBIT__HOSTNAME: "rabbitmq.default.svc"
```

RabbitMQ 密码来自 `nextmqtt-secrets` 的 `rabbitmq-password` 键；StatefulSet 将其标记为
可选，因此只启用 Kafka 时也能启动。

### 组合

| Kafka | RabbitMQ | 需要设置 |
| --- | --- | --- |
| 关闭 | 关闭 | 两个 `*_ENABLED` 都保持 `false` |
| 开启 | 关闭 | 设置 Kafka bootstrap，RabbitMQ 保持关闭 |
| 关闭 | 开启 | 设置 RabbitMQ 主机、用户与密码，Kafka 保持关闭 |
| 开启 | 开启 | 两者都设置；过滤器分别判断 |

桥接连接失败只记录警告，不会阻塞 MQTT 发布。

## 生产检查清单

- [ ] 关闭匿名访问（`NEXTMQTT_ALLOW_ANONYMOUS=false`）
- [ ] ACL 默认拒绝，并配置明确规则
- [ ] 设置强管理密码
- [ ] 所有节点使用相同的 `NEXTMQTT_ADMIN_TOKEN_SECRET`
- [ ] 集群密钥至少 16 字符且各节点一致
- [ ] MQTT 启用 TLS，控制台使用 HTTPS
- [ ] Ingress 限制来源或接入 SSO
- [ ] NetworkPolicy 阻止客户端访问 `/internal/cluster/*`
- [ ] 在持久卷上启用 `Storage:Retained:Mode=File`、`Storage:Session:Mode=File` 与
      `Storage:Replicas:Mode=File`
- [ ] 配置资源限制与 HPA
- [ ] 监控抓取 `/metrics`，并对丢弃与认证失败告警
- [ ] 备份配置与密钥

## 验证

```bash
curl -fsS http://localhost:8080/healthz

dotnet run --project src/NextMqtt.Cli -- sub --topic smoke/# --count 1 &
dotnet run --project src/NextMqtt.Cli -- pub --topic smoke/test --message ok

curl -fsS http://localhost:8080/api/v1/cluster \
  -H "Authorization: Bearer $TOKEN"
```

## 卸载

```bash
helm uninstall nextmqtt -n nextmqtt
# 或
kubectl delete -k deploy/kubernetes
kubectl delete namespace nextmqtt
```
