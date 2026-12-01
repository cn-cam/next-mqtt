# Compose deployments

Both shapes use the same published image:
`ghcr.io/cn-cam/next-mqtt`. `--no-build` is intentional: the compose files no
longer contain a `build:` section, so a missing image fails clearly instead of
silently rebuilding from a source checkout.

## Pick a shape

| Shape | Compose file | MQTT | Dashboard | Use when |
| --- | --- | --- | --- | --- |
| Single node | `docker-compose.yml` (repository root) | 1883 | 8080 | One broker is enough |
| Three-node cluster | `docker-compose.cluster.yml` (this directory) | 1883–1885 | 8080–8082 | Session failover and cluster routing |

## Single node

From the repository root:

```bash
cp .env.example .env
# edit NEXTMQTT_ADMIN_PASSWORD and NEXTMQTT_ADMIN_TOKEN_SECRET
docker compose up -d --no-build
docker compose logs -f nextmqtt
```

## Three-node cluster

From `deploy/compose`:

```bash
cd deploy/compose
cp .env.example .env
# edit NEXTMQTT_ADMIN_PASSWORD, NEXTMQTT_ADMIN_TOKEN_SECRET and
# NEXTMQTT_CLUSTER_SECRET; keep the same values on every node
docker compose -f docker-compose.cluster.yml up -d --no-build
docker compose -f docker-compose.cluster.yml ps
```

| Node | MQTT | Dashboard | HTTPS (only with a certificate) |
| --- | --- | --- | --- |
| node-a | 1883 | 8080 | 8086 |
| node-b | 1884 | 8081 | 8087 |
| node-c | 1885 | 8082 | 8088 |

The HTTPS host ports publish the container's `Http:TlsPort` (8084). They only
answer when `NEXTMQTT_HTTPS_CERT` and `NEXTMQTT_HTTPS_KEY` are set and the
certificate directory is mounted.

Verify membership:

```bash
TOKEN=$(curl -s -X POST http://localhost:8080/api/v1/auth/login \
  -H 'content-type: application/json' \
  -d '{"username":"admin","password":"<password>"}' | jq -r .token)

curl -s http://localhost:8080/api/v1/cluster \
  -H "Authorization: Bearer $TOKEN" | jq .
```

Publish on `localhost:1883` and subscribe on `localhost:1884` to exercise
cross-node routing.

## Kafka and RabbitMQ

Both bridges are optional and can run at the same time. Only the node that
accepted the original publish forwards, so a cluster does not duplicate.

| Bridge | Enable | Required settings |
| --- | --- | --- |
| Kafka | `NEXTMQTT_KAFKA_ENABLED=true` | `NEXTMQTT_KAFKA_BOOTSTRAP` |
| RabbitMQ | `NEXTMQTT_RABBIT_ENABLED=true` | `NEXTMQTT_RABBIT_HOST`, `NEXTMQTT_RABBIT_USER`, `NEXTMQTT_RABBIT_PASSWORD` |

Common optional settings:

```bash
NEXTMQTT_KAFKA_PREFIX=mqtt.
NEXTMQTT_KAFKA_FILTER='telemetry/#'
NEXTMQTT_RABBIT_PORT=5672
NEXTMQTT_RABBIT_EXCHANGE=nextmqtt
NEXTMQTT_RABBIT_FILTER='telemetry/#'
```

From inside a container, `127.0.0.1` points at the container itself. Use
`host.docker.internal` for a broker on the Docker host, or the service name if
you put Kafka/RabbitMQ in the same compose project. The password belongs in
`.env` (git-ignored), never in a committed file.

Verify forwarding in `GET /api/v1/plugins` or `/metrics`; a failed broker
connection logs a warning and does not stop the MQTT listener.

## Dashboard override

For one public dashboard entry point, add the nginx override:

```bash
docker compose -f docker-compose.cluster.yml \
               -f docker-compose.dashboard.yml up -d --no-build
```

It terminates TLS on port 8443 and forwards to node-a/b/c with `ip_hash`, so a
browser stays on one node. Set the same `NEXTMQTT_ADMIN_TOKEN_SECRET` on every
node. Use an ingress or load balancer with sticky sessions in production.

## TLS

TLS is disabled by default. To enable it:

```bash
NEXTMQTT_TLS_ENABLED=true
NEXTMQTT_TLS_CERT=/certs/server.pem
NEXTMQTT_TLS_KEY=/certs/server.key
NEXTMQTT_HTTPS_CERT=/certs/server.pem
NEXTMQTT_HTTPS_KEY=/certs/server.key
NEXTMQTT_CERT_DIR=/absolute/path/to/certs
```

Mount only the certificate directory, read-only. Do not commit keys. With
`Server:Tls:CertificateReloadSeconds` or
`Server:Http:CertificateReloadSeconds` set, replacing the files is picked up
without a restart.

## Build from source

Deployments use the published image. Developers who need a local build add the
build override:

```bash
# single node, from the repository root
docker compose -f docker-compose.yml -f docker-compose.build.yml up -d --build

# three nodes, from deploy/compose
docker compose -f docker-compose.cluster.yml \
               -f docker-compose.build.yml up -d --build
```

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Compose tries to build | The image tag in `.env` is not the tag you pulled. Set `NEXTMQTT_VERSION=latest` or pull that exact tag. |
| `.env` values ignored | Run from the directory that contains the compose file, or pass `--env-file`. `docker compose config` shows the resolved image and secrets. |
| Port already allocated | Another broker or a previous compose project is using 1883/8080. Stop it or change the host ports. |
| HTTPS host port does not answer | No certificate is configured; set the four `*_TLS_*`/`*_HTTPS_*` variables and the cert directory. |
| Nodes do not join | `NEXTMQTT_CLUSTER_SECRET` must be identical and 16+ characters; `docker compose logs node-a` shows join errors. |
