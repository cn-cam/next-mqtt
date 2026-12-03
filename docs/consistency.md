# Consistency and delivery guarantees

NextMQTT is a gossip-based cluster with per-node state. This page states what
each piece of data promises, so operators do not assume a stronger model than
the implementation provides. Replication and routing mechanics are described in
[Clustering](/clustering).

## Guarantee levels

| Level | Meaning |
| --- | --- |
| Single-node serialized | Ordered on one node; without file storage a restart loses it |
| Eventually consistent | Peers converge after heartbeats or replica rounds; a short divergence window is expected |
| At least once | A duplicate is possible; MQTT clients must tolerate it at QoS 1/2 |
| At most once | The broker may drop the message instead of delaying; no retry is guaranteed |

## Data and operations

| Data or operation | Guarantee | Notes |
| --- | --- | --- |
| Session ownership | Single-node serialized | A client is assumed to be connected to one node; there is no fencing on partition |
| Offline queue | At least once, bounded | Capped by `Broker:MaxQueuedMessages`; overflow drops the oldest |
| Outbound QoS 1/2 inflight | At least once | Unacknowledged publishes are retransmitted with DUP=1 |
| Inbound QoS 2 | Exactly once per connection | The packet id is remembered until PUBREL; repeats are suppressed |
| Session replicas | Eventually consistent | Replicas lag by `SessionReplicaSeconds` or one full sweep; takeover can redeliver queued messages |
| Retained messages | Eventually consistent, last write wins | Ordering uses the origin timestamp; concurrent writes converge to one value |
| Subscription propagation | Eventually consistent | Filters are advertised on the next heartbeat; a publish in that window can miss a peer |
| Shared subscriptions | One owner per message, at least once | The owner is chosen from `(messageId, group)`; failover can duplicate |
| Remote publish forwarding | At most once after queue overflow | A failed batch retries with exponential backoff; if the bounded peer queue fills before recovery, new messages are dropped and counted in `PublishesDropped`; message-id dedup suppresses duplicates that do arrive |
| Duplicate suppression | Best effort, bounded | The seen-message cache is pruned after ten minutes and under memory pressure |
| Admin configuration | Local only | Not replicated; each node reads its own configuration |

## Failure scenarios

| Scenario | Behaviour |
| --- | --- |
| Node crash | Peers mark it suspect, then dead; sessions are recovered from the newest replica or the owner's file |
| Owner unreachable but alive | A new node takes over from the replica; the old owner keeps its copy until expiry, so both can serve the same client id after a partition |
| Whole cluster restart | Each node restores its own sessions and replicas; the newest replica wins by push time, then version, then owner id |
| Network partition | Each side keeps serving; forwarding drops and counts; there is no quorum or leader election |
| Slow subscriber | The bounded outbound channel and offline queue drop and count; the router never blocks on one client |
| Failed forwarded batch | The batch is lost for that hop (at most once); receivers still deduplicate by message id |

## Not guaranteed

- A single linearizable order across nodes.
- No duplicate delivery during takeover or retransmission.
- No fencing: a partitioned old owner can still accept its local client until
  the session expires.
- Exactly-once forwarding between nodes. QoS 2 is exactly once per client
  connection, not across a session move.
