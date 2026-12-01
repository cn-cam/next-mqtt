# ADR 0013: Atomic plugin reload and bounded lifecycle callbacks

- Status: accepted
- Date: 2026-12-01

## Context

Plugins run in-process with broker permissions. A reload used to rescan the
directory, swap authentication and authorisation, and unload the previous host.
If the new manifest, contract version, assembly or `Initialize` failed halfway,
the broker could be left with a partially applied host while the old hooks were
already gone.

Lifecycle callbacks are synchronous. .NET cannot abort a running callback, so a
plugin that blocks forever can stall the reload path even with a timeout.

## Decision

1. **Startup stays lenient.** A broken plugin is logged and skipped so one bad
   extension does not stop the broker.
2. **Reload is strict and atomic.** The new host is fully loaded and initialised
   before anything is swapped. Any failure discards the new host, unloads its
   contexts and keeps the previous host and authenticator/authorizer hooks
   active.
3. **Reload failures are observable.** `GET /api/v1/plugins` reports
   `failedReloads` and `lastError`; a later successful reload clears the error.
4. **Lifecycle callbacks are bounded.** `Plugins:LifecycleTimeoutSeconds`
   (default 10, `0` disables) limits each `Initialize` and `Dispose`. A timeout
   rejects the plugin and unloads its context.
5. **A timeout is not an abort.** The broker stops waiting and unloads the
   context, but a synchronous callback may still be running. Plugins must return
   quickly; this is documented rather than hidden.

## Consequences

- A failed reload is safe to retry after fixing the plugin; the previous host
  keeps serving traffic.
- Reload latency is bounded by the number of plugins times the timeout, not by a
  single misbehaving callback.
- Plugin authors cannot rely on the broker forcibly stopping their threads.

## Follow-up

1. Expose plugin lifecycle durations through metrics (done in 0.32.0).
2. Revisit out-of-process plugins only if isolation becomes a requirement.
