# Configuration

NextMQTT uses ASP.NET Core's configuration system. Settings can come from
`appsettings.json`, environment variables, command-line arguments or a secret
store.

## Precedence

Later providers win:

1. `appsettings.json`
2. `appsettings.{Environment}.json`
3. user secrets (`dotnet user-secrets`, Development only)
4. environment variables
5. `NEXTMQTT_*` environment variables
6. command-line arguments

The container image sets `ASPNETCORE_ENVIRONMENT=Production`. The default
`appsettings.json` is intentionally permissive for local evaluation; override
authentication and ACL settings before production use.

## Environment variable format

Two forms are supported.

**Prefixed configuration keys** use `NEXTMQTT_` and `__` for section
separators:

```bash
NEXTMQTT_BROKER__MAXPACKETSIZE=2097152
NEXTMQTT_SERVER__HTTP__PORT=9090
NEXTMQTT_CLUSTER__SEEDS__0=http://node-b:8080
```

**Bootstrap variables** are read explicitly:

| Variable | Purpose |
| --- | --- |
| `NEXTMQTT_ADMIN_PASSWORD` | Plain admin password, hashed at startup (recommended) |
| `NEXTMQTT_ADMIN_USERNAME` | Admin username override |
| `NEXTMQTT_ADMIN_TOKEN_SECRET` | Stable HMAC secret for dashboard tokens |
| `NEXTMQTT_ALLOW_ANONYMOUS` | `true`/`false` anonymous MQTT access |

::: tip Admin tokens
If `NEXTMQTT_ADMIN_TOKEN_SECRET` is unset, an ephemeral key is generated. All
tokens are invalidated on restart, and multi-node dashboards cannot share
tokens. Set the same value on every node in production.
:::

## Server

```json
{
  "Server": {
    "Tcp": { "Enabled": true, "Host": "0.0.0.0", "Port": 1883 },
    "Tls": {
      "Enabled": false,
      "Host": "0.0.0.0",
      "Port": 8883,
      "CertificatePath": "/certs/server.pem",
      "CertificateKeyPath": "/certs/server.key",
      "Domain": "mqtt.example.com",
      "CertificatePassword": null,
      "RequireClientCertificate": false,
      "CertificateReloadSeconds": 0
    },
    "WebSocket": { "Enabled": true, "Path": "/mqtt" },
    "Http": {
      "Port": 8080,
      "WebSocketPort": 8083,
      "TlsPort": 8084,
      "CertificatePath": null,
      "CertificateKeyPath": null,
      "Domain": null,
      "CertificatePassword": null,
      "CertificateReloadSeconds": 0,
      "AllowedOrigins": ["http://localhost:5173"]
    }
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `Tcp:Enabled` | `true` | Raw MQTT listener |
| `Tcp:Host` | `0.0.0.0` | IP address to bind |
| `Tcp:Port` | `1883` | MQTT port |
| `Tls:Enabled` | `false` | TLS MQTT listener |
| `Tls:CertificatePath` | — | PFX/PKCS#12 or PEM path |
| `Tls:CertificateKeyPath` | — | PEM private key; a sibling `.key` is used when omitted |
| `Tls:Domain` | — | Warn at startup when the certificate does not cover this name |
| `Tls:CertificatePassword` | — | PFX password |
| `Tls:RequireClientCertificate` | `false` | Request a client certificate (validation is platform default) |
| `Tls:CertificateReloadSeconds` | `0` | Re-read the TLS certificate at this interval; `0` disables reloading |
| `WebSocket:Enabled` | `true` | Serve MQTT over WebSocket |
| `WebSocket:Path` | `/mqtt` | HTTP path |
| `Http:Port` | `8080` | API and dashboard port |
| `Http:WebSocketPort` | `8083` | Additional Kestrel endpoint for browser MQTT |
| `Http:TlsPort` | `8084` | HTTPS endpoint when a certificate is configured |
| `Http:CertificateReloadSeconds` | `0` | Re-read the HTTPS certificate at this interval; `0` disables reloading |
| `Http:AllowedOrigins` | localhost dev origins | CORS allow-list for the dashboard API |
| `DrainTimeoutSeconds` | `5` | On shutdown, how long to wait for inflight QoS acknowledgements |

Setting `Http:WebSocketPort` equal to `Http:Port` disables the extra endpoint.

When a reload interval is set, the certificate and key files are re-read on that
interval. New connections use the new certificate; existing connections keep
their certificate until they close. A failed reload logs a warning and keeps the
current certificate, so a half-written file does not take the listener down.
Replace files atomically (write a temporary file and rename it) to avoid reading
a partial PEM.

## Broker

```json
{
  "Broker": {
    "MaxPacketSize": 1048576,
    "OutboundBatchSize": 64,
    "MaxInflightMessages": 32,
    "MaxQueuedMessages": 1000,
    "MaxSubscriptionsPerSession": 1000,
    "MaxTopicAlias": 32,
    "ConnectTimeout": "00:00:10",
    "RetransmitInterval": "00:00:10",
    "SweepInterval": "00:00:30",
    "MaxClientIdLength": 256,
    "AllowZeroLengthClientId": true
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `MaxPacketSize` | 1 MiB | Hard limit per packet |
| `OutboundBatchSize` | 64 | Frames coalesced into one socket write; 1 sends every frame separately |
| `MaxInflightMessages` | 32 | Outbound QoS 1/2 window and advertised receive maximum |
| `MaxQueuedMessages` | 1000 | Offline queue per persistent session |
| `MaxSubscriptionsPerSession` | 1000 | Subscription quota |
| `MaxTopicAlias` | 32 | Inbound topic alias table size |
| `MaxSubscriptionIdentifiersPerClient` | 0 | Subscriptions per client that may carry an identifier; 0 disables |
| `ConnectTimeout` | 10 s | Time allowed to send CONNECT |
| `RetransmitInterval` | 10 s | QoS retransmission timer |
| `SweepInterval` | 30 s | Expiry and maintenance cadence |
| `MaxClientIdLength` | 256 | Reject longer identifiers |
| `AllowZeroLengthClientId` | `true` | Assign an id when the client sends none |

## Rate limits

Off by default. Both limits are token buckets: a burst is allowed, then the
sustained rate applies.

```json
{
  "RateLimits": {
    "ConnectPerSecondPerIp": 0,
    "ConnectBurst": 0,
    "PublishPerSecondPerClient": 0,
    "PublishBurst": 0
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `ConnectPerSecondPerIp` | `0` | Accepted CONNECTs per second per remote address; `0` disables |
| `ConnectBurst` | `0` | Burst size for connects; `0` uses the per-second rate |
| `PublishPerSecondPerClient` | `0` | Accepted PUBLISH packets per second per client; `0` disables |
| `PublishBurst` | `0` | Burst size for publishes; `0` uses the per-second rate |
| `Topics[].Filter` | – | Topic filter for a shared quota |
| `Topics[].PublishPerSecond` | `0` | Accepted publishes per second across all clients |
| `Topics[].Burst` | `0` | Burst size; `0` uses the per-second rate |

```bash
NEXTMQTT_RATELIMITS__CONNECTPERSECONDPERIP=20 \
NEXTMQTT_RATELIMITS__PUBLISHPERSECONDPERCLIENT=500 \
nextmqtt-server
```

Topic quotas are configured as a list, so a deployment can protect a few hot
topics without throttling everything:

```json
{
  "RateLimits": {
    "Topics": [
      { "Filter": "telemetry/#", "PublishPerSecond": 2000, "Burst": 4000 },
      { "Filter": "commands/#", "PublishPerSecond": 50 }
    ]
  }
}
```

Behaviour when a limit is hit:

- **CONNECT** above the per-address rate is answered with CONNACK
  `0x9F Connection rate exceeded` on MQTT 5, or `0x03 Server unavailable` on
  MQTT 3.1.1, then the socket is closed.
- **PUBLISH** above the per-client rate is *dropped* but still acknowledged
  (PUBACK, or PUBREC with `0x96 Message rate too high` on MQTT 5), so clients do
  not retransmit. Dropped messages increment
  `nextmqtt_publishes_rate_limited_total`, `nextmqtt_messages_dropped_total`,
  `nextmqtt_drops_total{reason="rate_limit"}` and `nextmqtt_publishes_received_total`.
- CONNECT rejections increment `nextmqtt_connections_rate_limited_total`.

Limits describe the **whole cluster**. Each node divides the configured rate and
burst by the number of live nodes (minimum one token), so three nodes with
`PublishPerSecondPerClient = 500` allow about 500 messages per second per
client in total, not 1500. Membership is re-evaluated every sweep; a node that
just joined or left can transiently overshoot because there is no global
counter. A standalone broker uses the configured values unchanged.

## Storage

Retained messages live in memory by default. Set the store to `File` to journal
them to disk so they survive a restart. Sessions and replicas have their own
settings further down.

```json
{
  "Storage": {
    "Retained": {
      "Mode": "Memory",
      "Path": "data/retained.log",
      "CompactThresholdBytes": 4194304
    }
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `Mode` | `Memory` | `Memory` or `File` |
| `Path` | `data/retained.log` | Journal file; missing parent directories are created |
| `CompactThresholdBytes` | 4 MiB | Rewrite the journal once it grows past this size |

```bash
NEXTMQTT_STORAGE__RETAINED__MODE=file \
NEXTMQTT_STORAGE__RETAINED__PATH=/app/data/retained.log \
nextmqtt-server
```

The journal is JSON lines: one `set` or `remove` operation per line with the
topic, base64 payload, QoS, timestamps and MQTT 5 properties. The broker replays
it at startup, skips expired entries and compacts when the file is too large; a
torn final line is ignored instead of failing the boot. Each cluster node keeps
its own journal, so a node that was offline still recovers what it had stored.

Persistent sessions are snapshotted separately:

```json
{
  "Storage": {
    "Session": {
      "Mode": "Memory",
      "Path": "data/sessions.json",
      "SnapshotSeconds": 30
    }
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `Mode` | `Memory` | `Memory` or `File` |
| `Path` | `data/sessions.json` | Snapshot file, replaced atomically |
| `SnapshotSeconds` | 30 | Rewrite interval; unchanged state is skipped |

A snapshot holds every persistent session: identity, expiry, subscriptions, the
offline queue with its MQTT 5 properties, inbound QoS 2 publishes that are
waiting for PUBREL, and outbound messages that were waiting for acknowledgement.
The acknowledgement state itself is not stored: those messages are replayed as
queued messages after a restart, so a duplicate is possible and the window is
bounded by `MaxInflightMessages`. Snapshots are also written on graceful
shutdown.

### Format versions

All three files carry a format version. A retained journal starts with
`#nextmqtt.retained 2`; every persisted session and replica record stores
`formatVersion: 2`. Files without a version are legacy format 1 and are upgraded
the next time they are written; the retained journal is rewritten once at
startup. A file written by a newer build is rejected with a clear error and left
untouched, so upgrade NextMQTT instead of downgrading and losing data. Older
builds skip the retained header and ignore the version field, which keeps
rollback safe as long as the newer format did not add fields.

### Session replicas

Replicas received from peers are in memory by default. Persisting them keeps the
cluster able to recover a session even when every node restarts at once:

```json
{
  "Storage": {
    "Replicas": {
      "Mode": "File",
      "Path": "data/session-replicas.json",
      "ShardCount": 16
    }
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `Mode` | `Memory` | `Memory` or `File` |
| `Path` | `data/session-replicas.json` | Base path; shard numbers are inserted before the extension |
| `ShardCount` | 16 | Files the replicas are spread over; `1` writes a single file |

Each shard is a JSON array of `{ session, ownerNodeId, version, updatedAtUnix }`.
A session carries its subscriptions, offline queue, inbound QoS 2 state and outbound
messages that were waiting for acknowledgement. Replicas are assigned by a hash of
the client id, so a change rewrites only the shard it belongs to; unchanged shards
are skipped entirely. Writes happen at
most every five seconds while replicas change and once on shutdown. A corrupt
shard is ignored, and replicas whose session expiry already passed are dropped
on load. A single file written by an earlier version is read at startup and
replaced by shards on the first save.

### MQTT users

The dashboard can create, edit and delete the username/password accounts used by
MQTT over TCP, WebSocket and TLS. Accounts live in a versioned JSON file by
default, so no external database is required.

```json
{
  "Storage": {
    "Users": {
      "Mode": "File",
      "Path": "data/users.json"
    }
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `Mode` | `File` | `File` keeps accounts across restarts; `Memory` is for demos |
| `Path` | `data/users.json` | Account file; missing parent directories are created |

The file is `{ "formatVersion": 1, "users": [...] }` and is replaced atomically
through a temporary sibling. A newer `formatVersion` is rejected instead of
being overwritten. Passwords are stored as PBKDF2-SHA256 hashes and are never
returned by the API.

`Authentication:Users` seeds the file the first time it is created. Once the
file exists it is authoritative: deleting a seeded account keeps it deleted,
and changing its password from the dashboard invalidates the old one. Changes
apply to the next CONNECT without a restart. In a cluster the node that handled
the change pushes the full account set to its live peers over the signed
cluster channel. A node that starts with an empty file pulls the set once from a
live peer; a node that already has accounts keeps its local file.

Kubernetes StatefulSets in this repository mount `data/` as `emptyDir`, so a
recreated pod recovers accounts from a live peer but a cluster-wide restart
loses them. Use a persistent volume for the account file when accounts must
survive losing every pod at once.

The store implements `IUserStore`; a SQLite adapter can replace the file backend
without changing the authenticator, the admin API or the dashboard. The file
backend is the default because it has no native dependency and is easy to back
up with the other files under `data/`.

### ACL storage

The ordered ACL document is file-backed by default. The dashboard **System → ACL**
page and `PUT /api/v1/acl` replace it atomically.

```json
{
  "Storage": {
    "Acl": {
      "Mode": "File",
      "Path": "data/acl.json"
    }
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `Mode` | `File` | `File` keeps rules across restarts; `Memory` is for demos |
| `Path` | `data/acl.json` | ACL file; missing parent directories are created |

`Acl:DefaultPolicy` and `Acl:Rules` seed the file the first time it is created.
After that the file is authoritative, so changing rules in the dashboard is not
overwritten by a restart. The authorizer reads the latest snapshot on every
check; a cluster node pushes changes to its live peers and a node that starts
with a newly created file pulls the set from a live peer.

## Backups

`GET /api/v1/backup` returns a portable JSON document with retained messages and
persistent sessions; `POST /api/v1/backup` imports one. Import replaces the
retained set, adds sessions whose client id is not currently online and keeps
live sessions untouched.

```bash
TOKEN=$(curl -s -X POST http://localhost:8080/api/v1/auth/login \
  -H 'content-type: application/json' \
  -d '{"username":"admin","password":"..."}' | jq -r .token)

curl -s http://localhost:8080/api/v1/backup \
  -H "Authorization: Bearer $TOKEN" > nextmqtt-backup.json

curl -s -X POST http://localhost:8080/api/v1/backup \
  -H "Authorization: Bearer $TOKEN" \
  -H 'content-type: application/json' \
  --data @nextmqtt-backup.json
```


## Integrations

Outbound webhooks feed matching publishes to an HTTP endpoint without blocking
MQTT delivery. Each rule has its own bounded queue and background worker; when a
queue is full the event is dropped and counted.

```json
{
  "Integrations": {
    "Webhooks": [
      {
        "Name": "audit",
        "Filter": "audit/#",
        "Url": "https://ops.example.com/hooks/mqtt",
        "TimeoutMs": 3000,
        "MaxQueue": 1000,
        "Headers": { "Authorization": "Bearer <token>" },
        "IncludePayload": true
      }
    ]
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `Filter` | `#` | Topic filter that selects messages |
| `Url` | – | Absolute http/https endpoint |
| `TimeoutMs` | 5000 | Per-attempt timeout |
| `MaxQueue` | 1000 | Buffered events before drops |
| `Headers` | – | Extra request headers |
| `IncludePayload` | `true` | Send the base64 payload |

Delivery is at-least-once per event per rule, with up to three attempts and
backoff; failures are logged and counted. The body is JSON:
`{ name, topic, qos, retain, receivedAt, payload }`. Only the node that first
accepted the publish posts the event, so a cluster does not duplicate webhooks.

### Routing rules

```json
{
  "Integrations": {
    "Rules": [
      { "Filter": "debug/#", "Action": "drop" },
      { "Filter": "health/ping", "Action": "drop" },
      { "Filter": "legacy/#", "Action": "rewrite", "Target": "modern/" }
    ]
  }
}
```

A matching message is discarded before retained storage, delivery and cluster
forwarding, and counts in `nextmqtt_messages_dropped_total`. `rewrite` replaces
the literal part of the filter with `Target` and keeps the remainder, so
`legacy/a/b` becomes `modern/a/b`; a filter without wildcards replaces the whole
topic. Drop rules win over rewrite rules, and a rewrite that produces an invalid
topic drops the message.

## Plugins

Plugins run in-process, in a collectible load context, and are discovered from
`plugin.json` manifests. The contract version must match the host's.

```json
{
  "Plugins": {
    "Enabled": true,
    "Directory": "plugins",
    "Authenticator": "MyCompany.Auth.MyAuthenticator",
    "LifecycleTimeoutSeconds": 10
  }
}
```

```text
plugins/audit/
  plugin.json          { "name": "audit", "version": "1.0.0", "contractVersion": 1, "entryAssembly": "MyCompany.Audit.dll" }
  MyCompany.Audit.dll
```

| Option | Default | Description |
| --- | --- | --- |
| `Enabled` | `false` | Load plugins at startup |
| `Directory` | `plugins` | Folder scanned recursively for `plugin.json` |
| `Authenticator` | – | Full type name of the `IClientAuthenticator` to use |
| `Authorizer` | – | Full type name of the `ITopicAuthorizer` to use |
| `LifecycleTimeoutSeconds` | `10` | Limit for one `Initialize` or `Dispose` callback; `0` disables it |

A plugin is loaded only if its manifest names an existing assembly and the
contract version matches; otherwise it is logged and skipped. Plugins run with
broker privileges — this is an extension mechanism, not a sandbox.

A reload is atomic: if a manifest, contract version, assembly or initialization
fails, the newly loaded host is discarded, the previous host and hooks stay
active, and the API reports `failedReloads` plus `lastError`. Startup stays
lenient and skips a broken plugin. Lifecycle callbacks run under
`LifecycleTimeoutSeconds`; a timed-out callback is rejected and its load context
is unloaded, but a synchronous callback cannot be aborted, so plugins must
return quickly.

### NATS bridge

```json
{
  "Integrations": {
    "Nats": {
      "Enabled": true,
      "Url": "nats://127.0.0.1:4222",
      "SubjectPrefix": "mqtt.",
      "Filter": "telemetry/#",
      "MaxQueue": 5000
    }
  }
}
```

Publishes matching the filter are forwarded as `PUB` frames over the NATS text
protocol; `/` becomes `.` and unsafe characters become `_`. A bounded queue
absorbs bursts, the worker reconnects every two seconds, and only the node that
first accepted the message forwards, so clusters do not duplicate.

### Kafka bridge

```json
{
  "Integrations": {
    "Kafka": {
      "Enabled": true,
      "BootstrapServers": "127.0.0.1:9092",
      "TopicPrefix": "mqtt.",
      "Filter": "telemetry/#",
      "Compression": "gzip"
    }
  }
}
```

`Confluent.Kafka` (Apache-2.0) is the only runtime NuGet dependency, approved
in ADR 0007. Topics map the same way as NATS (`/` → `.`, unsafe characters →
`_`), a bounded queue absorbs bursts, and a broken broker address only logs a
warning at startup instead of failing the listener.

### RabbitMQ bridge

```json
{
  "Integrations": {
    "Rabbit": {
      "Enabled": true,
      "HostName": "127.0.0.1",
      "Port": 5672,
      "UserName": "…",
      "Password": "…",
      "Exchange": "nextmqtt",
      "RoutingKeyPrefix": "mqtt.",
      "Filter": "telemetry/#"
    }
  }
}
```

Messages are published to a durable `topic` exchange with publisher confirms,
so `Forwarded` only counts what RabbitMQ accepted. Routing keys use the same
mapping as NATS (`/` → `.`, unsafe characters → `_`). Kafka and RabbitMQ can
run at the same time.

## Authentication

```json
{
  "Authentication": {
    "AllowAnonymous": false,
    "Superusers": ["ops"],
    "Users": [
      {
        "Username": "device-1",
        "PasswordHash": "pbkdf2-sha256$210000$...$...",
        "Roles": ["devices"]
      }
    ],
    "Jwt": {
      "Secret": "at-least-32-random-characters",
      "Issuer": null,
      "Audience": null,
      "UsernameClaim": "sub",
      "RoleClaim": "roles",
      "RequireExpiration": true
    }
  }
}
```

Generate a password hash with the CLI:

```bash
dotnet run --project src/NextMqtt.Cli -- hash-password --password 'correct horse battery staple'
```

The hash format is `pbkdf2-sha256$iterations$salt-base64$hash-base64`. The
default is 210,000 iterations.

JWT authentication uses the MQTT password field. A token is accepted when it
has a valid HS256 signature, `exp` (by default), and the configured issuer and
audience. The `sub` claim becomes the username; the `roles` claim determines
superuser status (`admin`) and can be used by future policy modules.

## ACL

```json
{
  "Acl": {
    "DefaultPolicy": "Deny",
    "Rules": [
      { "Effect": "Allow", "Action": "Subscribe", "Topic": "$SYS/#" },
      { "Effect": "Allow", "Action": "Both", "Topic": "devices/${clientid}/#" },
      { "Effect": "Allow", "Action": "Subscribe", "Topic": "public/#" },
      { "Effect": "Deny", "Action": "Publish", "Topic": "public/audit/#", "Username": "*" }
    ]
  }
}
```

Prefer the dashboard **System → ACL** page or `PUT /api/v1/acl` for changes.
`Acl:DefaultPolicy` and `Acl:Rules` seed the ACL file only on first creation;
after that the file is authoritative. See [ACL storage](#acl-storage).

Rules are evaluated in order; the first matching rule decides. A rule matches
when its `Action`, `Username` and `ClientId` globs match. Supported
placeholders in `Topic` are `${username}` and `${clientid}`. `DefaultPolicy` is
`Deny` or `Allow`.

Subscribe rules must **cover** the requested filter, not merely overlap it. For
example, `sensors/#` covers `sensors/+/temperature`; `sensors/+` does not cover
`sensors/#`.

Superusers bypass all ACL checks. A user is a superuser when listed in
`Authentication:Superusers` or assigned the `admin` role.

## Admin

```json
{
  "Admin": {
    "Username": "admin",
    "TokenSecret": null,
    "PreviousTokenSecrets": [],
    "TokenLifetimeMinutes": 480,
    "MetricsRequireAuth": false,
    "RequestsPerSecondPerIp": 50,
    "RequestBurst": 100,
    "LoginsPerMinutePerIp": 10,
    "LoginBurst": 10,
    "TrustForwardedFor": false,
    "ApiKeySha256": []
  }
}
```

| Option | Description |
| --- | --- |
| `Username` | Dashboard username |
| `PasswordHash` | PBKDF2 hash; `NEXTMQTT_ADMIN_PASSWORD` is easier |
| `TokenSecret` | HMAC key for dashboard tokens; new tokens are signed with it |
| `PreviousTokenSecrets` | Old secrets still accepted until their tokens expire |
| `TokenLifetimeMinutes` | Token lifetime, clamped to 5–10,080 minutes |
| `MetricsRequireAuth` | Protect `/metrics` with the admin token |
| `RequestsPerSecondPerIp` | Sustained management-API rate per address; `0` disables |
| `RequestBurst` | Burst for the general limit |
| `LoginsPerMinutePerIp` | Separate login rate per address; `0` disables |
| `LoginBurst` | Burst for the login limit |
| `TrustForwardedFor` | Use the first `X-Forwarded-For` address behind a trusted proxy |
| `ApiKeySha256` | SHA-256 hex digests accepted via `X-API-Key` |

Requests over the limit receive `429` with a `Retry-After` header. The login
bucket is independent, so normal API use cannot consume the password-attempt
budget.

Rotate a token secret without logging everyone out:

1. Set the new value in `TokenSecret` (or `NEXTMQTT_ADMIN_TOKEN_SECRET`).
2. Move the old value into `PreviousTokenSecrets` (or comma-separate it in
   `NEXTMQTT_ADMIN_PREVIOUS_TOKEN_SECRETS`).
3. Restart, then remove the old value after `TokenLifetimeMinutes` has passed.

Generate an API key hash:

```bash
printf '%s' 'my-api-key' | sha256sum
```

## Cluster

```json
{
  "Cluster": {
    "Enabled": true,
    "NodeId": "node-a",
    "AdvertiseUrl": "http://node-a:8080",
    "Seeds": ["http://node-b:8080", "http://node-c:8080"],
    "Secret": "shared-secret-at-least-16-chars",
    "HeartbeatSeconds": 5,
    "NodeTimeoutSeconds": 20,
    "RequestTimeoutSeconds": 5,
    "MaxFiltersPerHeartbeat": 10000,
    "PublishQueueCapacity": 4096,
    "PublishBatchSize": 64,
    "PublishBatchBytes": 1048576,
    "DataPort": 8090,
    "SessionReplicaSeconds": 5,
    "SessionReplicaBatchSize": 200,
    "SessionReplicaCapacity": 20000
  }
}
```

`SessionReplicaSeconds` controls how often a node pushes session replicas to its
peers so a crash does not lose the sessions it owns; `0` disables replication.
Each round pushes `SessionReplicaBatchSize` sessions and continues where the
previous round stopped. With more persistent sessions than the batch size, one
session's replica can be up to
`ceil(sessions / batch size) × SessionReplicaSeconds` old; raise the batch size
or accept a longer recovery point on large nodes. `SessionReplicaCapacity` caps
how many replicas a node keeps in memory (default 20,000); expired entries are
dropped first, then the oldest by update time.

Cross-node forwarding gives every peer its own bounded queue.
`PublishQueueCapacity` (default 4096) caps that queue; when it is full the copy
is dropped and counted instead of slowing local publishing. The queue is drained
in batches of up to `PublishBatchSize` messages (default 64) or
`PublishBatchBytes` (default 1 MiB before JSON encoding), and only messages that
are already queued are combined, so a lone publish still leaves immediately.

The forward queue uses a persistent TCP data link on `DataPort` (default 8090).
The connecting node proves knowledge of `Secret` with an HMAC-SHA256 handshake
over its node id and a timestamp; after that, batches are framed and sent without
a per-batch response. The port only needs to be reachable between nodes. Set
`DataPort` to 0 to keep forwarding over signed HTTP batches instead.

Failed batches retry with exponential backoff up to 30 seconds. If a peer remains
unavailable, the bounded queue drops new messages and counts them in
`PublishesDropped`.

When clustering is enabled, `AdvertiseUrl` must be reachable from peers and
`Secret` must be at least 16 characters. See [Clustering](/clustering).

## Logging

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning",
      "NextMqtt": "Information"
    }
  }
}
```

Logs go to stdout in a plain, container-friendly format. Set
`Logging:LogLevel:NextMqtt=Debug` for protocol-level detail. Set
`Logging:JsonConsole=true` to replace the plain console provider with the
built-in JSON formatter; scopes are included, so lines carry `clientId`,
`nodeId` and `messageId` when the code path has them.

## Tracing

Tracing is disabled by default. Enable OTLP/HTTP JSON export when a collector is
available:

```json
{
  "Tracing": {
    "Enabled": true,
    "Endpoint": "http://otel-collector:4318/v1/traces",
    "ServiceName": "nextmqtt",
    "SampleRatio": 0.1,
    "ExportIntervalSeconds": 5,
    "MaxBatchSize": 512,
    "MaxQueue": 4096,
    "Headers": { "x-api-key": "collector-key" }
  }
}
```

| Option | Default | Description |
| --- | --- | --- |
| `Enabled` | `false` | Register the listener and exporter |
| `Endpoint` | `http://localhost:4318/v1/traces` | OTLP/HTTP traces URL |
| `ServiceName` | `nextmqtt` | `service.name` resource attribute |
| `SampleRatio` | `1.0` | Head-based sampling between 0 and 1 |
| `ExportIntervalSeconds` | `5` | Seconds between export attempts |
| `MaxBatchSize` | `512` | Spans per request |
| `MaxQueue` | `4096` | Bounded queue; a full queue drops spans |
| `Headers` | – | Extra HTTP headers for the collector |

Spans cover `mqtt.connect`, `mqtt.publish`, `mqtt.deliver` and
`mqtt.cluster.receive`. Attributes include `mqtt.topic`, `mqtt.qos`,
`mqtt.message_id`, `mqtt.client_id` and `node.id`, so one message can be followed
from CONNECT through local delivery and cluster forwarding. Trace context is
carried to peers in the cluster publish message. Export never blocks publishing:
a slow or unavailable collector costs dropped spans, not delayed messages. The
exporter speaks OTLP/HTTP JSON only; protobuf and gRPC are not supported
(ADR 0010).

## Reverse proxies

Kestrel does not terminate TLS for the dashboard unless `Http:CertificatePath`
is set. If you terminate at an ingress or load balancer:

- forward `X-Forwarded-For` and `X-Forwarded-Proto`;
- enable WebSocket upgrades for `/mqtt`;
- keep read timeouts above the MQTT keep-alive interval;
- restrict `/internal/cluster/*` to broker-to-broker traffic.
