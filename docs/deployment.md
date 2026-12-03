# Deployment

NextMQTT ships as a multi-architecture container image, Kustomize manifests and
a Helm chart. The same image runs a single node or a cluster member; clustering
is enabled entirely through configuration.

::: warning In-memory default
Sessions, queues and retained messages are in memory unless you configure
storage. Enable the retained journal, session snapshots and the replica file
store before a rollout that must keep state. Inflight QoS handshakes are always
replayed by the client.
:::

## Choose a shape

| Shape | Docker Compose | Kubernetes | Notes |
| --- | --- | --- | --- |
| Single node | `docker-compose.yml` at the repository root | Helm with `replicaCount=1`, `cluster.enabled=false`, `autoscaling.enabled=false`, `podDisruptionBudget.enabled=false` | Simplest; no failover |
| Three-node cluster | `deploy/compose/docker-compose.cluster.yml` | Kustomize or Helm with `replicaCount=3` | Session replicas and cross-node routing |

Kafka and RabbitMQ are optional on both shapes and can run at the same time.
See [Integrations](#integrations) for the environment variables and Helm values.

## Container image

```bash
docker pull ghcr.io/cn-cam/next-mqtt:latest
```

Available tags:

- `latest` — newest stable build from `main`
- `0.37.1`, `0.37` — release tags
- `sha-<commit>` — immutable commit builds

Platforms: `linux/amd64`, `linux/arm64`.

### Build locally

```bash
docker build -f deploy/docker/Dockerfile -t nextmqtt:local .
```

The build compiles the Vue dashboard, publishes the .NET server, copies the
bundle into `wwwroot` and runs as UID 10001.

### Run

```bash
docker run -d --name nextmqtt \
  -p 1883:1883 \
  -p 8080:8080 \
  -p 8083:8083 \
  -e NEXTMQTT_ADMIN_PASSWORD='change-me-now' \
  -e NEXTMQTT_ALLOW_ANONYMOUS=false \
  ghcr.io/cn-cam/next-mqtt:latest
```

The image includes a `HEALTHCHECK` against `/healthz`.

| Port | Purpose |
| --- | --- |
| 1883 | MQTT TCP |
| 8883 | MQTT TLS (enable with `Server:Tls`) |
| 8080 | API, dashboard, metrics |
| 8083 | MQTT WebSocket |
| 8084 | HTTPS/WSS (enable with `Server:Http:CertificatePath`) |

MQTT TLS and dashboard HTTPS stay off until certificates and the `Server:Tls` /
`Server:Http` settings are configured; see [TLS](/tls) for the environment
variables and mounts.

## Docker Compose

### Single node

```bash
cp .env.example .env
# edit NEXTMQTT_ADMIN_PASSWORD and NEXTMQTT_ADMIN_TOKEN_SECRET
docker compose up -d --no-build
docker compose logs -f nextmqtt
```

The compose files contain no `build:` section; `--no-build` makes the published
image the only source. Set `NEXTMQTT_VERSION` to `latest` or the exact tag you
pulled.

### Three-node cluster

```bash
cd deploy/compose
cp .env.example .env
# edit the password, token secret and NEXTMQTT_CLUSTER_SECRET
docker compose -f docker-compose.cluster.yml up -d --no-build
```

`NEXTMQTT_CLUSTER_SECRET` must be identical on every node and at least 16
characters.

The cluster compose file publishes the dashboards on **8080–8082** and HTTPS on
**8086–8088** (the container still listens on 8084). Open
`https://<certificate-name>:8086/` for node-a; port 8084 is only reachable inside
the container network. See [`deploy/compose/README.md`](https://github.com/cn-cam/next-mqtt/blob/main/deploy/compose/README.md)
for the full host-port table.

A dashboard and its REST API are **node-local**: each node shows the sessions it
owns, and a token is only accepted cluster-wide when
`NEXTMQTT_ADMIN_TOKEN_SECRET` is the same on every node. For a single public
entry point, add the dashboard override:

```bash
cd deploy/compose
docker compose -f docker-compose.cluster.yml \
               -f docker-compose.dashboard.yml up -d --no-build
```

It terminates TLS once on port **8443** and forwards to node-a/b/c with
`ip_hash`, so a browser stays on one node. Use an ingress or load balancer with
sticky sessions for production and keep 8086–8088 private.

Check membership:

```bash
curl -s -X POST http://localhost:8080/api/v1/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"admin","password":"change-me-now"}' > /tmp/login.json

TOKEN=$(jq -r .token /tmp/login.json)
curl -s http://localhost:8080/api/v1/cluster -H "Authorization: Bearer $TOKEN" | jq .
```

Publish on `localhost:1883` and subscribe on `localhost:1884` to verify routing.

## Kubernetes (Kustomize)

The manifests create 3 StatefulSet replicas, a headless service for peer
discovery, MQTT and dashboard services, an Ingress, a PodDisruptionBudget, an
HPA and a NetworkPolicy.

```bash
# 1. Create the namespace and secrets yourself (do not apply the placeholder Secret)
kubectl create namespace nextmqtt

kubectl -n nextmqtt create secret generic nextmqtt-secrets \
  --from-literal=admin-password='change-me-now' \
  --from-literal=token-secret="$(openssl rand -base64 32)" \
  --from-literal=cluster-secret="$(openssl rand -base64 32)"

# 2. Remove or ignore the bundled secret.yaml, then apply
kubectl apply -k deploy/kubernetes
```

If you apply the bundled `secret.yaml` anyway, change its values first. It is a
template, not a usable credential.

```bash
kubectl -n nextmqtt get pods,svc
kubectl -n nextmqtt port-forward svc/nextmqtt-http 8080:8080
# open http://localhost:8080
```

The default Ingress host is `nextmqtt.example.com`; edit
`deploy/kubernetes/ingress.yaml` or use the Helm value.

### What is created

| Resource | Purpose |
| --- | --- |
| `StatefulSet/nextmqtt` | 3 broker pods with stable DNS names |
| `Service/nextmqtt-headless` | Peer discovery and cluster addressing |
| `Service/nextmqtt-mqtt` | MQTT TCP/TLS/WS, type LoadBalancer |
| `Service/nextmqtt-http` | Dashboard/API behind Ingress |
| `ConfigMap/nextmqtt-config` | Non-secret settings |
| `Secret/nextmqtt-secrets` | Admin, token, cluster and optional RabbitMQ password |
| `Ingress` | Dashboard and WebSocket routing |
| `PodDisruptionBudget` | Keeps at least 2 nodes during disruptions |
| `HorizontalPodAutoscaler` | 3–9 pods at 70% CPU |
| `NetworkPolicy` | Allows MQTT/HTTP ports |
| `ServiceAccount` | No API token mounted |

Cluster member addresses are derived from pod DNS:

```text
http://nextmqtt-0.nextmqtt-headless.nextmqtt.svc.cluster.local:8080
http://nextmqtt-1.nextmqtt-headless.nextmqtt.svc.cluster.local:8080
http://nextmqtt-2.nextmqtt-headless.nextmqtt.svc.cluster.local:8080
```

## Kubernetes (Helm)

```bash
helm install nextmqtt deploy/helm/next-mqtt \
  --namespace nextmqtt --create-namespace \
  --set admin.password='change-me-now' \
  --set admin.tokenSecret="$(openssl rand -base64 32)" \
  --set cluster.secret="$(openssl rand -base64 32)" \
  --set ingress.enabled=true \
  --set ingress.host=mqtt.example.com
```

Common overrides:

| Value | Default | Description |
| --- | --- | --- |
| `replicaCount` | `3` | Initial cluster size |
| `image.tag` | Chart appVersion | Image tag |
| `auth.allowAnonymous` | `true` | Disable for production |
| `acl.defaultPolicy` | `Allow` | Set to `Deny` for production |
| `cluster.enabled` | `true` | Toggle clustering |
| `mqtt.type` | `LoadBalancer` | Service type for MQTT |
| `ingress.enabled` | `false` | Expose the dashboard |
| `autoscaling.enabled` | `true` | Enable HPA |
| `podDisruptionBudget.enabled` | `true` | Keep 2 nodes available |
| `existingSecret` | `""` | Use your own secret with three keys |

Helm creates a secret with keys `admin-password`, `token-secret` and
`cluster-secret` unless `existingSecret` is set. When RabbitMQ is enabled, the
same secret also needs a `rabbitmq-password` key.

A single-node Kubernetes deployment uses the same chart but disables the
cluster-specific scale-out:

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

### Upgrade

```bash
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set image.tag=0.37.1
```

Rolling restarts keep persistent sessions when the file stores are mounted and
shared replicas are fresh; without them, in-memory sessions are lost. Drain
nodes one at a time and make sure clients reconnect.

## Integrations

Kafka and RabbitMQ are outbound bridges; they do not replace MQTT delivery and
can run at the same time. Only the node that accepted the original publish
forwards, so a cluster does not duplicate messages. See
[Configuration](/configuration#integrations) for filters, prefixes and mapping
rules.

### Compose

The same variables work for the single-node and three-node compose files. Put
them in the `.env` next to the compose file.

| Bridge | Variable | Default |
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

`127.0.0.1` inside a container is the container itself. Use
`host.docker.internal` for a broker on the Docker host, or the service name when
Kafka/RabbitMQ runs in the same compose project.

### Helm

| Value | Default | Description |
| --- | --- | --- |
| `integrations.kafka.enabled` | `false` | Turn on the Kafka bridge |
| `integrations.kafka.bootstrapServers` | `""` | Kafka bootstrap servers |
| `integrations.kafka.topicPrefix` | `mqtt.` | Topic prefix |
| `integrations.kafka.filter` | `#` | MQTT filter to forward |
| `integrations.rabbitmq.enabled` | `false` | Turn on the RabbitMQ bridge |
| `integrations.rabbitmq.hostName` | `""` | RabbitMQ host |
| `integrations.rabbitmq.port` | `5672` | AMQP port |
| `integrations.rabbitmq.username` | `guest` | RabbitMQ user |
| `integrations.rabbitmq.password` | `guest` | Stored in the chart Secret |
| `integrations.rabbitmq.exchange` | `nextmqtt` | Durable topic exchange |
| `integrations.rabbitmq.filter` | `#` | MQTT filter to forward |

```bash
# Kafka only
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set integrations.kafka.enabled=true \
  --set integrations.kafka.bootstrapServers=kafka:9092

# RabbitMQ only
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set integrations.rabbitmq.enabled=true \
  --set integrations.rabbitmq.hostName=rabbitmq \
  --set integrations.rabbitmq.password='<password>'

# Both
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set integrations.kafka.enabled=true \
  --set integrations.kafka.bootstrapServers=kafka:9092 \
  --set integrations.rabbitmq.enabled=true \
  --set integrations.rabbitmq.hostName=rabbitmq \
  --set integrations.rabbitmq.password='<password>'
```

With `existingSecret`, add `rabbitmq-password` to that secret instead of passing
the password on the command line.

### Kustomize

Edit `deploy/kubernetes/configmap.yaml`:

```yaml
NEXTMQTT_INTEGRATIONS__KAFKA__ENABLED: "true"
NEXTMQTT_INTEGRATIONS__KAFKA__BOOTSTRAPSERVERS: "kafka.default.svc:9092"
NEXTMQTT_INTEGRATIONS__RABBIT__ENABLED: "true"
NEXTMQTT_INTEGRATIONS__RABBIT__HOSTNAME: "rabbitmq.default.svc"
```

The RabbitMQ password comes from the `rabbitmq-password` key of
`nextmqtt-secrets`; the StatefulSet marks it optional so the broker still starts
when only Kafka is enabled.

### Combinations

| Kafka | RabbitMQ | What to set |
| --- | --- | --- |
| off | off | Keep both `*_ENABLED` values `false` |
| on | off | Set Kafka bootstrap and leave RabbitMQ disabled |
| off | on | Set RabbitMQ host, user and password and leave Kafka disabled |
| on | on | Set both; filters are evaluated independently |

A failed bridge connection logs a warning and never blocks MQTT publishing.

## Production checklist

- [ ] `NEXTMQTT_ALLOW_ANONYMOUS=false`
- [ ] `Acl:DefaultPolicy=Deny` with explicit rules
- [ ] Strong `NEXTMQTT_ADMIN_PASSWORD`
- [ ] Stable `NEXTMQTT_ADMIN_TOKEN_SECRET` shared by all nodes
- [ ] Unique 16+ character `Cluster:Secret`
- [ ] TLS for MQTT and HTTPS for the dashboard
- [ ] Ingress restricted to trusted networks or behind SSO
- [ ] NetworkPolicy blocks `/internal/cluster/*` from clients
- [ ] `Storage:Retained:Mode=File`, `Storage:Session:Mode=File` and
      `Storage:Replicas:Mode=File` on a persistent volume
- [ ] Resources and HPA aligned with traffic
- [ ] Monitoring scrapes `/metrics` and alerts on drops/auth failures
- [ ] Backups of configuration and secrets

## Verification

```bash
# API
curl -fsS http://localhost:8080/healthz

# MQTT round trip
dotnet run --project src/NextMqtt.Cli -- sub --topic smoke/# --count 1 &
dotnet run --project src/NextMqtt.Cli -- pub --topic smoke/test --message ok

# Cluster
curl -fsS http://localhost:8080/api/v1/cluster -H "Authorization: Bearer $TOKEN"
```

## Uninstall

```bash
helm uninstall nextmqtt -n nextmqtt
# or
kubectl delete -k deploy/kubernetes
kubectl delete namespace nextmqtt
```
