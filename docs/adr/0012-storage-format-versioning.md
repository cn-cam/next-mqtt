# ADR 0012: Version every on-disk format

- Status: accepted
- Date: 2026-12-01

## Context

Retained journals, session snapshots and session replicas outlive a single
process. A downgrade or a rolling upgrade can therefore meet a file written by a
newer build. Silently ignoring unknown fields and then rewriting the file loses
data; refusing every change makes upgrades impossible.

The formats also started unversioned, so existing deployments already have files
with no marker.

## Decision

1. **Every store carries a format version.** The retained journal starts with a
   `#nextmqtt.retained 2` header; each session and replica record stores
   `formatVersion: 2`.
2. **Unversioned files are version 1.** They are read as before and upgraded on
   the next write. The retained journal is rewritten once at startup so the
   header exists before any append.
3. **Newer versions are rejected, not rewritten.** The broker throws
   `StorageFormatVersionException` during startup, names the file and both
   versions, and leaves the file untouched. Starting empty would risk
   overwriting data the build cannot understand.
4. **The retained header is deliberately not JSON.** Older builds skip a line
   that fails JSON parsing, so a rollback does not interpret the header as an
   empty retained message. Session and replica version fields are additive and
   older builds ignore them.
5. **Writes stay atomic.** Snapshots and shards go through a temporary sibling
   and rename; the retained journal compacts through the same pattern.

## Consequences

- Upgrading is automatic; downgrading after a newer format added fields is not
  supported and fails fast.
- Format changes need a new version constant, migration or rejection tests, and
  a release note.
- The version is per record for snapshots, so an empty file needs no marker.

## Follow-up

1. Add a migration test for every new version.
2. Keep the backup format version independent; it is a portable document, not a
   storage file.
