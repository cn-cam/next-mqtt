# Operations

This page covers day-two concerns: health, metrics, logs, capacity, upgrades and
troubleshooting.

## Health endpoints

| Endpoint | Purpose |
| --- | --- |
| `GET /healthz` | Process is alive; suitable for liveness probes |
| `GET /readyz` | Broker is ready to accept traffic |
| `GET /api/v1/health` | API health with version |
| `GET /api/v1/ready` | API readiness with session count |

Both are unauthenticated by design. Do not put secrets in health responses.

## Metrics

`GET /metrics` exposes Prometheus text format. Authentication is disabled by
default; set `Admin:MetricsRequireAuth=true` to require a bearer token or API
key.

| Metric | Type | Meaning |
| --- | --- | --- |
| `nextmqtt_connections_opened_total` | counter | Accepted CONNECTs |
| `nextmqtt_connections_closed_total` | counter | Closed connections |
| `nextmqtt_connections_rejected_total` | counter | Rejected during CONNECT |
| `nextmqtt_authentication_failures_total` | counter | Failed auth attempts |
| `nextmqtt_publishes_received_total` | counter | PUBLISH packets accepted |
| `nextmqtt_publishes_sent_total` | counter | PUBLISH packets delivered |
| `nextmqtt_bytes_received_total` | counter | Bytes read from MQTT sockets |
| `nextmqtt_bytes_sent_total` | counter | Bytes written to MQTT sockets |
| `nextmqtt_messages_dropped_total` | counter | Messages and forwarded copies dropped |
| `nextmqtt_drops_total{reason}` | counter | Drops split by `policy`, `backpressure`, `expired`, `rate_limit` or `cluster` |
| `nextmqtt_retransmissions_total` | counter | QoS retransmissions |
| `nextmqtt_subscriptions_created_total` | counter | Successful subscriptions |
| `nextmqtt_sessions_expired_total` | counter | Sessions removed after expiry |
| `nextmqtt_session_takeovers_total` | counter | Sessions claimed from another node after reconnect |
| `nextmqtt_session_replica_recoveries_total` | counter | Sessions restored from a replica after the owner was gone |
| `nextmqtt_session_replica_pushes_total` | counter | Session replicas pushed to peers |
| `nextmqtt_connections_rate_limited_total` | counter | CONNECTs rejected by the connection rate limit |
| `nextmqtt_publishes_rate_limited_total` | counter | PUBLISH packets dropped by a rate limit or topic quota |
| `nextmqtt_clients_connected` | gauge | Online connections |
| `nextmqtt_sessions` | gauge | Sessions in the registry |
| `nextmqtt_subscriptions` | gauge | Active subscriptions |
| `nextmqtt_retained_messages` | gauge | Retained messages |
| `nextmqtt_cluster_nodes` | gauge | Known cluster nodes |
| `nextmqtt_build_info` | gauge | Version label |
| `nextmqtt_delivery_latency_seconds` | histogram | Time from accepting a PUBLISH to local delivery |
| `nextmqtt_authentication_latency_seconds` | histogram | Time spent authenticating one CONNECT |
| `nextmqtt_plugin_initializations_total{result}` | counter | Plugin Initialize callbacks by `success` or `failure` |
| `nextmqtt_plugin_disposals_total{result}` | counter | Plugin Dispose callbacks by result |
| `nextmqtt_plugin_initialize_seconds` | histogram | Plugin Initialize duration |
| `nextmqtt_plugin_dispose_seconds` | histogram | Plugin Dispose duration |

Example Prometheus scrape configuration:

```yaml
scrape_configs:
  - job_name: nextmqtt
    metrics_path: /metrics
    static_configs:
      - targets: ["nextmqtt-http:8080"]
```

The Kubernetes manifests add `prometheus.io/scrape` annotations.

## Dashboard

The overview page polls the API every three seconds. It shows:

- connected clients and total sessions,
- subscriptions and retained messages,
- publish throughput for the last minute,
- connection, authentication, drop and retransmission counters,
- cluster membership.

Clients, subscriptions and retained tables poll every five seconds and paginate
server-side. The publish console uses the same ACL-free administrative path as
the REST API.

The MQTT debugger (Messaging → Debugger) connects straight from the browser to
the broker over WebSocket, so it exercises the real protocol rather than the
administrative API. It supports MQTT 3.1.1 and 5.0, QoS 0–2, retained messages,
will messages, MQTT 5 session and publish properties, topic filters with noLocal,
retain-as-published and retain handling, PING, a packet trace and JSON log
export. It uses the same credentials as any MQTT client and is subject to the
broker's authentication and ACL rules.

## Logs

Logs are written to stdout. Useful messages include:

- listener startup with transport and address,
- client connect/disconnect with client id and session-present flag,
- cluster join/leave/timeout events,
- generated bootstrap password and ephemeral token secret warnings,
- protocol errors at debug level.

Set `Logging:LogLevel:NextMqtt=Debug` for packet-level diagnostics. Avoid debug
logging in production when payload privacy matters; the broker does not log
payloads.

## Capacity planning

Start with:

| Workload | CPU | Memory |
| --- | --- | --- |
| Up to 10k idle clients | 0.5 core | 256–512 MiB |
| 10k clients with moderate QoS 1 traffic | 1–2 cores | 512 MiB–1 GiB |
| Large retained sets / offline queues | 1+ core | size for payloads and queues |

Memory is dominated by:

- session objects and subscription entries,
- offline queues (`MaxQueuedMessages` per persistent session),
- retained message payloads,
- in-flight windows.

Lower the queue limit or session expiry when memory is constrained. There is no
global retained-message quota in this release; monitor
`nextmqtt_retained_messages` and payload sizes.

### Measured reference numbers

| Scenario | Result |
| --- | --- |
| 1,000 concurrent connections | 1,000 accepted in 1.09 s (≈920 conn/s) |
| 5,000 concurrent connections | 5,000 accepted in 3.16 s (≈1,580 conn/s), 0 failures |
| QoS 0, 50 clients × 2,000 messages, 64 B | ≈194,000 msg/s |
| QoS 0, 100 clients × 2,000 messages, 128 B | ≈186,000 msg/s |
| QoS 1, 20 clients × 500 messages | ≈19,800 msg/s |

Hardware: one machine, Windows 11, Intel Core i7-11700F (8 cores / 16 threads),
32 GiB RAM, broker and load generator sharing the same CPU over loopback. These
numbers are deliberately conservative — a separate generator, Linux and a
release build on a dedicated host do better. Reproduce them with
`nextmqtt bench` and `nextmqtt bench-connections`; TLS, retained-heavy topics
and large fan-out all reduce them.

When the broker runs under Docker Desktop with published ports, the host's port
forwarder saturates at roughly 2,000 concurrent connections on this machine —
above that, connects fail before they reach the broker. Run the generator inside
the container network, or on a Linux host, to measure connection capacity.

### 0.24.0 throughput improvements

0.24.0 reduces per-message work in the publish path. This paired run used the
same host and the same `nextmqtt bench` harness before and after the change,
three runs each, median shown. Other containers were active, so the absolute
rates are below the quiet-host reference above; compare the two columns.

| Scenario | 0.23.1 | 0.24.0 |
| --- | --- | --- |
| QoS 0, 50 clients × 2,000 messages, 64 B | 40,100 msg/s | 41,400 msg/s |
| QoS 1, 20 clients × 500 messages | 4,360 msg/s | 4,410 msg/s |
| Fan-out, 50 subscribers × 500 messages | 120,000 msg/s | 161,000 msg/s |
| Fan-out, 200 subscribers × 500 messages | 150,000 msg/s | 244,000 msg/s |

Broker CPU time for the fan-out runs fell from 0.75 s to 0.55 s at 50
subscribers and from 3.33 s to 1.19 s at 200 subscribers. Re-run the fan-out
rows with `node web/bench-fanout.mjs 200 500` while the broker is running; the
script uses the dashboard dependencies, so run `npm ci` in `web/` first.

### 0.25.0 throughput improvements

0.25.0 reduces routing CPU without changing the protocol or delivery rules:
subscription matching now takes a read lock, the per-publish match list is
pooled, and a single match skips the aggregate dictionary. Five alternating
rounds on this host: mixed routing 319k → 326k msg/s with broker CPU 0.72 s →
0.59 s, and 200-subscriber fan-out 220k → 225k msg/s with CPU 3.55 s → 2.81 s.
See [Benchmarks](/benchmarks) for the full table.

### 0.26.0 throughput improvements

QoS 0 fan-out now encodes one frame per protocol version and shares it across
recipients, and the packet encoder reuses a per-thread body buffer. On the same
100,000-delivery run, peak allocation rate fell from 75.1 MB/s to 40.4 MB/s
(-46%); throughput is unchanged within noise on this host. See
[Benchmarks](/benchmarks) for the table.

### 0.27.0 throughput improvements

Cross-node forwarding no longer waits for a peer response per message: each peer
has a bounded queue drained in batches. On the three-node Compose stack, QoS 1
publish acknowledgements rose from ~2,000/s to ~25,000/s and QoS 0 cross-node
delivery from ~2,700/s to ~17,900/s (1,000 messages per run, median of three).
See [Benchmarks](/benchmarks).

### 0.28.0 throughput improvements

Forwarded batches now use a persistent TCP link authenticated with the cluster
secret, so there is no per-batch HTTP response. On the three-node Compose stack,
QoS 1 publish acknowledgements rose from ~25,000/s to ~38,500/s; cross-node
delivery is unchanged within noise because the subscriber is the bottleneck. See
[Benchmarks](/benchmarks).

## Session lifecycle

- Persistent sessions live in memory and, when `Storage:Session:Mode` is `file`,
  in a snapshot on disk until their expiry deadline.
- A new owner claims the session on reconnect; a dead owner is covered by the
  newest replica, which can also be file-backed.
- The maintenance loop checks expiry every `Broker:SweepInterval` (30 s by
  default).
- Disconnecting a client with `cleanStart=true` discards the prior session at
  the next CONNECT.
- Dashboard "Disconnect" sends MQTT 5 reason `0x98` and closes the socket. The
  session still follows normal expiry rules.

## Upgrades

1. Drain or scale down one node at a time.
2. Mount the session, replica and retained files if the rollout must keep state;
   otherwise plan for clients to reconnect and re-subscribe.
3. Replace the image tag in Compose/Helm.
4. Watch `/readyz` and `nextmqtt_clients_connected` during rollout.
5. For clusters, keep at least two nodes alive to preserve routing coverage.

A rolling restart keeps persistent sessions when the file stores are mounted and
replicas are current; without them, queued messages and retained state are lost.
Retained messages remain a last-known-value store, not a durable event log.

## Troubleshooting

| Symptom | Likely cause | Action |
| --- | --- | --- |
| Dashboard returns 401 | Expired token or restart with ephemeral secret | Sign in again; set `NEXTMQTT_ADMIN_TOKEN_SECRET` |
| All MQTT clients rejected | Anonymous disabled and no users/JWT | Configure users or enable anonymous |
| SUBACK `0x87` | ACL denies the filter | Review `Acl:Rules` and default policy |
| PUBACK `0x87` | ACL denies the topic | Review publish rules |
| Clients disconnect after idle | Keep-alive exceeded | Check client keep-alive and network idle timeouts |
| Messages vanish for offline client | Session not persistent or queue full | Use session expiry / clean start false; raise queue limit |
| Cluster shows suspect/dead | Heartbeat blocked by firewall or URL wrong | Check `AdvertiseUrl`, port 8080, secret, clock skew |
| High drop counter | Slow consumer or small queue/channel | Inspect client throughput; increase limits carefully |
| `nextmqtt_connections_rejected_total` rises | Auth or client id failures | Check auth logs and client id rules |

## Backups

With `Storage:Retained:Mode` set to `file`, the journal at
`Storage:Retained:Path` holds every retained message and can be copied while the
broker runs (it is append-only and compaction uses an atomic rename). Persistent
sessions are snapshotted to `Storage:Session:Path` when `Storage:Session:Mode`
is `file`, and received replicas to `Storage:Replicas:Path` when
`Storage:Replicas:Mode` is `file`. Copy those files only while the matching node
is stopped, or rely on the API below.

For a logical backup independent of the storage mode, use the API:

```bash
curl -s http://localhost:8080/api/v1/backup -H "Authorization: Bearer $TOKEN" \
  > nextmqtt-backup.json
curl -s -X POST http://localhost:8080/api/v1/backup -H "Authorization: Bearer $TOKEN" \
  -H 'content-type: application/json' --data @nextmqtt-backup.json
```

Import replaces retained messages and adds persistent sessions that are not
currently online. Messages that were waiting for acknowledgement are included as
queued messages; the acknowledgement state itself is not part of a backup.

Configuration lives in environment variables and Kubernetes/Compose files; back
those up. The admin token secret and cluster secret must be preserved to avoid
invalidating tokens or breaking node trust.
