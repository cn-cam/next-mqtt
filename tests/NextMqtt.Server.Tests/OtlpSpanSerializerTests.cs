using System.Diagnostics;
using System.Text.Json;
using NextMqtt.Broker.Diagnostics;
using NextMqtt.Server.Diagnostics;

namespace NextMqtt.Server.Tests;

/// <summary>Checks the OTLP JSON shape the dependency-free exporter posts.</summary>
public sealed class OtlpSpanSerializerTests
{
    /// <summary>One span renders trace ids, kind, tags, status and nanosecond times.</summary>
    [Fact]
    public void Span_is_rendered_as_otlp_json()
    {
        var span = new SpanData(
            "0123456789abcdef0123456789abcdef",
            "0123456789abcdef",
            null,
            "mqtt.publish",
            2,
            1_700_000_000_000_000_000,
            1_700_000_000_010_000_000,
            [
                new KeyValuePair<string, object?>("mqtt.topic", "sensors/room"),
                new KeyValuePair<string, object?>("mqtt.qos", 1),
                new KeyValuePair<string, object?>("mqtt.retain", false),
            ],
            ActivityStatusCode.Error,
            "policy");

        var json = OtlpSpanSerializer.Serialize([span], "nextmqtt", BrokerTracing.SourceName, "1.2.3");
        using var document = JsonDocument.Parse(json);
        var resource = document.RootElement
            .GetProperty("resourceSpans")[0];

        var attributes = resource.GetProperty("resource").GetProperty("attributes");
        Assert.Contains(
            attributes.EnumerateArray(),
            item => item.GetProperty("key").GetString() == "service.name"
                && item.GetProperty("value").GetProperty("stringValue").GetString() == "nextmqtt");

        var scope = resource.GetProperty("scopeSpans")[0];
        Assert.Equal(BrokerTracing.SourceName, scope.GetProperty("scope").GetProperty("name").GetString());

        var rendered = scope.GetProperty("spans")[0];
        Assert.Equal("0123456789abcdef0123456789abcdef", rendered.GetProperty("traceId").GetString());
        Assert.Equal("0123456789abcdef", rendered.GetProperty("spanId").GetString());
        Assert.False(rendered.TryGetProperty("parentSpanId", out _));
        Assert.Equal("mqtt.publish", rendered.GetProperty("name").GetString());
        Assert.Equal(2, rendered.GetProperty("kind").GetInt32());
        Assert.Equal("1700000000000000000", rendered.GetProperty("startTimeUnixNano").GetString());
        Assert.Equal("1700000000010000000", rendered.GetProperty("endTimeUnixNano").GetString());
        Assert.Equal(2, rendered.GetProperty("status").GetProperty("code").GetInt32());
        Assert.Equal("policy", rendered.GetProperty("status").GetProperty("message").GetString());

        var tags = rendered.GetProperty("attributes").EnumerateArray().ToList();
        Assert.Contains(
            tags,
            item => item.GetProperty("key").GetString() == "mqtt.topic"
                && item.GetProperty("value").GetProperty("stringValue").GetString() == "sensors/room");
        Assert.Contains(
            tags,
            item => item.GetProperty("key").GetString() == "mqtt.qos"
                && item.GetProperty("value").GetProperty("intValue").GetString() == "1");
        Assert.Contains(
            tags,
            item => item.GetProperty("key").GetString() == "mqtt.retain"
                && item.GetProperty("value").GetProperty("boolValue").GetBoolean() == false);
    }

    /// <summary>An empty batch still emits a valid document.</summary>
    [Fact]
    public void Empty_batch_is_valid_json()
    {
        var json = OtlpSpanSerializer.Serialize([], "nextmqtt", BrokerTracing.SourceName, "1.2.3");
        using var document = JsonDocument.Parse(json);
        var spans = document.RootElement
            .GetProperty("resourceSpans")[0]
            .GetProperty("scopeSpans")[0]
            .GetProperty("spans");

        Assert.Equal(0, spans.GetArrayLength());
    }
}
