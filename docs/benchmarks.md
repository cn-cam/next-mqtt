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
```

Fan-out uses the dashboard dependencies, so run `npm ci` in `web/` first. For the
cluster checks, start the stack with `docker compose -f
deploy/compose/docker-compose.cluster.yml up -d` and point the publisher and
subscribers at the three exposed MQTT ports.

## Notes

- TLS, retained-heavy topics, large payloads and slow consumers reduce these
  rates.
- A busy host lowers all numbers; compare runs taken under the same conditions.
- Connection-establishment numbers live in
  [Operations](/operations#measured-reference-numbers).
