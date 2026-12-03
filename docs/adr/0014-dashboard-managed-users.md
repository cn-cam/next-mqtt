# ADR 0014: Dashboard-managed accounts with a file-backed user store

- Status: accepted
- Date: 2026-12-03

## Context

MQTT credentials previously lived only in `Authentication:Users` and environment
variables. Changing a password or adding a device therefore required editing
configuration and restarting the broker, even though the dashboard already
managed every other operational resource. MQTT over TCP, WebSocket and TLS share
one authenticator, so a second credential store would have split the security
model.

The request also asked for a lightweight persistence backend that is easy to
switch. A relational database would add a native dependency and an external
service to a broker that otherwise runs from a single binary or small container.

## Decision

1. **One credential source.** `ClientAuthenticator` reads an `IUserStore` on
   every CONNECT. TCP, WebSocket and TLS therefore share the same accounts.
2. **The dashboard is the primary editor.** `GET`, `POST`, `PUT` and `DELETE`
   under `/api/v1/users` expose account management; the **System → Users** page
   uses those endpoints.
3. **The default backend is a versioned JSON file.** `Storage:Users` selects
   `File` (default) or `Memory`, and `Path` defaults to `data/users.json`.
   Writes go through a temporary sibling and rename. A newer `formatVersion` is
   rejected instead of being overwritten.
4. **Configuration seeds once.** `Authentication:Users` populates a new file and
   is ignored after that. This makes deletions and password changes durable;
   otherwise a restart would restore the old configuration password.
5. **Hashes never leave the server.** The API returns account metadata only.
   Passwords use the existing PBKDF2-SHA256 format and a minimum length of eight
   characters.
6. **Cluster changes are pushed, not polled.** The node that handled a change
   sends the full account set to live peers over the HMAC-signed cluster
   channel, reusing the existing transport and retry-free best-effort semantics.
7. **SQLite remains an implementation detail.** `IUserStore` is deliberately
   small. A SQLite adapter can be added later behind the same interface without
   changing the authenticator, API or dashboard.

## Consequences

- Credential changes apply to the next CONNECT and do not require a restart.
- A single-node deployment needs no extra service or NuGet package.
- The account file must be included in backups and protected by file
  permissions; it contains password hashes, not plaintext.
- A cluster write is eventually consistent. A peer that was offline when the
  change happened receives the full set on the next successful change, not on
  reconnect alone.
- Account edits are not audited beyond the server log. Add an audit trail before
  using this as a regulated identity store.

## Follow-up

1. Add an optional SQLite adapter if account volume or query needs grow.
2. Record who changed an account and when in an append-only audit log.
3. Add account import/export alongside the existing broker backup format.
