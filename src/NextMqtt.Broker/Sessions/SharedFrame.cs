using System.Buffers;
using System.Threading;
using NextMqtt.Core.Protocol;

namespace NextMqtt.Broker.Sessions;

/// <summary>One encoded MQTT frame that several connections can consume.</summary>
/// <remarks>
/// 引用计数保护底层租用数组：每个消费者在入队前增加引用，写完或丢弃后释放；
/// 最后一个引用释放时把数组还给 <see cref="ArrayPool{T}"/>。
/// </remarks>
public sealed class SharedFrame
{
    /// <summary>Backing array rented from the shared pool.</summary>
    private readonly byte[] _buffer;
    /// <summary>Number of valid bytes in <see cref="_buffer"/>.</summary>
    private readonly int _length;
    /// <summary>References currently held by producers and connections.</summary>
    private int _references;

    /// <summary>Creates a frame that already owns one reference.</summary>
    /// <param name="buffer">Rented buffer.</param>
    /// <param name="length">Valid byte count.</param>
    private SharedFrame(byte[] buffer, int length)
    {
        _buffer = buffer;
        _length = length;
        _references = 1;
    }

    /// <summary>Encoded frame bytes.</summary>
    /// <remarks>只读；调用方不得修改或越过 <see cref="Release"/> 保存。</remarks>
    public ReadOnlyMemory<byte> Memory => _buffer.AsMemory(0, _length);

    /// <summary>Encodes one PUBLISH for a protocol version.</summary>
    /// <remarks>只用于无属性的 QoS 0 投递；属性或包 ID 变化时不能共享。</remarks>
    /// <param name="publish">Publish to encode.</param>
    /// <param name="version">Target protocol level.</param>
    /// <returns>A frame owning one reference.</returns>
    public static SharedFrame Encode(PublishPacket publish, MqttProtocolVersion version)
    {
        var writer = new ArrayBufferWriter<byte>(256);
        MqttPacketWriter.Write(writer, publish, version);
        var buffer = ArrayPool<byte>.Shared.Rent(writer.WrittenCount);
        writer.WrittenSpan.CopyTo(buffer);
        return new SharedFrame(buffer, writer.WrittenCount);
    }

    /// <summary>Adds one reference before the frame is handed to a consumer.</summary>
    /// <remarks>每个入队的连接各持一份引用；未入队时不要调用。</remarks>
    public void AddRef() => Interlocked.Increment(ref _references);

    /// <summary>Drops one reference; the last one returns the buffer to the pool.</summary>
    /// <remarks>引用计数归零后不得再访问 <see cref="Memory"/>。</remarks>
    public void Release()
    {
        if (Interlocked.Decrement(ref _references) == 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
        }
    }
}

/// <summary>Per-publish cache of pre-encoded frames, one per version and retain flag.</summary>
/// <remarks>
/// 同一条发布最多编码四次（3.1.1/5.0 × retain 否/是），随后所有接收者共享；
/// 只用于 QoS 0 且没有 MQTT 5 属性的消息，避免包 ID 与属性差异。
/// </remarks>
internal sealed class FanoutFrames : IDisposable
{
    /// <summary>Topic shared by every recipient of this publish.</summary>
    private readonly string _topic;
    /// <summary>Payload shared by every recipient of this publish.</summary>
    private readonly byte[] _payload;
    /// <summary>3.1.1 frame without the retain flag.</summary>
    private SharedFrame? _v311Plain;
    /// <summary>3.1.1 frame with the retain flag.</summary>
    private SharedFrame? _v311Retain;
    /// <summary>5.0 frame without the retain flag.</summary>
    private SharedFrame? _v500Plain;
    /// <summary>5.0 frame with the retain flag.</summary>
    private SharedFrame? _v500Retain;

    /// <summary>Creates the cache for one publish.</summary>
    /// <param name="topic">Published topic.</param>
    /// <param name="payload">Published payload.</param>
    public FanoutFrames(string topic, byte[] payload)
    {
        _topic = topic;
        _payload = payload;
    }

    /// <summary>Returns the encoded frame for a protocol version and retain flag.</summary>
    /// <remarks>第一次调用时编码，之后的接收者直接复用同一份字节。</remarks>
    /// <param name="version">Target protocol level.</param>
    /// <param name="retain">Retain flag on the delivered PUBLISH.</param>
    /// <returns>A frame whose reference is owned by the cache.</returns>
    public SharedFrame Get(MqttProtocolVersion version, bool retain)
    {
        if (version == MqttProtocolVersion.V500)
        {
            if (retain)
            {
                return _v500Retain ??= Encode(MqttProtocolVersion.V500, retain: true);
            }

            return _v500Plain ??= Encode(MqttProtocolVersion.V500, retain: false);
        }

        if (retain)
        {
            return _v311Retain ??= Encode(MqttProtocolVersion.V311, retain: true);
        }

        return _v311Plain ??= Encode(MqttProtocolVersion.V311, retain: false);
    }

    /// <summary>Releases the references held by the cache.</summary>
    public void Dispose()
    {
        _v311Plain?.Release();
        _v311Retain?.Release();
        _v500Plain?.Release();
        _v500Retain?.Release();
        _v311Plain = null;
        _v311Retain = null;
        _v500Plain = null;
        _v500Retain = null;
    }

    /// <summary>Builds one frame with an empty property set.</summary>
    /// <param name="version">Target protocol level.</param>
    /// <param name="retain">Retain flag to encode.</param>
    /// <returns>The encoded frame.</returns>
    private SharedFrame Encode(MqttProtocolVersion version, bool retain)
    {
        var publish = new PublishPacket
        {
            Topic = _topic,
            Payload = _payload,
            QoS = MqttQoS.AtMostOnce,
            Retain = retain,
            Duplicate = false,
            Properties = new MqttProperties(),
        };

        return SharedFrame.Encode(publish, version);
    }
}
