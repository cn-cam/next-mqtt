using NextMqtt.Broker.Diagnostics;
using NextMqtt.Broker.Integrations;
using NextMqtt.Server.Api;

namespace NextMqtt.Server.Tests;

/// <summary>Verifies drop accounting, latency buckets and Prometheus rendering.</summary>
public sealed class MetricsExpositionTests
{
    /// <summary>Each drop reason keeps its own counter and feeds the total.</summary>
    [Fact]
    public void DropsAreCountedPerReason()
    {
        var metrics = new BrokerMetrics();

        metrics.MessageDropped(DropReason.RateLimit);
        metrics.MessageDropped(DropReason.Cluster, 3);
        metrics.MessageDropped();

        var stats = metrics.Snapshot(0, 0, 0, 0, Array.Empty<long>());

        Assert.Equal(5, stats.DroppedMessages);
        Assert.Equal(1, stats.DroppedByReason["rate_limit"]);
        Assert.Equal(3, stats.DroppedByReason["cluster"]);
        Assert.Equal(1, stats.DroppedByReason["policy"]);
        Assert.Equal(0, stats.DroppedByReason["expired"]);
    }

    /// <summary>Buckets are cumulative and the overflow bucket catches slow samples.</summary>
    [Fact]
    public void HistogramCountsBucketsAndOverflow()
    {
        var histogram = new LatencyHistogram();

        histogram.Observe(TimeSpan.FromMilliseconds(0.5));
        histogram.Observe(TimeSpan.FromSeconds(2));

        var snapshot = histogram.Snapshot();
        var oneMillisecond = Array.IndexOf(snapshot.BoundsSeconds, 0.001);

        Assert.Equal(2, snapshot.Count);
        Assert.Equal(1, snapshot.Cumulative[oneMillisecond]);
        Assert.Equal(2, snapshot.Cumulative[^1]);
        Assert.True(snapshot.SumSeconds >= 2.0);
    }

    /// <summary>The exposition carries drop reasons, session counters and histograms.</summary>
    [Fact]
    public void ExpositionIncludesDropReasonsAndLatency()
    {
        var metrics = new BrokerMetrics();

        metrics.MessageDropped(DropReason.Backpressure, 2);
        metrics.ObserveDeliveryLatency(TimeSpan.FromMilliseconds(1));
        metrics.SessionTakenOver();

        var stats = metrics.Snapshot(1, 2, 3, 4, Array.Empty<long>());
        var text = PrometheusFormatter.Format(stats, 3, "9.9.9");

        Assert.Contains("nextmqtt_drops_total{reason=\"backpressure\"} 2", text);
        Assert.Contains("nextmqtt_drops_total{reason=\"policy\"} 0", text);
        Assert.Contains("nextmqtt_session_takeovers_total 1", text);
        Assert.Contains("nextmqtt_delivery_latency_seconds_bucket{le=\"0.001\"} 1", text);
        Assert.Contains("nextmqtt_delivery_latency_seconds_bucket{le=\"+Inf\"} 1", text);
        Assert.Contains("nextmqtt_delivery_latency_seconds_count 1", text);
        Assert.Contains("nextmqtt_authentication_latency_seconds_count 0", text);
    }

    /// <summary>Plugin lifecycle counters and histograms appear only when supplied.</summary>
    [Fact]
    public void ExpositionIncludesPluginLifecycleMetrics()
    {
        var metrics = new BrokerMetrics();
        var stats = metrics.Snapshot(0, 0, 0, 0, Array.Empty<long>());
        var plugins = new PluginMetrics();

        plugins.Initialized(TimeSpan.FromMilliseconds(2));
        plugins.InitializeFailed(TimeSpan.FromMilliseconds(3));
        plugins.Disposed(TimeSpan.FromMilliseconds(1));

        var text = PrometheusFormatter.Format(stats, 1, "9.9.9", plugins.Snapshot());

        Assert.Contains("nextmqtt_plugin_initializations_total{result=\"success\"} 1", text);
        Assert.Contains("nextmqtt_plugin_initializations_total{result=\"failure\"} 1", text);
        Assert.Contains("nextmqtt_plugin_disposals_total{result=\"success\"} 1", text);
        Assert.Contains("nextmqtt_plugin_disposals_total{result=\"failure\"} 0", text);
        Assert.Contains("nextmqtt_plugin_initialize_seconds_count 2", text);
        Assert.Contains("nextmqtt_plugin_dispose_seconds_count 1", text);
    }
}
