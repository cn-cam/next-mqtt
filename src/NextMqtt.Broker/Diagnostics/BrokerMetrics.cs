using System.Collections.Concurrent;

namespace NextMqtt.Broker.Diagnostics;

/// <summary>Why a message or forwarded copy was discarded.</summary>
/// <remarks>标签值是稳定的 Prometheus 契约，改名会影响面板与告警。</remarks>
public enum DropReason
{
    /// <summary>Rejected by a rule, ACL, quota or missing subscriber.</summary>
    Policy,
    /// <summary>Bounded queue or channel was full.</summary>
    Backpressure,
    /// <summary>Message expiry elapsed before delivery.</summary>
    Expired,
    /// <summary>Rate limit or topic quota consumed the message.</summary>
    RateLimit,
    /// <summary>Cluster forwarding queue or batch failed.</summary>
    Cluster,
}

/// <summary>Maps drop reasons to their metric label.</summary>
/// <remarks>集中在一处，避免调用方各自拼字符串。</remarks>
public static class DropReasons
{
    /// <summary>Returns the stable lowercase label for a reason.</summary>
    /// <remarks>标签一旦发布就不要改，面板与告警按它聚合。</remarks>
    /// <param name="reason">Reason to format.</param>
    public static string Label(this DropReason reason) => reason switch
    {
        DropReason.Backpressure => "backpressure",
        DropReason.Expired => "expired",
        DropReason.RateLimit => "rate_limit",
        DropReason.Cluster => "cluster",
        _ => "policy",
    };
}

/// <summary>Fixed-bucket latency histogram without a metrics SDK dependency.</summary>
/// <remarks>桶边界是秒；Prometheus 渲染时再累加成 _bucket 序列。</remarks>
public sealed class LatencyHistogram
{
    /// <summary>Upper bounds of the finite buckets, in seconds.</summary>
    private static readonly double[] Bounds =
    [
        0.0001, 0.00025, 0.0005, 0.001, 0.0025, 0.005,
        0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1.0,
    ];

    /// <summary>Counts per finite bucket plus one overflow bucket.</summary>
    private readonly long[] _buckets = new long[Bounds.Length + 1];
    /// <summary>Total observations.</summary>
    private long _count;
    /// <summary>Sum of observations in ticks.</summary>
    private long _sumTicks;

    /// <summary>Records one observation.</summary>
    /// <remarks>桶按秒划分，超过最大边界的样本落入 +Inf 桶。</remarks>
    /// <param name="value">Observed duration.</param>
    public void Observe(TimeSpan value)
    {
        var seconds = value.TotalSeconds;
        var index = 0;

        while (index < Bounds.Length && seconds > Bounds[index])
        {
            index++;
        }

        Interlocked.Increment(ref _buckets[index]);
        Interlocked.Increment(ref _count);
        Interlocked.Add(ref _sumTicks, value.Ticks);
    }

    /// <summary>Takes a consistent snapshot, with cumulative bucket counts.</summary>
    /// <remarks>Prometheus 的 _bucket 是累计值，这里直接算好。</remarks>
    public LatencySnapshot Snapshot()
    {
        var cumulative = new long[Bounds.Length + 1];
        long running = 0;

        for (var i = 0; i < _buckets.Length; i++)
        {
            running += Interlocked.Read(ref _buckets[i]);
            cumulative[i] = running;
        }

        return new LatencySnapshot(
            (double[])Bounds.Clone(),
            cumulative,
            Interlocked.Read(ref _count),
            TimeSpan.FromTicks(Interlocked.Read(ref _sumTicks)).TotalSeconds);
    }
}

/// <summary>Immutable latency histogram for the statistics and metrics endpoints.</summary>
/// <remarks>累计计数已按桶累加，最后一项是 +Inf。</remarks>
/// <param name="BoundsSeconds">Finite upper bounds, ascending.</param>
/// <param name="Cumulative">Cumulative counts per bound plus the +Inf bucket.</param>
/// <param name="Count">Total observations.</param>
/// <param name="SumSeconds">Sum of all observations.</param>
public sealed record LatencySnapshot(
    double[] BoundsSeconds,
    long[] Cumulative,
    long Count,
    double SumSeconds);

/// <summary>Monotonic broker counters. Gauges are sampled from live state.</summary>
/// <remarks>所有计数使用 <see cref="Interlocked"/> 累加，读取时保证可见性。</remarks>
public sealed class BrokerMetrics
{
    /// <summary>Created with a counter that only ever grows.</summary>
    private long _connectionsOpened;
    /// <summary>Closed connections, paired with the opened counter.</summary>
    private long _connectionsClosed;
    /// <summary>CONNECT attempts refused before a session existed.</summary>
    private long _connectionsRejected;
    /// <summary>Credential rejections, a subset of the rejected counter.</summary>
    private long _authFailures;
    /// <summary>Inbound PUBLISH packets that entered routing.</summary>
    private long _publishesReceived;
    /// <summary>Outbound PUBLISH packets handed to connections.</summary>
    private long _publishesSent;
    /// <summary>Bytes read from sockets, fixed headers included.</summary>
    private long _bytesReceived;
    /// <summary>Bytes written to sockets, fixed headers included.</summary>
    private long _bytesSent;
    /// <summary>Messages discarded by policy, expiry or back-pressure.</summary>
    private long _droppedMessages;
    /// <summary>QoS retransmissions, scheduled or after reconnect.</summary>
    private long _retransmissions;
    /// <summary>Successful SUBSCRIBE operations since start.</summary>
    private long _subscriptionsCreated;
    /// <summary>Sessions removed because their expiry passed.</summary>
    private long _sessionsExpired;
    /// <summary>CONNECTs refused by the per-address limiter.</summary>
    private long _connectionsRateLimited;
    /// <summary>PUBLISH packets refused by a rate limit or topic quota.</summary>
    private long _publishesRateLimited;
    /// <summary>Drops per reason, indexed by <see cref="DropReason"/>.</summary>
    private readonly long[] _dropsByReason = new long[Enum.GetValues<DropReason>().Length];
    /// <summary>Session transfers completed by claiming from a peer.</summary>
    private long _sessionTakeovers;
    /// <summary>Session transfers served by a replica instead of the owner.</summary>
    private long _sessionReplicaRecoveries;
    /// <summary>Replica copies pushed to peers.</summary>
    private long _sessionReplicaPushes;
    /// <summary>Time from accepting a publish to local delivery.</summary>
    private readonly LatencyHistogram _deliveryLatency = new();
    /// <summary>Time spent authenticating CONNECT credentials.</summary>
    private readonly LatencyHistogram _authenticationLatency = new();

    /// <summary>Connections that completed CONNECT since start.</summary>
    /// <remarks>统计成功建连，被拒绝的不算。</remarks>
    public long ConnectionsOpened => Interlocked.Read(ref _connectionsOpened);

    /// <summary>Connections that ended for any reason since start.</summary>
    /// <remarks>与建连计数相减才是当前连接数。</remarks>
    public long ConnectionsClosed => Interlocked.Read(ref _connectionsClosed);

    /// <summary>CONNECT attempts rejected by authentication, limits or the rate limiter.</summary>
    /// <remarks>包含鉴权失败与限额，细分看下面两个计数。</remarks>
    public long ConnectionsRejected => Interlocked.Read(ref _connectionsRejected);

    /// <summary>Failed authentication attempts.</summary>
    /// <remarks>只统计凭据被拒，不包含报文格式错误。</remarks>
    public long AuthFailures => Interlocked.Read(ref _authFailures);

    /// <summary>PUBLISH packets accepted from clients.</summary>
    /// <remarks>只算通过限流与规则之后仍被接收的报文。</remarks>
    public long PublishesReceived => Interlocked.Read(ref _publishesReceived);

    /// <summary>PUBLISH packets delivered to client connections.</summary>
    /// <remarks>一个报文投给三个订阅者就计三次。</remarks>
    public long PublishesSent => Interlocked.Read(ref _publishesSent);

    /// <summary>Bytes read from client sockets, including fixed headers.</summary>
    /// <remarks>反映真实链路流量，不是载荷大小。</remarks>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>Bytes written to client sockets, including fixed headers.</summary>
    /// <remarks>压缩与主题别名会直接体现在这个数字上。</remarks>
    public long BytesSent => Interlocked.Read(ref _bytesSent);

    /// <summary>Messages discarded by queue limits, expiry or quotas.</summary>
    /// <remarks>所有没送到的消息的统一出口，排障先看它。</remarks>
    public long DroppedMessages => Interlocked.Read(ref _droppedMessages);

    /// <summary>QoS retransmissions performed by the inflight window.</summary>
    /// <remarks>持续增长说明有客户端迟迟不回 PUBACK。</remarks>
    public long Retransmissions => Interlocked.Read(ref _retransmissions);

    /// <summary>Successful subscriptions created since start.</summary>
    /// <remarks>重复订阅同一过滤器也算一次成功。</remarks>
    public long SubscriptionsCreated => Interlocked.Read(ref _subscriptionsCreated);

    /// <summary>Sessions removed after their expiry interval elapsed.</summary>
    /// <remarks>管理员手动清理不计入。</remarks>
    public long SessionsExpired => Interlocked.Read(ref _sessionsExpired);

    /// <summary>CONNECTs rejected by the per-address connection rate limit.</summary>
    /// <remarks>单独计数，便于区分攻击与重连风暴。</remarks>
    public long ConnectionsRateLimited => Interlocked.Read(ref _connectionsRateLimited);

    /// <summary>PUBLISH packets dropped by a per-client or per-topic rate limit.</summary>
    /// <remarks>客户端配额与主题配额都记在这里。</remarks>
    public long PublishesRateLimited => Interlocked.Read(ref _publishesRateLimited);

    /// <summary>Session transfers completed by claiming a session from a peer.</summary>
    /// <remarks>只统计真正从对端拿到会话的接管，不含本地重连。</remarks>
    public long SessionTakeovers => Interlocked.Read(ref _sessionTakeovers);

    /// <summary>Session transfers served from a replica after the owner was gone.</summary>
    /// <remarks>属主崩溃或不可达时用副本恢复的次数。</remarks>
    public long SessionReplicaRecoveries => Interlocked.Read(ref _sessionReplicaRecoveries);

    /// <summary>Replica copies pushed to peers since start.</summary>
    /// <remarks>每次推送成功计一，用于判断复制是否在推进。</remarks>
    public long SessionReplicaPushes => Interlocked.Read(ref _sessionReplicaPushes);

    /// <summary>Current drop counts keyed by stable reason label.</summary>
    /// <remarks>Prometheus 与统计接口共用同一套标签。</remarks>
    public IReadOnlyDictionary<string, long> DroppedByReason => DropReasonSnapshot();

    /// <summary>Time from accepting a publish to local delivery.</summary>
    /// <remarks>只覆盖本地匹配与投递，不含跨节点转发。</remarks>
    public LatencySnapshot DeliveryLatency => _deliveryLatency.Snapshot();

    /// <summary>Time spent authenticating CONNECT credentials.</summary>
    /// <remarks>增强认证与插件认证的耗时都算在内。</remarks>
    public LatencySnapshot AuthenticationLatency => _authenticationLatency.Snapshot();

    /// <summary>Records an accepted connection.</summary>
    /// <remarks>在 CONNACK 发出之后调用，与关闭计数配对。</remarks>
    public void ConnectionOpened() => Interlocked.Increment(ref _connectionsOpened);

    /// <summary>Records a closed connection.</summary>
    /// <remarks>每条连接只调用一次，由清理路径保证。</remarks>
    public void ConnectionClosed() => Interlocked.Increment(ref _connectionsClosed);

    /// <summary>Records a rejected CONNECT.</summary>
    /// <remarks>鉴权失败、限额与限流共用一个入口。</remarks>
    public void ConnectionRejected() => Interlocked.Increment(ref _connectionsRejected);

    /// <summary>Records a failed authentication attempt.</summary>
    /// <remarks>后台按 IP 排序找爆破来源时用。</remarks>
    public void AuthenticationFailed() => Interlocked.Increment(ref _authFailures);

    /// <summary>Records one inbound PUBLISH.</summary>
    /// <remarks>接收侧计数，在规则丢弃之前就加。</remarks>
    public void PublishReceived() => Interlocked.Increment(ref _publishesReceived);

    /// <summary>Records one outbound PUBLISH.</summary>
    /// <remarks>按订阅者计，不做去重。</remarks>
    public void PublishSent() => Interlocked.Increment(ref _publishesSent);

    /// <summary>Adds bytes read from a client.</summary>
    /// <remarks>读取循环每读一块就累加，不采样。</remarks>
    /// <param name="count">Byte count for one read.</param>
    public void AddBytesReceived(long count) => Interlocked.Add(ref _bytesReceived, count);

    /// <summary>Adds bytes written to a client.</summary>
    /// <remarks>写循环里累加，重传的报文也算。</remarks>
    /// <param name="count">Byte count for one write.</param>
    public void AddBytesSent(long count) => Interlocked.Add(ref _bytesSent, count);

    /// <summary>Records a message dropped by policy or back-pressure.</summary>
    /// <remarks>这里指规则、过期与队列溢出，限流丢弃另计。</remarks>
    public void MessageDropped() => MessageDropped(DropReason.Policy);

    /// <summary>Records one message dropped for a specific reason.</summary>
    /// <remarks>总量与按原因计数一起增长，方便 Prometheus 按 reason 聚合。</remarks>
    /// <param name="reason">Why the message was discarded.</param>
    public void MessageDropped(DropReason reason) => MessageDropped(reason, 1);

    /// <summary>Records several messages dropped for the same reason.</summary>
    /// <remarks>集群批次失败时按条数累加，避免逐条调用。</remarks>
    /// <param name="reason">Why the messages were discarded.</param>
    /// <param name="count">Number of messages dropped.</param>
    public void MessageDropped(DropReason reason, int count)
    {
        if (count <= 0)
        {
            return;
        }

        Interlocked.Add(ref _droppedMessages, count);
        Interlocked.Add(ref _dropsByReason[(int)reason], count);
    }

    /// <summary>Records a session transferred from another node after a claim.</summary>
    /// <remarks>仅在接管成功返回后调用。</remarks>
    public void SessionTakenOver() => Interlocked.Increment(ref _sessionTakeovers);

    /// <summary>Records a session recovered from a replica because the owner was gone.</summary>
    /// <remarks>与接管分开计数，便于区分故障恢复与正常迁移。</remarks>
    public void SessionReplicaRecovered() => Interlocked.Increment(ref _sessionReplicaRecoveries);

    /// <summary>Records one replica copy pushed to a peer.</summary>
    /// <remarks>失败不计数，只统计成功送达对端的副本。</remarks>
    public void SessionReplicaPushed() => Interlocked.Increment(ref _sessionReplicaPushes);

    /// <summary>Records the time from accepting a publish to local delivery.</summary>
    /// <remarks>按秒记录，桶边界见 <see cref="LatencyHistogram"/>。</remarks>
    /// <param name="elapsed">Observed duration.</param>
    public void ObserveDeliveryLatency(TimeSpan elapsed) => _deliveryLatency.Observe(elapsed);

    /// <summary>Records the time spent authenticating one CONNECT.</summary>
    /// <remarks>一次 CONNECT 只记录一次，失败也计入。</remarks>
    /// <param name="elapsed">Observed duration.</param>
    public void ObserveAuthenticationLatency(TimeSpan elapsed) => _authenticationLatency.Observe(elapsed);

    /// <summary>Records one QoS retransmission.</summary>
    /// <remarks>定时重发与重连补发都会调用。</remarks>
    public void Retransmitted() => Interlocked.Increment(ref _retransmissions);

    /// <summary>Records one successful subscription.</summary>
    /// <remarks>共享订阅同样算一次。</remarks>
    public void SubscriptionCreated() => Interlocked.Increment(ref _subscriptionsCreated);

    /// <summary>Records one expired session.</summary>
    /// <remarks>只统计超过过期时间被清掉的会话。</remarks>
    public void SessionExpired() => Interlocked.Increment(ref _sessionsExpired);

    /// <summary>Records a CONNECT rejected by the connection rate limit.</summary>
    /// <remarks>与鉴权失败分开，避免误判成密码错误。</remarks>
    public void ConnectionRateLimited() => Interlocked.Increment(ref _connectionsRateLimited);

    /// <summary>Records a PUBLISH dropped by a rate limit or topic quota.</summary>
    /// <remarks>丢弃前必须先记接收，否则监控会读到只有丢弃的中间状态。</remarks>
    public void PublishRateLimited() => Interlocked.Increment(ref _publishesRateLimited);

    /// <summary>Builds an immutable statistics snapshot for the API and metrics.</summary>
    /// <remarks>一次性取全部计数，避免接口内多次读取前后不一致。</remarks>
    /// <param name="connectedClients">Connections currently online.</param>
    /// <param name="sessions">Sessions in the registry, online and offline.</param>
    /// <param name="subscriptions">Subscription entries.</param>
    /// <param name="retainedMessages">Retained messages stored.</param>
    /// <param name="messagesPerSecond">Publish rate for the last 60 seconds.</param>
    /// <returns>Snapshot that no longer changes.</returns>
    public BrokerStats Snapshot(
        int connectedClients,
        int sessions,
        int subscriptions,
        int retainedMessages,
        IReadOnlyList<long> messagesPerSecond)
    {
        return new BrokerStats(
            ConnectionsOpened,
            ConnectionsClosed,
            ConnectionsRejected,
            AuthFailures,
            PublishesReceived,
            PublishesSent,
            BytesReceived,
            BytesSent,
            DroppedMessages,
            Retransmissions,
            SubscriptionsCreated,
            SessionsExpired,
            ConnectionsRateLimited,
            PublishesRateLimited,
            connectedClients,
            sessions,
            subscriptions,
            retainedMessages,
            messagesPerSecond.ToArray(),
            SessionTakeovers,
            SessionReplicaRecoveries,
            SessionReplicaPushes,
            DropReasonSnapshot(),
            _deliveryLatency.Snapshot(),
            _authenticationLatency.Snapshot(),
            DateTimeOffset.UtcNow);
    }

    /// <summary>Copies the per-reason drop counters into a stable-label dictionary.</summary>
    /// <remarks>没有发生的原因为 0，Prometheus 也能看到完整序列。</remarks>
    private IReadOnlyDictionary<string, long> DropReasonSnapshot()
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var reason in Enum.GetValues<DropReason>())
        {
            result[reason.Label()] = Interlocked.Read(ref _dropsByReason[(int)reason]);
        }

        return result;
    }
}

/// <summary>Counters and gauges reported by the statistics endpoint.</summary>
/// <remarks>JSON 契约，字段名改动会影响面板与外部采集。</remarks>
/// <param name="ConnectionsOpened">Connections that completed CONNECT.</param>
/// <param name="ConnectionsClosed">Connections that ended.</param>
/// <param name="ConnectionsRejected">CONNECT attempts rejected.</param>
/// <param name="AuthFailures">Failed authentication attempts.</param>
/// <param name="PublishesReceived">PUBLISH packets accepted.</param>
/// <param name="PublishesSent">PUBLISH packets delivered.</param>
/// <param name="BytesReceived">Bytes read from clients.</param>
/// <param name="BytesSent">Bytes written to clients.</param>
/// <param name="DroppedMessages">Messages and forwarded copies dropped.</param>
/// <param name="Retransmissions">QoS retransmissions.</param>
/// <param name="SubscriptionsCreated">Successful subscriptions.</param>
/// <param name="SessionsExpired">Sessions removed after expiry.</param>
/// <param name="ConnectionsRateLimited">CONNECTs rejected by the rate limiter.</param>
/// <param name="PublishesRateLimited">PUBLISH packets dropped by a quota.</param>
/// <param name="ConnectedClients">Connections currently online.</param>
/// <param name="Sessions">Sessions in the registry.</param>
/// <param name="Subscriptions">Subscription entries.</param>
/// <param name="RetainedMessages">Retained messages stored.</param>
/// <param name="MessagesPerSecond">Publish rate for the last 60 seconds.</param>
/// <param name="SessionTakeovers">Sessions claimed from a peer after reconnect.</param>
/// <param name="SessionReplicaRecoveries">Sessions restored from a replica after the owner was gone.</param>
/// <param name="SessionReplicaPushes">Replica copies pushed to peers.</param>
/// <param name="DroppedByReason">Drop counts keyed by stable reason label.</param>
/// <param name="DeliveryLatency">Time from accepting a publish to local delivery.</param>
/// <param name="AuthenticationLatency">Time spent authenticating CONNECT credentials.</param>
/// <param name="CollectedAt">UTC timestamp of the snapshot.</param>
public sealed record BrokerStats(
    long ConnectionsOpened,
    long ConnectionsClosed,
    long ConnectionsRejected,
    long AuthFailures,
    long PublishesReceived,
    long PublishesSent,
    long BytesReceived,
    long BytesSent,
    long DroppedMessages,
    long Retransmissions,
    long SubscriptionsCreated,
    long SessionsExpired,
    long ConnectionsRateLimited,
    long PublishesRateLimited,
    int ConnectedClients,
    int Sessions,
    int Subscriptions,
    int RetainedMessages,
    long[] MessagesPerSecond,
    long SessionTakeovers,
    long SessionReplicaRecoveries,
    long SessionReplicaPushes,
    IReadOnlyDictionary<string, long> DroppedByReason,
    LatencySnapshot DeliveryLatency,
    LatencySnapshot AuthenticationLatency,
    DateTimeOffset CollectedAt);

/// <summary>One row of the clients table.</summary>
/// <remarks>在线与离线会话共用这一行结构，靠 connected 区分。</remarks>
/// <param name="ClientId">Client identifier.</param>
/// <param name="Username">Authenticated username, when credentials were used.</param>
/// <param name="ProtocolVersion">MQTT 3.1.1 or 5.0.</param>
/// <param name="Connected">True while a connection is attached.</param>
/// <param name="RemoteAddress">Peer address of the current connection.</param>
/// <param name="ConnectedAt">When the current connection was established.</param>
/// <param name="LastSeen">Timestamp of the last packet received.</param>
/// <param name="SessionExpiryInterval">Session expiry in seconds.</param>
/// <param name="Subscriptions">Number of subscriptions for this client.</param>
/// <param name="InflightMessages">Unacknowledged outbound messages.</param>
/// <param name="QueuedMessages">Messages waiting in the offline queue.</param>
/// <param name="IsSuperuser">True when ACL checks are bypassed.</param>
public sealed record ClientSnapshot(
    string ClientId,
    string? Username,
    string ProtocolVersion,
    bool Connected,
    string? RemoteAddress,
    DateTimeOffset ConnectedAt,
    DateTimeOffset LastSeen,
    uint SessionExpiryInterval,
    int Subscriptions,
    int InflightMessages,
    int QueuedMessages,
    bool IsSuperuser);

/// <summary>One row of the subscriptions table.</summary>
/// <remarks>共享订阅带组名，普通订阅该字段为空。</remarks>
/// <param name="ClientId">Subscriber client identifier.</param>
/// <param name="Filter">Filter as originally supplied.</param>
/// <param name="SharedGroup">Shared subscription group, or null.</param>
/// <param name="QoS">Maximum QoS granted to the subscription.</param>
/// <param name="NoLocal">True when the client's own messages are suppressed.</param>
/// <param name="RetainAsPublished">True when the retain flag is preserved.</param>
/// <param name="RetainHandling">MQTT 5 retain handling option.</param>
/// <param name="Identifier">Subscription identifier, or null.</param>
public sealed record SubscriptionSnapshot(
    string ClientId,
    string Filter,
    string? SharedGroup,
    string QoS,
    bool NoLocal,
    bool RetainAsPublished,
    string RetainHandling,
    int? Identifier);

/// <summary>One row of the retained messages table.</summary>
/// <remarks>只列未过期的，过期但未清扫的不显示。</remarks>
/// <param name="Topic">Topic the message is stored under.</param>
/// <param name="PayloadBytes">Payload size in bytes.</param>
/// <param name="QoS">QoS stored with the message.</param>
/// <param name="StoredAt">When the message was retained.</param>
/// <param name="ExpiresAt">Expiry timestamp, or null when it does not expire.</param>
public sealed record RetainedSnapshot(
    string Topic,
    int PayloadBytes,
    string QoS,
    DateTimeOffset StoredAt,
    DateTimeOffset? ExpiresAt);

/// <summary>One row of the cluster table.</summary>
/// <remarks>成员信息来自心跳，最多比真实状态晚一个周期。</remarks>
/// <param name="NodeId">Identifier advertised by the node.</param>
/// <param name="Address">Base URL used for heartbeats and forwarding.</param>
/// <param name="Status">alive, suspect or dead.</param>
/// <param name="LastSeen">Last successful heartbeat.</param>
/// <param name="IsSelf">True for the local node.</param>
public sealed record ClusterNodeSnapshot(
    string NodeId,
    string Address,
    string Status,
    DateTimeOffset LastSeen,
    bool IsSelf);

/// <summary>Cluster membership as seen by one node.</summary>
/// <remarks>各节点视角可能略有差异，属正常现象。</remarks>
/// <param name="NodeId">Local node identifier.</param>
/// <param name="Status">standalone, clustered or singleton.</param>
/// <param name="Nodes">Membership table.</param>
public sealed record ClusterSnapshot(
    string NodeId,
    string Status,
    IReadOnlyList<ClusterNodeSnapshot> Nodes);

/// <summary>Fixed-window rate tracker used by the dashboard sparkline.</summary>
/// <remarks>一秒一格，够用且开销极低。</remarks>
public sealed class RateTracker
{
    /// <summary>Number of one-second samples kept for the chart.</summary>
    private readonly int _capacity;
    /// <summary>Completed seconds, oldest first.</summary>
    private readonly ConcurrentQueue<(long Second, long Count)> _samples = new();
    /// <summary>Guards the current bucket and sample eviction.</summary>
    private readonly object _gate = new();
    /// <summary>Unix second currently being accumulated.</summary>
    private long _currentSecond;
    /// <summary>Events seen in the current second.</summary>
    private long _currentCount;

    /// <summary>Creates a tracker that keeps the last N one-second samples.</summary>
    /// <remarks>窗口越长内存越大，默认值够画一分钟曲线。</remarks>
    /// <param name="capacitySeconds">Window length in seconds; 60 by default.</param>
    public RateTracker(int capacitySeconds = 60)
    {
        _capacity = capacitySeconds;
    }

    /// <summary>Counts one event in the current second.</summary>
    /// <remarks>跨秒时先清掉旧样本再累加。</remarks>
    public void Increment()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        lock (_gate)
        {
            if (now != _currentSecond)
            {
                if (_currentSecond != 0)
                {
                    _samples.Enqueue((_currentSecond, _currentCount));
                }

                _currentSecond = now;
                _currentCount = 0;
            }

            _currentCount++;
            Trim(now);
        }
    }

    /// <summary>Returns the samples, oldest first, padded with zeros.</summary>
    /// <remarks>补零是为了让前端按固定长度直接画图。</remarks>
    /// <returns>Array of length <c>capacitySeconds</c>.</returns>
    public long[] Snapshot()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var values = new long[_capacity];

        lock (_gate)
        {
            Trim(now);

            foreach (var (second, count) in _samples)
            {
                var index = _capacity - 1 - (int)(now - second);
                if (index >= 0 && index < _capacity)
                {
                    values[index] = count;
                }
            }

            if (_currentSecond == now)
            {
                values[^1] = _currentCount;
            }
        }

        return values;
    }

    /// <summary>Drops samples that fell out of the window; caller holds the lock.</summary>
    /// <remarks>只在 Add 里调用，不需要额外的定时器。</remarks>
    /// <param name="now">Current Unix second.</param>
    private void Trim(long now)
    {
        while (_samples.TryPeek(out var sample) && now - sample.Second >= _capacity)
        {
            _samples.TryDequeue(out _);
        }
    }
}
