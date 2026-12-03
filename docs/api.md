# REST API

The management API is served on `Server:Http:Port` (default 8080) under
`/api/v1`. The dashboard uses the same endpoints. Its **System → API console**
page can send every endpoint below with the signed-in session.

## Authentication

Public endpoints:

- `GET /healthz`, `GET /readyz`
- `GET /api/v1/health`, `GET /api/v1/ready`, `GET /api/v1/version`
- `POST /api/v1/auth/login`
- `GET /metrics` when `Admin:MetricsRequireAuth=false`

Everything else requires one of:

```http
Authorization: Bearer <token>
```

```http
X-API-Key: <api-key>
```

Tokens are issued by login and expire according to
`Admin:TokenLifetimeMinutes`. API keys are matched by SHA-256 digest.

### Login

```bash
TOKEN=$(curl -s http://localhost:8080/api/v1/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"admin","password":"change-me-now"}' | jq -r .token)
```

```json
{
  "token": "eyJhbGciOiJIUzI1NiIs...",
  "expiresAt": "2026-11-24T13:00:00Z",
  "username": "admin"
}
```

### Errors

Errors use a stable shape:

```json
{ "code": "unauthorized", "message": "A valid bearer token or API key is required." }
```

| Status | Meaning |
| --- | --- |
| 400 | Invalid request body or topic |
| 401 | Missing/invalid token or API key |
| 404 | Resource not found |
| 409 | Cluster message already seen |
| 413 | Request body too large |
| 500 | Unhandled server error |

## Endpoints

| Method | Path | Description |
| --- | --- | --- |
| GET | `/api/v1/health` | Version and liveness |
| GET | `/api/v1/ready` | Readiness and session count |
| GET | `/api/v1/version` | Product, runtime and environment |
| POST | `/api/v1/auth/login` | Issue a dashboard token |
| GET | `/api/v1/auth/me` | Current principal |
| GET | `/api/v1/stats` | Counters and 60-second publish series |
| GET | `/api/v1/clients` | Paginated clients/sessions |
| GET | `/api/v1/clients/{clientId}` | One client |
| DELETE | `/api/v1/clients/{clientId}` | Disconnect a client |
| GET | `/api/v1/subscriptions` | Paginated subscriptions |
| GET | `/api/v1/retained` | Paginated retained messages |
| DELETE | `/api/v1/retained?topic=...` | Delete a retained message |
| POST | `/api/v1/publish` | Publish through the broker |
| GET | `/api/v1/cluster` | Membership snapshot |
| GET | `/api/v1/logs` | Recent log entries, filtered by level and text |
| GET | `/api/v1/plugins` | Loaded plugins and which hooks are active |
| POST | `/api/v1/plugins/reload` | Rescan the plugin directory and swap the hooks |
| GET | `/api/v1/users` | List MQTT username/password accounts |
| POST | `/api/v1/users` | Create an MQTT account |
| PUT | `/api/v1/users/{username}` | Update an MQTT account |
| DELETE | `/api/v1/users/{username}` | Delete an MQTT account |
| GET | `/api/v1/acl` | Read the default policy and ordered ACL rules |
| PUT | `/api/v1/acl` | Replace the default policy and ordered ACL rules |
| GET | `/api/v1/config` | Effective safe configuration |
| GET | `/metrics` | Prometheus exposition |

### Logs

```http
GET /api/v1/logs?level=Warning&search=cluster&limit=200
```

```json
{
  "entries": [
    {
      "timestamp": "2026-11-25T20:00:52.123+00:00",
      "level": "Warning",
      "category": "NextMqtt.Broker.Clustering.ClusterRouter",
      "message": "Cluster node node-b timed out and was removed",
      "exception": null
    }
  ],
  "total": 42,
  "capacity": 2000,
  "level": "Warning"
}
```

`level` accepts `trace`, `debug`, `information`/`info`, `warning`/`warn`,
`error`, `critical`/`fatal`. Entries are kept in a bounded in-memory ring, so
`total` can exceed `capacity`.

### Plugins

```http
GET /api/v1/plugins
```

```json
{
  "enabled": true,
  "directory": "plugins",
  "contractVersion": 1,
  "authenticator": "ProbeAuth.DenyAllAuthenticator",
  "authorizer": null,
  "authenticatorLoaded": true,
  "authorizerLoaded": false,
  "instances": 1,
  "reloads": 0,
  "failedReloads": 0,
  "lastError": null,
  "plugins": [
    { "name": "probe-auth", "version": "1.0.0", "directory": "/app/plugins/probe-auth", "assembly": "ProbeAuth" }
  ]
}
```

`POST /api/v1/plugins/reload` re-reads the `Plugins` section from configuration
and loads a new host in strict mode. If a manifest, contract version, assembly or
initialization fails, the new host is discarded, the previous host and hooks stay
active, and the response reports the failure through `failedReloads` and
`lastError`. On success the authenticator and authorizer are swapped, then the
previous host is disposed and unloaded. A plugin that disappears from disk falls
back to the built-in implementation on the next successful reload; in-flight
requests finish against the old instance.

Plugins that implement `IPluginLifecycle` receive `Initialize(PluginContext)`
after construction and `Dispose()` before their load context is unloaded, so
files, threads and sockets can be released deterministically. Both callbacks run
under `LifecycleTimeoutSeconds`; a timeout rejects the plugin and unloads its
context, but a synchronous callback cannot be forced to stop. A plugin whose
`Initialize` throws is skipped and logged during startup, and rejects a reload.

### Users

The user endpoints manage the MQTT username/password accounts used by TCP,
WebSocket and TLS connections. The dashboard **System → Users** page uses the
same API.

```http
GET /api/v1/users
```

```json
[
  {
    "username": "device-1",
    "roles": ["devices"],
    "isSuperuser": false,
    "enabled": true,
    "createdAt": "2026-12-03T09:00:00+00:00",
    "updatedAt": "2026-12-03T09:00:00+00:00"
  }
]
```

Create an account with a password of at least eight characters:

```http
POST /api/v1/users
Content-Type: application/json

{
  "username": "device-1",
  "password": "a-long-password",
  "roles": ["devices"],
  "isSuperuser": false,
  "enabled": true
}
```

`PUT /api/v1/users/{username}` updates the password, roles, superuser flag or
enabled flag; omitted fields stay unchanged and an empty password keeps the
current one. Usernames are case-sensitive, cannot be renamed and cannot contain
slashes. Deleting an
account does not disconnect sessions that are already established, but new
logins fail.

Accounts are stored in `Storage:Users:Path` (default `data/users.json`) and are
reloaded by the authenticator on every CONNECT, so changes apply immediately
without a restart. Password hashes are never returned. In a cluster the node
that handled the change pushes the full account set to its live peers over the
signed cluster channel.

### ACL

The ACL endpoints manage the ordered publish and subscribe rules used by the
built-in authorizer. The dashboard **System → ACL** page uses the same API.

```http
GET /api/v1/acl
```

```json
{
  "defaultPolicy": "deny",
  "rules": [
    {
      "effect": "allow",
      "action": "both",
      "topic": "devices/${clientid}/#",
      "username": "device-*"
    }
  ]
}
```

`PUT /api/v1/acl` replaces the whole document in one atomic step, which keeps
the order deterministic:

```http
PUT /api/v1/acl
Content-Type: application/json

{
  "defaultPolicy": "deny",
  "rules": [
    { "effect": "deny", "action": "publish", "topic": "audit/#" },
    { "effect": "allow", "action": "both", "topic": "devices/${username}/#" }
  ]
}
```

Rules are evaluated from top to bottom; the first matching rule decides and the
default policy applies when none match. `effect` is `allow` or `deny`, `action`
is `publish`, `subscribe` or `both`, and the topic supports `${username}` and
`${clientid}`. Username and client id accept `*` and `?` globs. A maximum of
1,000 rules is accepted.

A `*` identity glob also matches anonymous clients. Replacing the rules rechecks
stored subscriptions and removes those no longer allowed.

The document is stored in `Storage:Acl:Path` (default `data/acl.json`) and the
authorizer reads the latest snapshot on every check, so changes apply without a
restart. In a cluster the node that handled the change pushes the full rule set
to its live peers over the signed channel. A custom plugin authorizer takes
precedence while it is loaded; the built-in rules remain stored and become
active again when the plugin is unloaded.

### List clients

```http
GET /api/v1/clients?search=device&page=1&pageSize=50
```

```json
{
  "items": [
    {
      "clientId": "device-1",
      "username": "device-1",
      "protocolVersion": "5.0",
      "connected": true,
      "remoteAddress": "10.0.0.12:52133",
      "connectedAt": "2026-11-24T12:00:00Z",
      "lastSeen": "2026-11-24T12:00:30Z",
      "sessionExpiryInterval": 3600,
      "subscriptions": 4,
      "inflightMessages": 0,
      "queuedMessages": 0,
      "isSuperuser": false
    }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 50
}
```

Search matches client id, username and remote address. Page size is clamped to
1–200.

### Disconnect a client

```bash
curl -X DELETE http://localhost:8080/api/v1/clients/device-1 \
  -H "Authorization: Bearer $TOKEN"
```

Returns `204` when the client was found, `404` otherwise.

### Subscriptions

```http
GET /api/v1/subscriptions?search=sensors&page=1&pageSize=100
```

Each item contains `clientId`, `filter`, `sharedGroup`, `qos`, `noLocal`,
`retainAsPublished`, `retainHandling` and `identifier`.

### Retained messages

```http
GET /api/v1/retained?search=sensors&page=1&pageSize=100
```

```json
{
  "items": [
    { "topic": "sensors/demo", "payloadBytes": 4, "qoS": "AtLeastOnce", "storedAt": "..." }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 100
}
```

Delete by query parameter (topic names contain `/`):

```bash
curl -X DELETE "http://localhost:8080/api/v1/retained?topic=sensors%2Fdemo" \
  -H "Authorization: Bearer $TOKEN"
```

### Publish

```bash
curl -X POST http://localhost:8080/api/v1/publish \
  -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{
    "topic": "devices/demo/command",
    "payload": "{\"action\":\"reboot\"}",
    "encoding": "plain",
    "qos": 1,
    "retain": false
  }'
```

```json
{ "topic": "devices/demo/command", "bytes": 18, "qos": 1, "retain": false }
```

- `encoding` is `plain` (UTF-8) or `base64`.
- `qos` must be 0, 1 or 2.
- `retain` stores the message as the last-known value.
- This is an administrative publish; client ACL rules do not apply.

### Cluster

```json
{
  "nodeId": "node-a",
  "status": "clustered",
  "nodes": [
    {
      "nodeId": "node-a",
      "address": "http://node-a:8080",
      "status": "alive",
      "lastSeen": "2026-11-24T12:00:00Z",
      "isSelf": true
    }
  ]
}
```

### Stats

`stats` includes monotonic counters, gauges and `messagesPerSecond`, an array of
60 one-second buckets. `collectedAt` is the server timestamp. `droppedByReason`
splits drops into stable labels, `deliveryLatency` and `authenticationLatency`
are histogram snapshots (bounds, cumulative counts, count and sum), and the
session takeover, replica recovery and replica push counters are included.

## Internal cluster API

These endpoints are for node-to-node traffic only and are signed with
`X-NextMQTT-Timestamp` and `X-NextMQTT-Signature` (hex HMAC-SHA256 over
`timestamp.body`):

- `POST /internal/cluster/heartbeat`
- `POST /internal/cluster/publish`
- `POST /internal/cluster/leave`
- `POST /internal/cluster/retained`
- `POST /internal/cluster/session/claim`

They are not covered by admin token authentication. Block them at the edge.
