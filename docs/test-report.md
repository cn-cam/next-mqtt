# Test report

Verification snapshot for NextMQTT 0.37.3 (2026-12-03). It records what was
checked, what passed and what is deliberately out of scope; performance numbers
live on the [Benchmarks](/benchmarks) page.

## Delivery status

| Phase | Release | Scope | Status |
| --- | --- | --- | --- |
| P1 | 0.24.0 | Outbound batching, cheaper message ids, shared properties, shared-group lookup | Complete |
| P2 | 0.25.0 | Concurrent subscription matching, pooled match lists, single-match fast path | Complete |
| P3 | 0.26.0 | Shared QoS 0 frames for fan-out, per-thread encoder buffer | Complete |
| P4a | 0.27.0 | Per-peer forward queues, batched HTTP forwarding, queue drain on ack | Complete |
| P4b | 0.28.0 | Persistent TCP data link with framed batches and HMAC handshake | Complete |
| P5 | 0.30.0 | Drop reasons, latency histograms, session takeover and replica metrics | Complete |
| P6 | 0.31.0 | On-disk format versions, legacy migration and newer-format rejection | Complete |
| P7 | 0.32.0 | OTLP traces, correlated JSON logs and plugin lifecycle metrics | Complete |
| P8 | 0.33.0 | Admin API rate limits, certificate hot reload and token rotation | Complete |
| P8b | 0.33.1 | Fix HTTPS startup when a certificate is configured | Complete |
| P9 | 0.34.0 | Dashboard structure, ADR backfill and SARIF image scan | Complete |
| P9b | 0.34.1 | Offline restored sessions report `lastSeen` as `connectedAt` | Complete |
| P10 | 0.35.0 | Compose, Helm and Kustomize parity for single/cluster and Kafka/Rabbit | Complete |
| P11 | 0.36.0 | Dashboard-managed MQTT accounts with a file-backed store and cluster sync | Complete |
| P12 | 0.37.0 | Dashboard-managed ACL rules with a live snapshot and cluster sync | Complete |
| P13 | 0.37.1 | Cluster batch backoff and public coverage report | Complete |
| P14 | 0.37.2 | Idempotent broker shutdown after dispose | Complete |
| P15 | 0.37.3 | Anonymous `*` ACL matching and subscription reauthorization | Complete |

## Automated checks

| Check | Result |
| --- | --- |
| `dotnet build -c Release` | 0 errors |
| Core tests | 63 passed |
| Broker tests | 159 passed |
| Server tests | 63 passed |
| Total | 285 passed, 0 failed |
| Line coverage gate | Passed (72.8% overall) |
| NuGet vulnerability audit | Passed |
| Image vulnerability scan (CRITICAL) | Passed |
| Dashboard typecheck and build | Passed |
| Documentation build (four locales) | Passed |
| Documentation coverage, structure and i18n | Passed |
| API surface parity (25 endpoints) | Passed |
| Compliance scan | Passed |

The browsable line-coverage report is published at
[cn-cam.github.io/next-mqtt/coverage](https://cn-cam.github.io/next-mqtt/coverage/).

## Cross-node verification

Transport checks used the three-node Compose stack on one host with broker
image `0.35.0`; account and ACL synchronization were checked on two-node
`0.36.0` and `0.37.0` clusters:

| Test | Result |
| --- | --- |
| Cross-node publish and subscribe, 200 QoS 1 messages | 200 / 200 |
| Shared subscription across two nodes, 100 messages | 50 / 50, 100 unique, no duplicates |
| Session handover across nodes, 25 queued messages | 25 / 25 |
| 1,000 QoS 1 messages through the TCP data link | 1,000 / 1,000 |
| Account push and empty-node recovery (two nodes) | 2 / 2 accounts on both nodes |
| ACL push and empty-node recovery (two nodes) | 2 / 2 rules on both nodes |

## Known limitations

- A cross-node burst larger than the receiver's `Broker:MaxQueuedMessages` still
  drops at the bounded session queue; this is back-pressure, not a transport
  failure.
- The TCP data link authenticates peers with the cluster secret but does not
  encrypt frames. Keep `Cluster:DataPort` on a private network or tunnel.
- A failed data-link batch is retried with exponential backoff up to 30
  seconds. While a peer stays unavailable, the bounded peer queue fills and new
  messages are dropped and counted in `PublishesDropped`; the in-flight batch is
  retained rather than discarded immediately.
- Forwarded batches still carry JSON with base64 payloads; a compact binary
  encoding is future work.
- Shared QoS 0 frames apply only when the message has no MQTT 5 properties and
  the connection did not negotiate an outbound topic alias.
- Integration tests use generous timeouts so parallel runs on slow CI runners do
  not fail spuriously.

## Reproducing

```bash
dotnet test NextMqtt.slnx -c Release
node web/bench-fanout.mjs 200 500
node web/bench-mixed.mjs 30 10 200
```

The cluster checks use `cd deploy/compose && docker compose -f
docker-compose.cluster.yml up -d --no-build` and the three exposed MQTT ports.
