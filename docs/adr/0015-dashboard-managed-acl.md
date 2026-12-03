# ADR 0015: Dashboard-managed ACL rules with a live snapshot

- Status: accepted
- Date: 2026-12-03

## Context

Topic ACL rules lived only in `Acl:Rules` and were compiled once at startup.
Adding a device or tightening a topic therefore required editing configuration
and restarting every node, even though accounts and other operational data are
already managed from the dashboard. Rule order is part of the security policy:
the first matching rule wins, so a partial update could briefly expose a topic.

## Decision

1. **The whole document is the unit of change.** `GET /api/v1/acl` returns the
   default policy and ordered rules; `PUT /api/v1/acl` validates and replaces
   the entire document atomically.
2. **The built-in authorizer follows a store.** `AclStore` holds an immutable
   snapshot and an already compiled `TopicAuthorizer`. Every authorization
   check reads the latest snapshot, so there is no restart and no partially
   updated rule list.
3. **The default backend is a versioned JSON file.** `Storage:Acl` selects
   `File` (default) or `Memory`; the default path is `data/acl.json`. Writes go
   through a temporary sibling and rename, and a newer `formatVersion` is
   rejected.
4. **Configuration seeds once.** `Acl:DefaultPolicy` and `Acl:Rules` populate a
   new file and are ignored afterwards. Dashboard changes therefore survive a
   restart and are not overwritten by the bootstrap configuration.
5. **Validation is shared.** The API accepts `allow`/`deny`, `publish`/
   `subscribe`/`both`, topic filters with `${username}` and `${clientid}`, and
   `*`/`?` identity globs. The store enforces the same limits, including an
   upper bound of 1,000 rules, before publishing a new snapshot.
6. **Cluster changes are pushed.** The node that handled the change sends the
   full default policy and rule list over the HMAC-signed channel. A node that
   starts with a newly created file pulls the set from a live peer, mirroring
   account recovery.
7. **Plugin precedence is unchanged.** While a custom authorizer plugin is
   loaded it remains the decision point; the built-in rules continue to be
   stored and take effect again when the plugin is unloaded.

## Consequences

- ACL edits apply to the next publish or subscribe check without a restart.
- A single-node deployment needs no extra service or NuGet package.
- The ACL file must be included in backups and protected by file permissions.
- Cluster propagation is best effort. A peer that was offline when a change was
  made receives the next successful change, not a replay on reconnect alone.
- Kubernetes `emptyDir` data volumes recover rules from a live peer but need a
  persistent volume to survive losing every pod at once.
- Rule changes are logged but not individually audited.

## Follow-up

1. Add stable rule identifiers and an append-only audit trail.
2. Add ACL import/export alongside the existing broker backup format.
3. Consider conditional rules (client attributes, connection properties) once
   the simple ordered model is no longer sufficient.
