# Benchmarks

This page records how NextMQTT is measured and the numbers shipped with the
latest release. Treat them as a starting point for your own sizing run, not as a
guarantee for your hardware or network.

## Method

- One Windows 11 host, Intel Core i7-11700F (8 cores / 16 threads), 32 GiB RAM.
- Broker and load generator share the same CPU over loopback.
- Every scenario runs three times and the median is reported.
- Publish rates come from `nextmqtt bench`; fan-out uses
  `node web/bench-fanout.mjs <subscribers> <messages>`.
- Broker CPU time is the broker process `TotalProcessorTime` consumed during the
  scenario, not wall-clock time.

## 0.24.0 changes

| Change | What 0.24.0 does | Compatibility |
| --- | --- | --- |
| Outbound writes | Coalesces already-queued frames into one socket write and flush, up to `Broker:OutboundBatchSize` (default 64) and a 64 KiB soft ceiling | Per-connection order and QoS state machines unchanged; `1` restores one write per frame |
| Message id | Uses `node:epoch:sequence`, allocated only for a shared group or a cluster forward | Unique across nodes and restarts; deduplication and shared-group hashing stay deterministic |
| Properties | Copies publish properties once and shares them with every recipient | Recipients with subscription identifiers get their own copy; no path mutates outbound properties |
| Shared groups | Answers cluster ownership from the shared index instead of copying the subscription table | Selection order is unchanged on one node and in a cluster |
| Empty match | Returns a shared empty result when nothing matches | No behaviour change; removes a per-publish allocation |

## 0.24.0 results

The paired run compares 0.23.1 and 0.24.0 on the same host and harness while
other containers were active. Absolute rates are therefore below the quiet-host
reference in [Operations](/operations#measured-reference-numbers); compare the
two columns, not the reference table.

| Scenario | 0.23.1 | 0.24.0 |
| --- | --- | --- |
| QoS 0, 50 clients × 2,000 messages, 64 B | 40,066 msg/s | 41,413 msg/s |
| QoS 1, 20 clients × 500 messages | 4,359 msg/s | 4,405 msg/s |
| Fan-out, 50 subscribers × 500 messages | 120,192 msg/s | 161,290 msg/s |
| Fan-out, 200 subscribers × 500 messages | 149,925 msg/s | 243,902 msg/s |

Fan-out broker CPU time fell from 0.75 s to 0.55 s at 50 subscribers and from
3.33 s to 1.19 s at 200 subscribers.

## 0.25.0 changes

- Subscription matching takes a read lock, so concurrent publishers match in
  parallel; subscription changes take the write lock.
- The shared-group round-robin cursor is atomic, keeping the rotation even when
  readers run concurrently.
- The per-publish match list comes from a bounded pool, and a publish that
  matches one subscription skips the per-client aggregate dictionary.

## 0.25.0 results

Five alternating rounds against pre-built 0.24.0 and 0.25.0 binaries on the
same host; the median is shown. Throughput is unchanged within noise because
the load generator is the bottleneck, while broker CPU per run falls in the
routing-heavy scenarios.

| Scenario | 0.24.0 | 0.25.0 | Broker CPU |
| --- | --- | --- | --- |
| Mixed, 30 subscribers × 10 publishers × 200 messages | 319,149 msg/s | 326,087 msg/s | 0.72 s → 0.59 s |
| Fan-out, 200 subscribers × 500 messages | 220,264 msg/s | 224,719 msg/s | 3.55 s → 2.81 s |
| Single subscriber, 50 publishers × 2,000 messages | 41,832 msg/s | 41,303 msg/s | 1.34 s → 1.20 s |

## 0.26.0 changes

- QoS 0 deliveries without MQTT 5 properties are encoded once per protocol
  version and retain flag, then shared by every recipient.
- Connections that negotiated an outbound topic alias keep their own encoding;
  messages with properties use the normal per-delivery path.
- The packet encoder reuses a per-thread body buffer, and oversized buffers are
  dropped instead of retained.

## 0.26.0 results

Allocation was measured with `dotnet-counters` on the same 100,000-delivery run
(50 subscribers × 2,000 messages), three paired rounds. Throughput is unchanged
within noise on this host.

| Metric | 0.25.0 | 0.26.0 |
| --- | --- | --- |
| Peak allocation rate, fan-out 50 × 2,000 | 75.1 MB/s | 40.4 MB/s |
| Fan-out throughput, 200 subscribers × 500 messages | 202,020 msg/s | 200,803 msg/s |
| QoS 1 publish, 20 clients × 500 messages | 4,392 msg/s | 4,349 msg/s |

Every run delivered 100,000 / 100,000 messages. A separate check with 50
subscribers split across MQTT 3.1.1 and 5.0 connections received all 200 ordered
payloads without corruption.

## 0.27.0 changes

- Every peer gets a bounded forward queue. The publish path enqueues instead of
  waiting for that peer's HTTP response.
- A pump drains the queue in batches of up to `Cluster:PublishBatchSize` (64) or
  `Cluster:PublishBatchBytes` (1 MiB), so a burst needs far fewer requests.
- A QoS 1 acknowledgement now moves the next queued message into the inflight
  window immediately instead of waiting for the maintenance sweep. QoS 2 does the
  same on PUBCOMP.

## 0.27.0 results

Three-node Compose cluster on one host, subscriber on node-b and publisher on
node-a, 1,000 messages per run, median of three runs:

| Scenario | 0.26.0 | 0.27.0 |
| --- | --- | --- |
| QoS 1 publish acknowledgement rate | 1,996 msg/s | 25,000 msg/s |
| QoS 1 cross-node delivery | 1,996 msg/s | 14,286 msg/s |
| QoS 0 cross-node delivery | 2,703 msg/s | 17,857 msg/s |

Every run delivered 1,000 / 1,000. A larger unpaced burst can still fill the
receiver's per-session queue (`Broker:MaxQueuedMessages`), which is bounded by
design.

## 0.28.0 changes

- Publish batches now travel over a persistent TCP data link, framed and sent
  without a per-batch HTTP response.
- The link is authenticated with an HMAC handshake over the cluster secret;
  `Cluster:DataPort` defaults to 8090, and 0 keeps the signed HTTP batch path.

## 0.28.0 results

Three-node Compose cluster, 1,000 messages per run, median of three:

| Scenario | 0.27.0 | 0.28.0 |
| --- | --- | --- |
| QoS 1 publish acknowledgement rate | 25,000 msg/s | 38,462 msg/s |
| QoS 1 cross-node delivery | 14,286 msg/s | 13,514 msg/s |
| QoS 0 cross-node delivery | 17,857 msg/s | 17,544 msg/s |

Publish acknowledgements gain about 54%; cross-node delivery is unchanged within
noise because the single Node subscriber is the bottleneck.

## Cluster smoke test

The three-node Compose stack (`deploy/compose`) runs the same image and is
checked after every release. The cluster advertises subscription filters on its
heartbeat, so the test waits one heartbeat before publishing across nodes.

| Test | Result |
| --- | --- |
| Cross-node publish and subscribe, 200 QoS 1 messages | 200 / 200 delivered |
| Shared subscription across two nodes, 100 messages | 50 / 50, 100 unique, no duplicates |
| Session handover across nodes, 25 queued messages | 25 / 25 restored |

## Reproducing

```bash
nextmqtt bench --clients 50 --messages 2000 --size 64 --qos 0
nextmqtt bench --clients 20 --messages 500 --size 64 --qos 1
node web/bench-fanout.mjs 200 500
node web/bench-mixed.mjs 30 10 200
```

Fan-out and mixed routing use the dashboard dependencies, so run `npm ci` in
`web/` first. For the
cluster checks, start the stack with `cd deploy/compose && docker compose -f
docker-compose.cluster.yml up -d --no-build` and point the publisher and
subscribers at the three exposed MQTT ports.

## Notes

- TLS, retained-heavy topics, large payloads and slow consumers reduce these
  rates.
- A busy host lowers all numbers; compare runs taken under the same conditions.
- Connection-establishment numbers live in
  [Operations](/operations#measured-reference-numbers).
