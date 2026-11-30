using System.Diagnostics;
using NextMqtt.Broker.Diagnostics;
using NextMqtt.Core.Protocol;

namespace NextMqtt.Broker.Tests;

/// <summary>Checks that broker operations emit spans on the shared source.</summary>
public sealed class TracingTests
{
    /// <summary>Publishing creates a server span with topic, QoS and delivery child.</summary>
    [Fact]
    public async Task Publish_emits_a_span_with_tags()
    {
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == BrokerTracing.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (stopped)
                {
                    stopped.Add(activity);
                }
            },
        };

        ActivitySource.AddActivityListener(listener);

        var broker = TestBroker.Create();

        try
        {
            await broker.PublishAsync("trace/topic", "payload"u8.ToArray(), MqttQoS.AtLeastOnce);
        }
        finally
        {
            await broker.DisposeAsync();
        }

        Activity publish;

        lock (stopped)
        {
            publish = Assert.Single(stopped, activity =>
                activity.OperationName == "mqtt.publish"
                && (string?)activity.GetTagItem("mqtt.topic") == "trace/topic");
        }

        Assert.Equal(1, publish.GetTagItem("mqtt.qos"));
        Assert.Equal(false, publish.GetTagItem("mqtt.retain"));
        Assert.True(publish.Recorded);
    }

    /// <summary>CONNECT creates a span tagged with the resolved client id.</summary>
    [Fact]
    public async Task Connect_emits_a_span_with_the_client_id()
    {
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == BrokerTracing.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (stopped)
                {
                    stopped.Add(activity);
                }
            },
        };

        ActivitySource.AddActivityListener(listener);

        var broker = TestBroker.Create();

        try
        {
            var (connection, _, _) = await TestBroker.ConnectAsync("trace-client", broker: broker);
            await connection.DisposeAsync();
        }
        finally
        {
            await broker.DisposeAsync();
        }

        lock (stopped)
        {
            Assert.Contains(
                stopped,
                activity => activity.OperationName == "mqtt.connect"
                    && (string?)activity.GetTagItem("mqtt.client_id") == "trace-client");
        }
    }
}
