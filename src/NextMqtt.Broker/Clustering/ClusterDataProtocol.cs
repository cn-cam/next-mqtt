using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace NextMqtt.Broker.Clustering;

/// <summary>Framing and authentication for the persistent peer data link.</summary>
/// <remarks>
/// 控制面继续走签名 HTTP；数据面用这条长连接传批次。握手用集群密钥做 HMAC，
/// 之后同一连接上的帧被视为已认证。帧格式为 4 字节魔数、版本、类型、4 字节长度。
/// </remarks>
internal static class ClusterDataProtocol
{
    /// <summary>Four-byte frame magic, "NMQD".</summary>
    public const int Magic = 0x4E4D5144;
    /// <summary>Wire version of the data link.</summary>
    public const byte Version = 1;
    /// <summary>Client hello frame.</summary>
    public const byte Hello = 1;
    /// <summary>Server hello answer frame.</summary>
    public const byte HelloAck = 2;
    /// <summary>One forwarded batch.</summary>
    public const byte Batch = 3;
    /// <summary>Largest accepted frame payload.</summary>
    public const int MaxFrameBytes = 8 * 1024 * 1024;
    /// <summary>Fixed header size: magic, version, type and payload length.</summary>
    public const int HeaderBytes = 10;

    /// <summary>Computes the hello signature over node id and timestamp.</summary>
    /// <remarks>时间戳参与签名，服务端据此拒绝五分钟之外的握手。</remarks>
    /// <param name="secret">Shared cluster secret.</param>
    /// <param name="nodeId">Connecting node id.</param>
    /// <param name="timestamp">Unix seconds.</param>
    /// <returns>Raw HMAC-SHA256 bytes.</returns>
    public static byte[] Sign(string secret, string nodeId, long timestamp)
        => HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes($"{nodeId}\n{timestamp}"));

    /// <summary>Verifies a hello frame against the shared secret and clock window.</summary>
    /// <remarks>签名比较使用固定时间算法，避免按字节泄露信息。</remarks>
    /// <param name="secret">Shared cluster secret.</param>
    /// <param name="hello">Hello received from the peer.</param>
    /// <param name="error">Why the hello was rejected, or null on success.</param>
    /// <returns><c>true</c> when the peer may use the link.</returns>
    public static bool Verify(string secret, ClusterDataHello hello, out string? error)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (Math.Abs(now - hello.Timestamp) > 300)
        {
            error = "timestamp outside the allowed skew";
            return false;
        }

        byte[] provided;

        try
        {
            provided = Convert.FromHexString(hello.Signature);
        }
        catch (FormatException)
        {
            error = "signature is not hex";
            return false;
        }

        var expected = Sign(secret, hello.NodeId, hello.Timestamp);

        if (provided.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(provided, expected))
        {
            error = "signature mismatch";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>Writes one framed message.</summary>
    /// <param name="stream">Connected stream.</param>
    /// <param name="type">Frame type.</param>
    /// <param name="payload">UTF-8 JSON or other payload bytes.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public static async Task WriteFrameAsync(
        Stream stream,
        byte type,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken)
    {
        var header = new byte[HeaderBytes];
        BinaryPrimitives.WriteInt32BigEndian(header, Magic);
        header[4] = Version;
        header[5] = type;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(6), payload.Length);

        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);

        if (payload.Length > 0)
        {
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one framed message, or null when the stream ended.</summary>
    /// <param name="stream">Connected stream.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Frame type and payload, or null on end of stream or invalid header.</returns>
    public static async Task<(byte Type, byte[] Payload)?> ReadFrameAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        var header = new byte[HeaderBytes];

        if (!await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (BinaryPrimitives.ReadInt32BigEndian(header) != Magic || header[4] != Version)
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(6));

        if (length < 0 || length > MaxFrameBytes)
        {
            return null;
        }

        var payload = new byte[length];

        if (!await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return (header[5], payload);
    }

    /// <summary>Fills the buffer or reports a clean end of stream.</summary>
    /// <param name="stream">Source stream.</param>
    /// <param name="buffer">Destination buffer.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    private static async Task<bool> ReadExactAsync(
        Stream stream,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        var offset = 0;

        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);

            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }
}

/// <summary>Hello sent by the connecting node.</summary>
/// <param name="NodeId">Node identifier.</param>
/// <param name="Timestamp">Unix seconds used in the signature.</param>
/// <param name="Signature">Hex HMAC-SHA256 of node id and timestamp.</param>
internal sealed record ClusterDataHello(string NodeId, long Timestamp, string Signature);

/// <summary>Answer to a data-link hello.</summary>
/// <param name="Accepted">Whether the link may be used.</param>
/// <param name="NodeId">Server node identifier.</param>
/// <param name="Reason">Rejection reason, or null on success.</param>
internal sealed record ClusterDataHelloAck(bool Accepted, string? NodeId, string? Reason);
