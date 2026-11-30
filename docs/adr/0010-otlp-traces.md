# ADR 0010: OTLP traces and JSON logs without a tracing SDK

- Status: accepted
- Date: 2026-11-30

## Context

Operators need to follow one message from CONNECT through routing, local
delivery and cluster forwarding. The audit list asks for OpenTelemetry traces,
structured logs correlated by `clientId`, `nodeId` and `messageId`, and plugin
lifecycle timings.

The repository rule is that runtime projects do not take third-party NuGet
dependencies without an ADR (ADR 0001). The OpenTelemetry .NET SDK is a sizeable
dependency tree with its own exporters, and the broker only needs three things:

1. spans with parent/child links and standard ids;
2. OTLP export to a collector;
3. a sampling switch and a batch queue.

`System.Diagnostics.ActivitySource` already provides 1, and the OTLP/HTTP JSON
encoding is a stable part of the OpenTelemetry specification.

## Decision

Use the built-in `ActivitySource` for instrumentation and ship a small batching
exporter that posts OTLP/HTTP JSON to `/v1/traces`. Do not reference the
OpenTelemetry SDK or exporter packages.

- Tracing is off by default. `Tracing:Enabled` registers the listener; without
  it `StartActivity` returns null and costs a branch.
- The exporter keeps a bounded queue, drops spans when the collector is slower
  than the broker, and never blocks a publish path on export.
- Trace context is propagated across nodes as an optional `traceParent` field on
  the cluster publish message; the receiver starts a `Consumer` span with that
  parent.
- Sampling is head-based on the trace id with `Tracing:SampleRatio`. Unsampled
  traces still propagate context but are not exported.
- Structured logs use `ILogger` scopes and the built-in JSON console formatter
  (`Logging:JsonConsole=true`). No logging package is added.

## Consequences

- No tracing SDK to patch or licence-review; the exporter is under our tests.
- We do not get automatic instrumentation for ASP.NET Core, HTTP clients or
  runtime libraries. Spans exist only where the broker calls
  `BrokerTracing.Source`, which is the traffic that matters for message flow.
- OTLP/gRPC and protobuf are not supported; collectors must accept OTLP/HTTP
  JSON, which the OpenTelemetry Collector does by default.
- JSON encoding is larger than protobuf. Batches are bounded and the exporter
  drops instead of applying back-pressure, so a slow collector cannot stall
  publishing.
- If a future requirement needs the full SDK, the seam is the exporter: keep the
  `ActivitySource` names and swap the transport behind a new ADR.

## Follow-up

1. Add database/client instrumentation only if the broker gains such calls.
2. Expose exporter drop counters through `/metrics`.
3. Revisit protobuf or gRPC if JSON volume becomes material.
