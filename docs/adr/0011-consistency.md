# ADR 0011: Consistency and failure semantics

- Status: accepted
- Date: 2026-12-01

## Context

NextMQTT is a gossip cluster with per-node state. There is no consensus store,
no leader election and no quorum. Operators still need to know what a successful
publish, a session takeover or a replica restore actually guarantees, especially
during a partition or a crash.

The full data-by-data table lives in [Consistency](/consistency); this record
fixes the model behind it.

## Decision

State the guarantees explicitly and do not fake stronger ones:

1. **Sessions are owned by one node.** A client is assumed to connect to one
   node at a time. Ownership moves through a signed claim; the newest replica is
   used only when no live owner answers.
2. **There is no fencing.** A partitioned old owner keeps serving its local
   client until the session expires. Two nodes can therefore accept the same
   client id during a partition. This is documented instead of hidden behind a
   quorum that the transport cannot provide.
3. **Replicas are eventually consistent.** They lag by one replica interval or a
   full sweep. A takeover can redeliver queued messages; QoS 1/2 clients must
   tolerate duplicates.
4. **Forwarding is at most once under failure.** A failed batch is dropped and
   counted; the receiving side still deduplicates by message id for the copies
   that arrive.
5. **Inbound QoS 2 is exactly once per connection.** The packet id and payload
   are snapshotted so a reconnect can finish the handshake, but this is not a
   cross-node exactly-once guarantee.
6. **Retained messages converge by origin timestamp.** Concurrent writes resolve
   to one value; no global order is promised.

## Consequences

- The product does not claim linearizability, exactly-once delivery or
  partition tolerance with availability for the same client id.
- Tests assert the documented behaviour: replica selection order, inbound QoS 2
  recovery and the absence of fencing.
- Operators who need stricter ownership must avoid split-brain topologies or put
  a single writer in front of the cluster.

## Follow-up

1. Keep [Consistency](/consistency) and this ADR in sync when routing changes.
2. Revisit fencing if the cluster ever gains a quorum or an external lease.
