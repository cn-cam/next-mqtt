using System.Text;
using NextMqtt.Broker.Subscriptions;
using NextMqtt.Core.Protocol;
using NextMqtt.Core.Topics;

namespace NextMqtt.Broker.Tests;

public class SharedDeliveryTests
{
    private static Subscription Subscribe(string clientId, string filter, MqttQoS qos = MqttQoS.AtMostOnce)
        => new()
        {
            ClientId = clientId,
            Filter = TopicFilter.Parse(filter),
            Options = new MqttSubscriptionOptions(qos),
        };

    private static PublishPacket Publish(string payload = "payload", MqttQoS qos = MqttQoS.AtMostOnce)
        => new()
        {
            Topic = "shared/topic",
            Payload = Encoding.UTF8.GetBytes(payload),
            QoS = qos,
        };

    [Fact]
    public async Task Qos0_fanout_sends_one_shared_frame_per_connection()
    {
        var (broker, _, first) = await TestBroker.ConnectAsync("s1");
        var (_, _, second) = await TestBroker.ConnectAsync("s2", broker: broker);
        first.SupportsSharedFrames = true;
        second.SupportsSharedFrames = true;
        broker.Subscriptions.AddOrReplace(Subscribe("s1", "shared/#"));
        broker.Subscriptions.AddOrReplace(Subscribe("s2", "shared/#"));

        await broker.RouteAsync(Publish(), sourceClientId: "publisher");

        Assert.Empty(first.Publishes());
        Assert.Empty(second.Publishes());

        var frame = Assert.Single(first.SharedFrames);
        var text = Encoding.UTF8.GetString(frame);
        Assert.Contains("shared/topic", text);
        Assert.Contains("payload", text);
        Assert.Single(second.SharedFrames);
    }

    [Fact]
    public async Task Qos0_fanout_encodes_once_per_protocol_version()
    {
        var (broker, _, v500) = await TestBroker.ConnectAsync("v5");
        var (_, _, v311) = await TestBroker.ConnectAsync("v3", MqttProtocolVersion.V311, broker: broker);
        v500.SupportsSharedFrames = true;
        v311.SupportsSharedFrames = true;
        broker.Subscriptions.AddOrReplace(Subscribe("v5", "shared/#"));
        broker.Subscriptions.AddOrReplace(Subscribe("v3", "shared/#"));

        await broker.RouteAsync(Publish(), sourceClientId: "publisher");

        var five = Assert.Single(v500.SharedFrames);
        var three = Assert.Single(v311.SharedFrames);

        // MQTT 5 adds an empty property-length byte that 3.1.1 does not encode.
        Assert.Equal(five.Length - 1, three.Length);
    }

    [Fact]
    public async Task Properties_fall_back_to_packet_delivery()
    {
        var (broker, _, connection) = await TestBroker.ConnectAsync("s1");
        connection.SupportsSharedFrames = true;
        broker.Subscriptions.AddOrReplace(Subscribe("s1", "shared/#"));

        var publish = Publish();
        publish.Properties.AddUserProperty("source", "test");

        await broker.RouteAsync(publish, sourceClientId: "publisher");

        Assert.Empty(connection.SharedFrames);
        Assert.Single(connection.Publishes());
    }

    [Fact]
    public async Task Qos1_delivery_is_never_shared()
    {
        var (broker, _, connection) = await TestBroker.ConnectAsync("s1");
        connection.SupportsSharedFrames = true;
        broker.Subscriptions.AddOrReplace(Subscribe("s1", "shared/#", MqttQoS.AtLeastOnce));

        await broker.RouteAsync(Publish(qos: MqttQoS.AtLeastOnce), sourceClientId: "publisher");

        Assert.Empty(connection.SharedFrames);
        Assert.Single(connection.Publishes());
    }

    [Fact]
    public async Task Alias_capable_connections_use_normal_delivery()
    {
        var (broker, _, connection) = await TestBroker.ConnectAsync("s1");
        broker.Subscriptions.AddOrReplace(Subscribe("s1", "shared/#"));

        await broker.RouteAsync(Publish(), sourceClientId: "publisher");

        Assert.Empty(connection.SharedFrames);
        Assert.Single(connection.Publishes());
    }
}
