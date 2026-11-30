using System.Globalization;
using System.Text;
using NextMqtt.Broker.Diagnostics;
using NextMqtt.Broker.Integrations;

namespace NextMqtt.Server.Api;

/// <summary>Renders Prometheus text exposition format (version 0.0.4).</summary>
/// <remarks>只输出文本格式，不引入客户端库；指标名一旦发布就不要改，面板与告警都按名字匹配。</remarks>
public static class PrometheusFormatter
{
    /// <summary>Formats counters and gauges for <c>/metrics</c>.</summary>
    /// <remarks>每次请求现算；指标名是外部契约，改名会让面板与告警失效。</remarks>
    /// <param name="stats">Snapshot taken from the broker.</param>
    /// <param name="clusterNodes">Live cluster member count.</param>
    /// <param name="version">Build version exposed as a label.</param>
    /// <param name="plugins">Plugin lifecycle counters, or null when plugins are unavailable.</param>
    public static string Format(
        BrokerStats stats,
        int clusterNodes,
        string version,
        PluginMetricsSnapshot? plugins = null)
    {
        var builder = new StringBuilder(2048);

        Counter(builder, "nextmqtt_connections_opened_total", "MQTT connections accepted", stats.ConnectionsOpened);
        Counter(builder, "nextmqtt_connections_closed_total", "MQTT connections closed", stats.ConnectionsClosed);
        Counter(builder, "nextmqtt_connections_rejected_total", "MQTT connections rejected during CONNECT", stats.ConnectionsRejected);
        Counter(builder, "nextmqtt_authentication_failures_total", "Failed authentication attempts", stats.AuthFailures);
        Counter(builder, "nextmqtt_publishes_received_total", "PUBLISH packets received", stats.PublishesReceived);
        Counter(builder, "nextmqtt_publishes_sent_total", "PUBLISH packets delivered", stats.PublishesSent);
        Counter(builder, "nextmqtt_bytes_received_total", "MQTT bytes received", stats.BytesReceived);
        Counter(builder, "nextmqtt_bytes_sent_total", "MQTT bytes sent", stats.BytesSent);
        Counter(builder, "nextmqtt_messages_dropped_total", "Messages and forwarded copies dropped", stats.DroppedMessages);
        CounterFamily(builder, "nextmqtt_drops_total", "Messages dropped, by reason", "reason", stats.DroppedByReason);
        Counter(builder, "nextmqtt_retransmissions_total", "QoS retransmissions", stats.Retransmissions);
        Counter(builder, "nextmqtt_subscriptions_created_total", "Successful subscriptions", stats.SubscriptionsCreated);
        Counter(builder, "nextmqtt_sessions_expired_total", "Sessions removed after expiry", stats.SessionsExpired);
        Counter(builder, "nextmqtt_session_takeovers_total", "Sessions claimed from another node after reconnect", stats.SessionTakeovers);
        Counter(builder, "nextmqtt_session_replica_recoveries_total", "Sessions restored from a replica after the owner was gone", stats.SessionReplicaRecoveries);
        Counter(builder, "nextmqtt_session_replica_pushes_total", "Session replicas pushed to peers", stats.SessionReplicaPushes);
        Counter(builder, "nextmqtt_connections_rate_limited_total", "CONNECTs rejected by the connection rate limit", stats.ConnectionsRateLimited);
        Counter(builder, "nextmqtt_publishes_rate_limited_total", "PUBLISH packets dropped by a rate limit or topic quota", stats.PublishesRateLimited);
        Gauge(builder, "nextmqtt_clients_connected", "Clients currently connected", stats.ConnectedClients);
        Gauge(builder, "nextmqtt_sessions", "Sessions in the registry", stats.Sessions);
        Gauge(builder, "nextmqtt_subscriptions", "Active subscriptions", stats.Subscriptions);
        Gauge(builder, "nextmqtt_retained_messages", "Stored retained messages", stats.RetainedMessages);
        Gauge(builder, "nextmqtt_cluster_nodes", "Cluster members", clusterNodes);
        Gauge(builder, "nextmqtt_build_info", "Build information", 1, ("version", version));
        Histogram(builder, "nextmqtt_delivery_latency_seconds", "Time from accepting a PUBLISH to local delivery", stats.DeliveryLatency);
        Histogram(builder, "nextmqtt_authentication_latency_seconds", "Time spent authenticating one CONNECT", stats.AuthenticationLatency);

        if (plugins is not null)
        {
            CounterFamily(
                builder,
                "nextmqtt_plugin_initializations_total",
                "Plugin Initialize callbacks",
                "result",
                [
                    new("success", plugins.Initializations),
                    new("failure", plugins.InitializeFailures),
                ]);
            CounterFamily(
                builder,
                "nextmqtt_plugin_disposals_total",
                "Plugin Dispose callbacks",
                "result",
                [
                    new("success", plugins.Disposals),
                    new("failure", plugins.DisposeFailures),
                ]);
            Histogram(builder, "nextmqtt_plugin_initialize_seconds", "Plugin Initialize duration", plugins.InitializeLatency);
            Histogram(builder, "nextmqtt_plugin_dispose_seconds", "Plugin Dispose duration", plugins.DisposeLatency);
        }

        return builder.ToString();
    }

    /// <summary>Writes one counter family with a single HELP/TYPE header.</summary>
    /// <remarks>同一指标名只写一次 HELP，随后每个标签一组样本。</remarks>
    /// <param name="builder">Target buffer.</param>
    /// <param name="name">Metric name.</param>
    /// <param name="help">Single-line description.</param>
    /// <param name="label">Label name applied to every sample.</param>
    /// <param name="samples">Label value and count pairs.</param>
    private static void CounterFamily(
        StringBuilder builder,
        string name,
        string help,
        string label,
        IEnumerable<KeyValuePair<string, long>> samples)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" counter\n");

        foreach (var sample in samples)
        {
            builder.Append(name).Append('{').Append(label).Append("=\"")
                .Append(Escape(sample.Key)).Append("\"} ")
                .Append(sample.Value).Append('\n');
        }
    }

    /// <summary>Writes a cumulative histogram with finite buckets and +Inf.</summary>
    /// <remarks>桶边界与累计计数由 <see cref="LatencyHistogram"/> 快照给出，这里只做格式化。</remarks>
    /// <param name="builder">Target buffer.</param>
    /// <param name="name">Metric name without a unit suffix.</param>
    /// <param name="help">Single-line description.</param>
    /// <param name="snapshot">Histogram snapshot to render.</param>
    private static void Histogram(StringBuilder builder, string name, string help, LatencySnapshot snapshot)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" histogram\n");

        for (var i = 0; i < snapshot.BoundsSeconds.Length; i++)
        {
            builder.Append(name).Append("_bucket{le=\"")
                .Append(snapshot.BoundsSeconds[i].ToString("0.#####", CultureInfo.InvariantCulture))
                .Append("\"} ").Append(snapshot.Cumulative[i]).Append('\n');
        }

        builder.Append(name).Append("_bucket{le=\"+Inf\"} ")
            .Append(snapshot.Cumulative[^1]).Append('\n');
        builder.Append(name).Append("_sum ")
            .Append(snapshot.SumSeconds.ToString("0.######", CultureInfo.InvariantCulture)).Append('\n');
        builder.Append(name).Append("_count ").Append(snapshot.Count).Append('\n');
    }

    /// <summary>Writes a counter with its HELP and TYPE lines.</summary>
    private static void Counter(StringBuilder builder, string name, string help, long value)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" counter\n");
        builder.Append(name).Append(' ').Append(value).Append('\n');
    }

    /// <summary>Writes a gauge, optionally with label pairs.</summary>
    private static void Gauge(StringBuilder builder, string name, string help, long value, params (string Key, string Value)[] labels)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" gauge\n");
        builder.Append(name);

        if (labels.Length > 0)
        {
            builder.Append('{');
            for (var i = 0; i < labels.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append(labels[i].Key).Append("=\"").Append(Escape(labels[i].Value)).Append('"');
            }

            builder.Append('}');
        }

        builder.Append(' ').Append(value).Append('\n');
    }

    /// <summary>Escapes a label value the way the exposition format requires.</summary>
    private static string Escape(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
}
