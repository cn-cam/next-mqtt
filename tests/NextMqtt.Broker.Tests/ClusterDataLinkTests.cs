using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NextMqtt.Broker.Clustering;
using NextMqtt.Broker.Options;
using NextMqtt.Broker.Subscriptions;
using NextMqtt.Core.Protocol;
using NextMqtt.Core.Topics;

namespace NextMqtt.Broker.Tests;

public class ClusterDataLinkTests
{
    private const string Secret = "cluster-data-link-secret-123456";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(5),
    };

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static ClusterOptions Options(string nodeId, int dataPort, string secret)
        => new()
        {
            Enabled = true,
            NodeId = nodeId,
            AdvertiseUrl = "http://127.0.0.1",
            Secret = secret,
            HeartbeatSeconds = 60,
            NodeTimeoutSeconds = 10,
            DataPort = dataPort,
            PublishBatchSize = 16,
            PublishQueueCapacity = 256,
        };

    private static async Task<(ClusterRouter A, ClusterRouter B, MqttBroker BrokerA, FakeConnection Sub)> StartAsync(
        int portA,
        int portB,
        string secretA = Secret,
        string secretB = Secret)
    {
        var a = new ClusterRouter(
            Options("node-a", portA, secretA),
            NullLogger<ClusterRouter>.Instance,
            Http);
        var b = new ClusterRouter(
            Options("node-b", portB, secretB),
            NullLogger<ClusterRouter>.Instance,
            Http);

        var brokerA = TestBroker.Create(cluster: a);
        var brokerB = TestBroker.Create(cluster: b);

        a.AttachBroker(brokerA);
        b.AttachBroker(brokerB);

        await a.StartAsync();
        await b.StartAsync();

        var (_, _, sub) = await TestBroker.ConnectAsync("sub", broker: brokerB);

        brokerB.Subscriptions.AddOrReplace(new Subscription
        {
            ClientId = "sub",
            Filter = TopicFilter.Parse("fwd/#"),
            Options = new MqttSubscriptionOptions(MqttQoS.AtMostOnce),
        });

        await a.ProcessHeartbeatAsync(new ClusterHeartbeatRequest(
            "node-b",
            "http://127.0.0.1",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["fwd/#"],
            portB));

        return (a, b, brokerA, sub);
    }

    [Fact]
    public async Task Tcp_data_link_delivers_forwarded_publishes_in_order()
    {
        var (a, b, brokerA, sub) = await StartAsync(FreePort(), FreePort());

        try
        {
            for (var i = 0; i < 50; i++)
            {
                await brokerA.RouteAsync(
                    new PublishPacket
                    {
                        Topic = "fwd/1",
                        Payload = Encoding.UTF8.GetBytes($"m{i}"),
                        QoS = MqttQoS.AtMostOnce,
                    },
                    sourceClientId: "publisher");
            }

            for (var i = 0; i < 200 && (sub.Publishes().Count < 50 || a.PublishesSent < 50); i++)
            {
                await Task.Delay(20);
            }

            var delivered = sub.Publishes();
            Assert.Equal(50, delivered.Count);
            Assert.Equal(
                Enumerable.Range(0, 50).Select(index => $"m{index}"),
                delivered.Select(publish => Encoding.UTF8.GetString(publish.Payload)));
            Assert.Equal(0, a.PublishesDropped);
        }
        finally
        {
            await a.StopAsync();
            await b.StopAsync();
        }
    }

    [Fact]
    public async Task Tcp_data_link_rejects_a_mismatched_secret()
    {
        var (a, b, brokerA, sub) = await StartAsync(
            FreePort(),
            FreePort(),
            secretA: "wrong-secret-1234567890");

        try
        {
            for (var i = 0; i < 10; i++)
            {
                await brokerA.RouteAsync(
                    new PublishPacket
                    {
                        Topic = "fwd/1",
                        Payload = Encoding.UTF8.GetBytes($"m{i}"),
                        QoS = MqttQoS.AtMostOnce,
                    },
                    sourceClientId: "publisher");
            }

            for (var i = 0; i < 150 && a.PublishesDropped == 0; i++)
            {
                await Task.Delay(20);
            }

            Assert.True(a.PublishesDropped > 0);
            Assert.Empty(sub.Publishes());
        }
        finally
        {
            await a.StopAsync();
            await b.StopAsync();
        }
    }
}
