using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using NextMqtt.Broker.Diagnostics;
using NextMqtt.Broker.Messaging;
using NextMqtt.Broker.Options;
using NextMqtt.Broker.Security;
using NextMqtt.Broker.Storage;
using NextMqtt.Core.Protocol;
using NextMqtt.Core.Topics;

namespace NextMqtt.Broker.Clustering;

/// <summary>
/// Gossip membership plus signed HTTP forwarding. Every node advertises its
/// normal subscription filters; a publisher forwards only to nodes with a
/// matching filter. Retained publications are replicated to all live nodes.
/// </summary>
/// <remarks>
/// Shared subscriptions are evaluated per node. This trade-off keeps the
/// transport stateless; see docs/architecture.md for the rationale.
/// </remarks>
public sealed class ClusterRouter : IClusterRouter
{
    /// <summary>Cluster settings captured at construction.</summary>
    private readonly ClusterOptions _options;
    /// <summary>Router logger for joins, timeouts and failed rounds.</summary>
    private readonly ILogger<ClusterRouter> _logger;
    /// <summary>Shared client for heartbeats and forwarded publishes; not disposed here.</summary>
    private readonly HttpClient _httpClient;
    /// <summary>Membership table keyed by node identifier.</summary>
    private readonly ConcurrentDictionary<string, Member> _members = new(StringComparer.Ordinal);
    /// <summary>Recently accepted message ids, used to drop duplicates.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenMessages = new(StringComparer.Ordinal);
    /// <summary>Cancelled on stop; ends the heartbeat loop.</summary>
    private readonly CancellationTokenSource _lifetime = new();
    /// <summary>Set once the retained snapshot has been pulled from a peer.</summary>
    /// <remarks>只在首次加入时拉一次；之后靠正常的保留消息复制保持同步。</remarks>
    private int _retainedSynced;
    /// <summary>Set once the user set has been pulled from a peer.</summary>
    /// <remarks>只在本地账号文件为空时拉取一次，避免覆盖已有账号。</remarks>
    private int _usersSynced;
    /// <summary>Set once the ACL set has been pulled from a peer.</summary>
    /// <remarks>只在本次进程新建 ACL 文件时拉取一次。</remarks>
    private int _aclSynced;
    /// <summary>Runtime account store used for join-time recovery, or null when disabled.</summary>
    private readonly IUserStore? _users;
    /// <summary>Runtime ACL store used for join-time recovery, or null when disabled.</summary>
    private readonly IAclRuleStore? _acl;
    /// <summary>Heartbeat loop task, awaited during stop.</summary>
    private Task? _loop;
    /// <summary>Broker used to route inbound forwards and read local filters.</summary>
    private MqttBroker? _broker;
    /// <summary>This node's membership row; null until the router starts.</summary>
    private Member? _self;
    /// <summary>Publishes forwarded to peers.</summary>
    private long _publishesSent;
    /// <summary>Publishes accepted from peers.</summary>
    private long _publishesReceived;
    /// <summary>Forwarded copies dropped by a full queue or a failed batch.</summary>
    private long _publishesDropped;
    /// <summary>One bounded send queue and pump per peer URL.</summary>
    private readonly ConcurrentDictionary<string, PeerQueue> _queues = new(StringComparer.Ordinal);
    /// <summary>Inbound listener for the peer data link; null when disabled.</summary>
    private TcpListener? _dataListener;
    /// <summary>Accept loop for inbound data links.</summary>
    private Task? _dataLoop;
    /// <summary>Outbound persistent data links keyed by peer base URL.</summary>
    private readonly ConcurrentDictionary<string, ClusterPeerLink> _links = new(StringComparer.Ordinal);
    /// <summary>Guards stop so the leave message is sent at most once.</summary>
    private int _stopped;

    /// <summary>Creates the router; it stays idle until <see cref="StartAsync"/> is called.</summary>
    /// <remarks>构造只保存配置，不发起任何网络请求。</remarks>
    /// <param name="options">Cluster settings including node id, seeds and secret.</param>
    /// <param name="logger">Logger for heartbeat and forwarding failures.</param>
    /// <param name="httpClient">Client used for heartbeats and publish forwarding.</param>
    /// <param name="users">Account store recovered from a peer when it is empty.</param>
    /// <param name="acl">ACL store recovered from a peer when the file is new.</param>
    public ClusterRouter(
        ClusterOptions options,
        ILogger<ClusterRouter> logger,
        HttpClient httpClient,
        IUserStore? users = null,
        IAclRuleStore? acl = null)
    {
        _options = options;
        _logger = logger;
        _httpClient = httpClient;
        _users = users;
        _acl = acl;
    }

    /// <summary>True when a cluster secret and node id are configured.</summary>
    /// <remarks>关闭时路由退化为空操作，也不会启动心跳。</remarks>
    public bool Enabled => _options.Enabled;

    /// <summary>Stable node identifier once started, or the configured value before then.</summary>
    /// <remarks>启动前也能用于日志；未配置且未启动时返回 <c>standalone</c>。</remarks>
    public string NodeId => _self?.NodeId
        ?? (string.IsNullOrWhiteSpace(_options.NodeId) ? "standalone" : _options.NodeId);

    /// <summary>Shared secret used to sign requests to peers.</summary>
    /// <remarks>只在本机参与 HMAC；泄露等于整个集群失守。</remarks>
    public string Secret => _options.Secret;

    /// <summary>Gives the router the broker used for routing inbound forwards.</summary>
    /// <remarks>必须在 StartAsync 之前调用，否则收到的转发会被丢掉。</remarks>
    /// <param name="broker">Broker that owns the router.</param>
    public void AttachBroker(MqttBroker broker) => _broker = broker;

    /// <summary>Starts the heartbeat loop when clustering is enabled.</summary>
    /// <remarks>集群关闭时立即返回，不占用后台线程。</remarks>
    /// <param name="cancellationToken">Cancels startup.</param>
    public ValueTask StartAsync(CancellationToken cancellationToken = default)
    {
        if (!Enabled || _loop is not null)
        {
            return ValueTask.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(_options.AdvertiseUrl))
        {
            throw new InvalidOperationException("Cluster:AdvertiseUrl must be configured when clustering is enabled.");
        }

        if (_options.Secret.Length < 16)
        {
            throw new InvalidOperationException("Cluster:Secret must contain at least 16 characters.");
        }

        if (!Uri.TryCreate(_options.AdvertiseUrl, UriKind.Absolute, out var advertiseUri)
            || (advertiseUri.Scheme != Uri.UriSchemeHttp && advertiseUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("Cluster:AdvertiseUrl must be an absolute http(s) URL.");
        }

        var nodeId = string.IsNullOrWhiteSpace(_options.NodeId)
            ? $"{Environment.MachineName.ToLowerInvariant()}-{Random.Shared.Next(0x100000, 0xFFFFFF):x6}"
            : _options.NodeId;

        _self = new Member(
            nodeId,
            _options.AdvertiseUrl.TrimEnd('/'),
            DateTimeOffset.UtcNow,
            [],
            _options.DataPort);
        _members[nodeId] = _self;

        _logger.LogInformation(
            "Cluster node {NodeId} starting with {SeedCount} seed(s), advertise URL {AdvertiseUrl}",
            nodeId,
            _options.Seeds.Count,
            _self.AdvertiseUrl);

        _loop = Task.Run(() => HeartbeatLoopAsync(_lifetime.Token), CancellationToken.None);

        if (_options.DataPort > 0)
        {
            _dataListener = new TcpListener(IPAddress.Any, _options.DataPort);
            _dataListener.Start();
            _dataLoop = Task.Run(
                () => AcceptDataLinksAsync(_dataListener, _lifetime.Token),
                CancellationToken.None);

            _logger.LogInformation(
                "Cluster data link listening on 0.0.0.0:{Port}",
                _options.DataPort);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Stops the heartbeat loop and tries to announce the departure.</summary>
    /// <remarks>尽力而为；对端不可达只记日志，不阻塞关闭。</remarks>
    public async ValueTask StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        _lifetime.Cancel();
        _dataListener?.Stop();

        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected.
            }
        }

        if (_dataLoop is not null)
        {
            try
            {
                await _dataLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected.
            }
        }

        foreach (var link in _links.Values)
        {
            link.Dispose();
        }

        _links.Clear();

        foreach (var queue in _queues.Values)
        {
            queue.Stop();
        }

        foreach (var queue in _queues.Values)
        {
            try
            {
                await queue.Pump.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The pump logs its own failure.
            }

            queue.Dispose();
        }

        _queues.Clear();
        _lifetime.Dispose();
    }

    /// <summary>Projects the membership table for the cluster API.</summary>
    /// <remarks>每次请求现算，不缓存状态，避免把死节点显示成活的。</remarks>
    public ClusterSnapshot GetSnapshot()
    {
        if (!Enabled || _self is null)
        {
            return new ClusterSnapshot(_options.NodeId, "standalone", []);
        }

        var now = DateTimeOffset.UtcNow;

        var nodes = _members.Values
            .Select(member => new ClusterNodeSnapshot(
                member.NodeId,
                member.AdvertiseUrl,
                member.Status(now, TimeSpan.FromSeconds(_options.NodeTimeoutSeconds)),
                member.LastSeen,
                member.NodeId == _self.NodeId))
            .OrderBy(node => node.NodeId, StringComparer.Ordinal)
            .ToList();

        return new ClusterSnapshot(_self.NodeId, "clustered", nodes);
    }

    /// <summary>Forwards a publish to peers that advertised a matching filter.</summary>
    /// <remarks>尽力而为：失败只记日志，不影响本地投递。</remarks>
    /// <param name="publish">Publish already accepted locally.</param>
    /// <param name="messageId">Identifier shared by every copy of this message, used for duplicate suppression.</param>
    /// <param name="cancellationToken">Cancels the fan-out.</param>
    public ValueTask RouteAsync(PublishPacket publish, string messageId, CancellationToken cancellationToken = default)
    {
        if (!Enabled || _self is null)
        {
            return ValueTask.CompletedTask;
        }

        var now = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromSeconds(_options.NodeTimeoutSeconds);
        var peers = _members.Values
            .Where(member => member.NodeId != _self.NodeId)
            .Where(member => member.Status(now, timeout) == "alive")
            .ToList();

        var normalTargets = peers
            .Where(member => publish.Retain || member.MatchesNormal(publish.Topic))
            .ToList();

        var sharedTargets = new List<(Member Member, string Group)>();

        foreach (var group in SharedGroups(publish.Topic, peers))
        {
            var candidates = SharedCandidates(publish.Topic, group, peers);

            if (candidates.Count == 0)
            {
                continue;
            }

            var chosen = candidates[StableIndex(messageId, group, candidates.Count)];

            if (string.Equals(chosen, _self.NodeId, StringComparison.Ordinal))
            {
                continue;
            }

            var member = peers.FirstOrDefault(peer => string.Equals(peer.NodeId, chosen, StringComparison.Ordinal));
            if (member is not null)
            {
                sharedTargets.Add((member, group));
            }
        }

        if (normalTargets.Count == 0 && sharedTargets.Count == 0)
        {
            return ValueTask.CompletedTask;
        }

        var message = new ClusterPublishMessage(
            messageId,
            _self.NodeId,
            0,
            publish.Topic,
            Convert.ToBase64String(publish.Payload),
            (int)publish.QoS,
            publish.Retain,
            publish.Duplicate,
            ClusterPropertyDto.FromProperties(publish.Properties),
            null,
            publish.Retain ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : null,
            Activity.Current?.Id);

        foreach (var member in normalTargets)
        {
            Enqueue(member, message);
        }

        foreach (var target in sharedTargets)
        {
            Enqueue(target.Member, message with { SharedGroup = target.Group });
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Queues one forwarded copy without waiting for the peer.</summary>
    /// <remarks>队列满时丢弃并计数，避免一个落后的节点拖慢本地发布。</remarks>
    /// <param name="member">Peer that should receive the copy.</param>
    /// <param name="message">Forwarded publish.</param>
    private void Enqueue(Member member, ClusterPublishMessage message)
    {
        if (Volatile.Read(ref _stopped) != 0)
        {
            RecordDrop(1);
            return;
        }

        if (!_queues.TryGetValue(member.AdvertiseUrl, out var queue))
        {
            PeerQueue created;

            try
            {
                created = new PeerQueue(this, member.AdvertiseUrl, member.DataPort, _lifetime.Token);
            }
            catch (ObjectDisposedException)
            {
                RecordDrop(1);
                return;
            }

            if (_queues.TryAdd(member.AdvertiseUrl, created))
            {
                queue = created;
            }
            else
            {
                created.Stop();
                _ = DrainAndDisposeAsync(created);

                if (!_queues.TryGetValue(member.AdvertiseUrl, out queue))
                {
                    RecordDrop(1);
                    return;
                }
            }
        }

        if (!queue.TryEnqueue(message))
        {
            RecordDrop(1);
            _logger.LogDebug("Forward queue for {NodeId} is full; dropping a publish", member.NodeId);
        }
    }

    /// <summary>Counts forwarded copies lost locally and exposes them as cluster drops.</summary>
    /// <remarks>队列满、链路不可用和批次失败都算集群丢弃，Prometheus 按 reason=cluster 汇总。</remarks>
    /// <param name="count">Number of forwarded copies dropped.</param>
    private void RecordDrop(int count)
    {
        Interlocked.Add(ref _publishesDropped, count);
        _broker?.Metrics.MessageDropped(DropReason.Cluster, count);
    }

    /// <summary>Copies the membership table for gossip responses.</summary>
    /// <remarks>心跳响应携带本地视图，供对端合并与发现。</remarks>
    public MemberSnapshot[] SnapshotMembers()
    {
        if (_self is null)
        {
            return [];
        }

        var now = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromSeconds(_options.NodeTimeoutSeconds);

        return _members.Values
            .Select(member => new MemberSnapshot(
                member.NodeId,
                member.AdvertiseUrl,
                member.Status(now, timeout),
                member.LastSeen.ToUnixTimeSeconds(),
                member.RawFilters,
                member.DataPort))
            .ToArray();
    }

    /// <summary>Handles a peer heartbeat and returns the local membership view.</summary>
    /// <remarks>同时刷新 lastSeen，把 suspect 节点拉回 alive。</remarks>
    /// <param name="request">Heartbeat received from the peer.</param>
    /// <param name="cancellationToken">Cancels the response.</param>
    public ValueTask<ClusterHeartbeatResponse> ProcessHeartbeatAsync(
        ClusterHeartbeatRequest request,
        CancellationToken cancellationToken = default)
    {
        if (_self is null)
        {
            return ValueTask.FromResult(new ClusterHeartbeatResponse(
                _options.NodeId,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                []));
        }

        MergeMember(request.NodeId, request.AdvertiseUrl, request.Filters, request.DataPort, DateTimeOffset.UtcNow);

        var response = new ClusterHeartbeatResponse(
            _self.NodeId,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            SnapshotMembers().Select(member => new ClusterMemberDto(
                member.NodeId,
                member.AdvertiseUrl,
                member.Status,
                member.LastSeenUnix,
                member.Filters,
                member.DataPort)).ToArray());

        PruneDeadMembers(DateTimeOffset.UtcNow);
        return ValueTask.FromResult(response);
    }

    /// <summary>Routes a publish received from a peer, rejecting duplicates.</summary>
    /// <remarks>按 messageId 去重；共享专用消息不去重，因为它与普通扇出共用同一个 id。</remarks>
    /// <param name="message">Forwarded message.</param>
    /// <param name="cancellationToken">Cancels routing.</param>
    /// <returns><c>true</c> when accepted; <c>false</c> for duplicates.</returns>
    public async ValueTask<bool> ProcessPublishAsync(
        ClusterPublishMessage message,
        CancellationToken cancellationToken = default)
    {
        if (!Enabled || _broker is null || _self is null)
        {
            return false;
        }

        if (string.IsNullOrEmpty(message.MessageId) || message.OriginNodeId == _self.NodeId)
        {
            return false;
        }

        var sharedOnly = message.SharedGroup is { Length: > 0 };

        // A targeted shared message reuses the message id of the normal fan-out,
        // so it must not be rejected as a duplicate of that fan-out.
        if (!sharedOnly && !_seenMessages.TryAdd(message.MessageId, DateTimeOffset.UtcNow))
        {
            return false;
        }

        if (message.Qos is < 0 or > 2 || !MqttTopic.IsValidTopicName(message.Topic, out _))
        {
            return false;
        }

        byte[] payload;

        try
        {
            payload = Convert.FromBase64String(message.Payload);
        }
        catch (FormatException)
        {
            return false;
        }

        var properties = ClusterPropertyDto.ToProperties(message.Properties);

        var publish = new PublishPacket
        {
            Topic = message.Topic,
            Payload = payload,
            QoS = (MqttQoS)message.Qos,
            Retain = message.Retain,
            Duplicate = message.Duplicate,
            Properties = properties,
        };

        Interlocked.Increment(ref _publishesReceived);

        ActivityContext parent = default;
        var hasParent = message.TraceParent is { Length: > 0 }
            && ActivityContext.TryParse(message.TraceParent, null, out parent);
        using var activity = hasParent
            ? BrokerTracing.Source.StartActivity("mqtt.cluster.receive", ActivityKind.Consumer, parent)
            : BrokerTracing.Source.StartActivity("mqtt.cluster.receive", ActivityKind.Consumer);
        activity?.SetTag("mqtt.message_id", message.MessageId);
        activity?.SetTag("mqtt.topic", message.Topic);
        activity?.SetTag("mqtt.origin_node_id", message.OriginNodeId);
        activity?.SetTag("node.id", _self.NodeId);

        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["nodeId"] = _self.NodeId,
            ["messageId"] = message.MessageId,
            ["topic"] = message.Topic,
        });

        if (sharedOnly)
        {
            await _broker.RouteSharedFromClusterAsync(publish, message.SharedGroup!, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (message.RetainedAtUnix is { } retainedUnix && publish.Retain)
        {
            await _broker.RouteFromClusterRetainedAsync(
                publish,
                DateTimeOffset.FromUnixTimeSeconds(retainedUnix),
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _broker.RouteFromClusterAsync(publish, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Applies one forwarded batch in order and reports the outcome.</summary>
    /// <remarks>逐条路由；单条重复或非法只计入 Skipped，不影响同批其他消息。</remarks>
    /// <param name="messages">Messages in the order the sender queued them.</param>
    /// <param name="cancellationToken">Cancels the batch.</param>
    /// <returns>Counts of applied and skipped messages.</returns>
    public async ValueTask<ClusterPublishBatchResponse> ProcessPublishBatchAsync(
        IReadOnlyList<ClusterPublishMessage> messages,
        CancellationToken cancellationToken = default)
    {
        var applied = 0;
        var skipped = 0;

        foreach (var message in messages)
        {
            if (await ProcessPublishAsync(message, cancellationToken).ConfigureAwait(false))
            {
                applied++;
            }
            else
            {
                skipped++;
            }
        }

        return new ClusterPublishBatchResponse(applied, skipped);
    }

    /// <summary>Shared groups with at least one local subscriber for this topic.</summary>
    /// <remarks>本地没有的组也要从远端成员收集，否则源节点根本不知道要转发。</remarks>
    /// <param name="topic">Topic being published.</param>
    /// <param name="peers">Peers whose advertised filters are scanned for the group.</param>
    private List<string> SharedGroups(string topic, List<Member> peers)
    {
        var groups = new HashSet<string>(StringComparer.Ordinal);

        if (_broker is not null)
        {
            foreach (var subscription in _broker.Subscriptions.GetAll())
            {
                if (subscription.Filter.IsShared && subscription.Filter.Matches(topic))
                {
                    groups.Add(subscription.Filter.SharedGroup!);
                }
            }
        }

        foreach (var peer in peers)
        {
            foreach (var group in peer.SharedGroups(topic))
            {
                groups.Add(group);
            }
        }

        return groups.OrderBy(group => group, StringComparer.Ordinal).ToList();
    }

    /// <summary>Live nodes that host the group for this topic, self included.</summary>
    /// <remarks>先按 nodeId 排序再取模，保证所有节点算出同一个顺序。</remarks>
    /// <param name="topic">Topic being published.</param>
    /// <param name="group">Shared group name.</param>
    /// <param name="peers">Alive peers.</param>
    private List<string> SharedCandidates(string topic, string group, List<Member> peers)
    {
        var candidates = new List<string>();

        if (_broker is not null
            && _self is not null
            && _broker.Subscriptions.HasSharedMatch(group, topic))
        {
            candidates.Add(_self.NodeId);
        }

        foreach (var peer in peers)
        {
            if (peer.HasShared(topic, group))
            {
                candidates.Add(peer.NodeId);
            }
        }

        candidates.Sort(StringComparer.Ordinal);
        return candidates;
    }

    /// <summary>Deterministic index so every node picks the same owner.</summary>
    /// <remarks>FNV-1a，输入是 messageId 与组名。</remarks>
    /// <param name="messageId">Stable message id.</param>
    /// <param name="group">Shared group name.</param>
    /// <param name="count">Candidate count.</param>
    private static int StableIndex(string messageId, string group, int count)
    {
        var hash = 2166136261u;

        foreach (var b in System.Text.Encoding.UTF8.GetBytes(messageId + "\0" + group))
        {
            hash = (hash ^ b) * 16777619u;
        }

        return (int)(hash % (uint)count);
    }

    /// <summary>True when this node should deliver the shared group.</summary>
    /// <remarks>只有被选中的节点投递，其余节点跳过，避免重复。</remarks>
    /// <param name="topic">Topic being published.</param>
    /// <param name="group">Shared group name.</param>
    /// <param name="messageId">Stable message id.</param>
    public bool OwnsSharedGroup(string topic, string group, string messageId)
    {
        if (!Enabled || _self is null)
        {
            return true;
        }

        var now = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromSeconds(_options.NodeTimeoutSeconds);
        var peers = _members.Values
            .Where(member => member.NodeId != _self.NodeId && member.Status(now, timeout) == "alive")
            .ToList();

        var candidates = SharedCandidates(topic, group, peers);

        if (candidates.Count == 0)
        {
            return true;
        }

        return string.Equals(
            candidates[StableIndex(messageId, group, candidates.Count)],
            _self.NodeId,
            StringComparison.Ordinal);
    }

    /// <summary>Removes a node that announced its departure.</summary>
    /// <remarks>主动离开立即摘除，不必等超时。</remarks>
    /// <param name="nodeId">Node identifier.</param>
    public void Leave(string nodeId)
    {
        if (_self is not null && nodeId != _self.NodeId)
        {
            _members.TryRemove(nodeId, out _);

            // The node id comes from an internal request body; logging it
            // verbatim would allow log injection. Only the resulting count is
            // written.
            _logger.LogInformation(
                "A cluster node left the cluster; {Count} node(s) remain",
                _members.Count);
        }
    }

    /// <summary>Messages forwarded to peers since start.</summary>
    /// <remarks>只统计本节点发出去的。</remarks>
    public long PublishesSent => Interlocked.Read(ref _publishesSent);

    /// <summary>Messages accepted from peers since start.</summary>
    /// <remarks>包含普通消息与共享专用消息。</remarks>
    public long PublishesReceived => Interlocked.Read(ref _publishesReceived);

    /// <summary>Forwarded copies dropped because a queue was full or a batch failed.</summary>
    /// <remarks>对端持续落后或网络中断时增长；本地投递不受影响。</remarks>
    public long PublishesDropped => Interlocked.Read(ref _publishesDropped);

    /// <summary>Runs one gossip round per interval and keeps going when a peer fails.</summary>
    private async Task HeartbeatLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.HeartbeatSeconds)));

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await BroadcastAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // A single unreachable or unresolvable peer must not stop the
                    // heartbeat loop; retry on the next tick.
                    _logger.LogWarning(ex, "Cluster heartbeat round failed; retrying on the next tick");
                }

                if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    /// <summary>Accepts inbound peer data links until shutdown.</summary>
    /// <remarks>每条连接独立处理，握手失败直接关闭，不影响监听循环。</remarks>
    /// <param name="listener">Bound listener.</param>
    /// <param name="cancellationToken">Stops the accept loop.</param>
    private async Task AcceptDataLinksAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException ex)
            {
                _logger.LogDebug(ex, "Cluster data link accept failed");
                continue;
            }

            _ = Task.Run(() => HandleDataLinkAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    /// <summary>Authenticates one inbound link and applies its batches.</summary>
    /// <remarks>握手之后不再逐帧应答；批次按到达顺序应用，重复由消息 ID 过滤。</remarks>
    /// <param name="client">Accepted socket.</param>
    /// <param name="cancellationToken">Stops the handler on shutdown.</param>
    private async Task HandleDataLinkAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            client.NoDelay = true;

            try
            {
                var stream = client.GetStream();
                var helloFrame = await ClusterDataProtocol.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);

                if (helloFrame is not { Type: ClusterDataProtocol.Hello })
                {
                    return;
                }

                var hello = JsonSerializer.Deserialize<ClusterDataHello>(
                    helloFrame.Value.Payload,
                    ClusterJson.Options);

                string? error = null;

                if (hello is null || !ClusterDataProtocol.Verify(_options.Secret, hello, out error))
                {
                    var rejection = new ClusterDataHelloAck(false, _self?.NodeId, error ?? "invalid hello");
                    await ClusterDataProtocol.WriteFrameAsync(
                        stream,
                        ClusterDataProtocol.HelloAck,
                        JsonSerializer.SerializeToUtf8Bytes(rejection, ClusterJson.Options),
                        cancellationToken).ConfigureAwait(false);

                    _logger.LogDebug(
                        "Rejected cluster data link from {NodeId}: {Reason}",
                        hello?.NodeId,
                        error);
                    return;
                }

                await ClusterDataProtocol.WriteFrameAsync(
                    stream,
                    ClusterDataProtocol.HelloAck,
                    JsonSerializer.SerializeToUtf8Bytes(
                        new ClusterDataHelloAck(true, _self?.NodeId, null),
                        ClusterJson.Options),
                    cancellationToken).ConfigureAwait(false);

                _logger.LogInformation("Cluster data link established from {NodeId}", hello.NodeId);

                while (!cancellationToken.IsCancellationRequested)
                {
                    var frame = await ClusterDataProtocol.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);

                    if (frame is not { Type: ClusterDataProtocol.Batch })
                    {
                        return;
                    }

                    ClusterPublishMessage[]? batch;

                    try
                    {
                        batch = JsonSerializer.Deserialize<ClusterPublishMessage[]>(
                            frame.Value.Payload,
                            ClusterJson.Options);
                    }
                    catch (JsonException)
                    {
                        return;
                    }

                    if (batch is { Length: > 0 })
                    {
                        await ProcessPublishBatchAsync(batch, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown.
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Cluster data link closed");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Cluster data link failed");
            }
        }
    }

    /// <summary>Refreshes the local row, then heartbeats peers and seeds with bounded parallelism.</summary>
    private async Task BroadcastAsync(CancellationToken cancellationToken)
    {
        if (_self is null)
        {
            return;
        }

        var filters = LocalFilters();
        _members[_self.NodeId] = _self with { RawFilters = filters, LastSeen = DateTimeOffset.UtcNow };

        var urls = _members.Values
            .Where(member => member.NodeId != _self.NodeId)
            .Select(member => member.AdvertiseUrl)
            .Concat(_options.Seeds)
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Select(url => url.TrimEnd('/'))
            .Where(url => !string.Equals(url, _self.AdvertiseUrl, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (urls.Count == 0)
        {
            return;
        }

        await Parallel.ForEachAsync(
            urls,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = 8,
                CancellationToken = cancellationToken,
            },
            async (url, token) => await SendHeartbeatAsync(url, filters, token).ConfigureAwait(false))
            .ConfigureAwait(false);

        PruneDeadMembers(DateTimeOffset.UtcNow);
        PruneSeenMessages(DateTimeOffset.UtcNow);

        if (Volatile.Read(ref _retainedSynced) == 0
            && _members.Count > 1
            && Interlocked.Exchange(ref _retainedSynced, 1) == 0)
        {
            var source = _members.Values
                .Where(member => member.NodeId != _self.NodeId)
                .Select(member => member.AdvertiseUrl)
                .FirstOrDefault();

            if (source is not null)
            {
                _ = Task.Run(() => SyncRetainedAsync(source, _lifetime.Token), CancellationToken.None);
            }
        }

        if (Volatile.Read(ref _usersSynced) == 0
            && _members.Count > 1
            && Interlocked.Exchange(ref _usersSynced, 1) == 0)
        {
            _ = Task.Run(() => SyncUsersAsync(_lifetime.Token), CancellationToken.None);
        }

        if (Volatile.Read(ref _aclSynced) == 0
            && _members.Count > 1
            && Interlocked.Exchange(ref _aclSynced, 1) == 0)
        {
            _ = Task.Run(() => SyncAclAsync(_lifetime.Token), CancellationToken.None);
        }
    }

    /// <summary>Asks peers whether they hold a session and takes it over.</summary>
    /// <remarks>逐个询问存活节点；拿到会话就停止，失败按“对端没有”处理。</remarks>
    /// <param name="clientId">Session to claim.</param>
    /// <param name="cancellationToken">Cancels the peer requests.</param>
    public async Task<PersistedSession?> ClaimSessionAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (!Enabled || _self is null)
        {
            return null;
        }

        var timeout = TimeSpan.FromSeconds(_options.NodeTimeoutSeconds);
        var now = DateTimeOffset.UtcNow;
        var claim = new ClusterSessionClaim(clientId, _self.NodeId);

        var peers = _members.Values
            .Where(member => member.NodeId != _self.NodeId && member.Status(now, timeout) == "alive")
            .ToList();

        var answered = new HashSet<string>(StringComparer.Ordinal);
        var unreachable = new HashSet<string>(StringComparer.Ordinal);

        foreach (var peer in peers)
        {
            var (reached, status, transfer) = await TryPostAsync<ClusterSessionClaim, PersistedSession>(
                peer.AdvertiseUrl,
                "/internal/cluster/session/claim",
                claim,
                cancellationToken).ConfigureAwait(false);

            if (transfer is not null)
            {
                _logger.LogInformation(
                    "Session {ClientId} claimed from {Peer}; it will resume on this node",
                    clientId,
                    peer.AdvertiseUrl);

                _broker?.Metrics.SessionTakenOver();
                return transfer;
            }

            if (!reached)
            {
                unreachable.Add(peer.NodeId);
            }
            else if (status == HttpStatusCode.NotFound)
            {
                // The peer is serving and explicitly reports that it does not
                // hold the session.
                answered.Add(peer.NodeId);
            }
        }

        // No live owner answered. The previous owner may have crashed, may have
        // restarted without the session (lost disk), or may be unreachable right
        // now; either way the newest replica is the best remaining copy. A peer
        // that is alive and still holds the session would have returned it above.
        var replica = _broker?.GetSessionReplica(clientId);

        if (replica is null && ReplicatesSessions)
        {
            replica = await FindSessionReplicaAsync(clientId, cancellationToken).ConfigureAwait(false);
        }

        if (replica is null)
        {
            return null;
        }

        var ownerAnswered = answered.Contains(replica.OwnerNodeId);
        var ownerUnreachable = unreachable.Contains(replica.OwnerNodeId);

        if (!IsAlive(replica.OwnerNodeId) || ownerAnswered || ownerUnreachable)
        {
            _logger.LogInformation(
                "Session {ClientId} recovered from a replica of {Owner}",
                clientId,
                replica.OwnerNodeId);

            _broker?.Metrics.SessionReplicaRecovered();
            return replica.Session;
        }

        return null;
    }

    /// <summary>Pushes the full user set to every live peer.</summary>
    /// <remarks>
    /// 管理端只改本地文件；这里用与会话复制相同的签名 HTTP 把完整集合推给对端。
    /// 失败只记录 Debug，下一次账号变更会再次覆盖。
    /// </remarks>
    /// <param name="users">Authoritative accounts including password hashes.</param>
    /// <param name="cancellationToken">Cancels the fan-out.</param>
    public async Task BroadcastUsersAsync(
        IReadOnlyList<UserAccount> users,
        CancellationToken cancellationToken = default)
    {
        if (!Enabled || _self is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromSeconds(_options.NodeTimeoutSeconds);
        var peers = _members.Values
            .Where(member => member.NodeId != _self.NodeId && member.Status(now, timeout) == "alive")
            .ToList();

        if (peers.Count == 0)
        {
            return;
        }

        var request = new ClusterUserSync(users);

        await Parallel.ForEachAsync(
            peers,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = 8,
                CancellationToken = cancellationToken,
            },
            async (peer, token) => await PostAsync<ClusterUserSync, object>(
                peer.AdvertiseUrl,
                "/internal/cluster/users",
                request,
                token).ConfigureAwait(false))
            .ConfigureAwait(false);

        _logger.LogInformation("Synchronized {Count} user account(s) to {Peers} peer(s)", users.Count, peers.Count);
    }

    /// <summary>Pushes the full ACL rule set to every live peer.</summary>
    /// <remarks>
    /// 管理端只改本地文件；失败只记录 Debug，下一次规则变更会再次覆盖。
    /// 规则顺序原样传输，接收端不会重新排序。
    /// </remarks>
    /// <param name="settings">Authoritative default policy and ordered rules.</param>
    /// <param name="cancellationToken">Cancels the fan-out.</param>
    public async Task BroadcastAclAsync(
        AclSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!Enabled || _self is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromSeconds(_options.NodeTimeoutSeconds);
        var peers = _members.Values
            .Where(member => member.NodeId != _self.NodeId && member.Status(now, timeout) == "alive")
            .ToList();

        if (peers.Count == 0)
        {
            return;
        }

        var request = new ClusterAclSync(settings);

        await Parallel.ForEachAsync(
            peers,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = 8,
                CancellationToken = cancellationToken,
            },
            async (peer, token) => await PostAsync<ClusterAclSync, object>(
                peer.AdvertiseUrl,
                "/internal/cluster/acl",
                request,
                token).ConfigureAwait(false))
            .ConfigureAwait(false);

        _logger.LogInformation("Synchronized {Count} ACL rule(s) to {Peers} peer(s)", settings.Rules.Count, peers.Count);
    }

    /// <summary>True when this node pushes session replicas to its peers.</summary>
    /// <remarks>与集群开关和复制间隔同时生效。</remarks>
    public bool ReplicatesSessions => Enabled && _options.SessionReplicaSeconds > 0;

    /// <summary>How often replicas are pushed, as configured.</summary>
    /// <remarks>0 表示关闭复制。</remarks>
    public TimeSpan ReplicaInterval => TimeSpan.FromSeconds(Math.Max(1, _options.SessionReplicaSeconds));

    /// <summary>Sessions pushed per replica round, never below one.</summary>
    /// <remarks>与复制间隔一起决定完整轮询需要多久；上限 5,000，避免单轮占用过多带宽。</remarks>
    public int ReplicaBatchSize => Math.Clamp(_options.SessionReplicaBatchSize, 1, 5_000);

    /// <summary>Maximum replicas this node keeps, clamped to a sane range.</summary>
    /// <remarks>上限一百万，避免误配置导致内存失控。</remarks>
    public int ReplicaCapacity => Math.Clamp(_options.SessionReplicaCapacity, 1, 1_000_000);

    /// <summary>Sends one session replica to every live peer.</summary>
    /// <remarks>并行发送，失败静默；下一次轮询会补发，不阻塞会话本身。</remarks>
    /// <param name="replica">Snapshot to send.</param>
    /// <param name="cancellationToken">Cancels the fan-out.</param>
    public async Task ReplicateSessionAsync(ClusterSessionReplica replica, CancellationToken cancellationToken = default)
    {
        var peers = AlivePeerUrls();

        if (peers.Count == 0)
        {
            return;
        }

        await Parallel.ForEachAsync(
            peers,
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
            async (peer, token) => await PostAsync<ClusterSessionReplica, object>(
                peer,
                "/internal/cluster/session/replicate",
                replica,
                token).ConfigureAwait(false))
            .ConfigureAwait(false);
    }

    /// <summary>Asks peers for the newest replica of a session.</summary>
    /// <remarks>只在原节点不可用时使用；版本号最大的副本胜出。</remarks>
    /// <param name="clientId">Session to look up.</param>
    /// <param name="cancellationToken">Cancels the peer requests.</param>
    public async Task<ClusterSessionReplica?> FindSessionReplicaAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (!Enabled || _self is null)
        {
            return null;
        }

        var claim = new ClusterSessionClaim(clientId, _self.NodeId);
        ClusterSessionReplica? best = null;

        foreach (var peer in AlivePeerUrls())
        {
            var replica = await PostAsync<ClusterSessionClaim, ClusterSessionReplica>(
                peer,
                "/internal/cluster/session/replica",
                claim,
                cancellationToken).ConfigureAwait(false);

            if (replica is not null && (best is null || replica.Version > best.Version))
            {
                best = replica;
            }
        }

        return best;
    }

    /// <summary>True when the peer is currently considered alive.</summary>
    /// <remarks>用于判断副本记录的属主是否还活着。</remarks>
    /// <param name="nodeId">Node identifier to test.</param>
    public bool IsNodeAlive(string nodeId) => IsAlive(nodeId);

    /// <summary>Finds the newest copy of a session across live peers.</summary>
    /// <remarks>只读探测；返回最后活动时间最新的一份，相同时间按节点名排序。</remarks>
    /// <param name="clientId">Session to look for.</param>
    /// <param name="cancellationToken">Cancels the peer requests.</param>
    public async Task<ClusterSessionOwner?> FindSessionOwnerAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (!Enabled || _self is null)
        {
            return null;
        }

        var claim = new ClusterSessionClaim(clientId, _self.NodeId);
        ClusterSessionOwner? best = null;

        foreach (var peer in AlivePeerUrls())
        {
            var owner = await PostAsync<ClusterSessionClaim, ClusterSessionOwner>(
                peer,
                "/internal/cluster/session/owner",
                claim,
                cancellationToken).ConfigureAwait(false);

            if (owner is null)
            {
                continue;
            }

            if (best is null
                || owner.LastSeenUnix > best.LastSeenUnix
                || (owner.LastSeenUnix == best.LastSeenUnix
                    && string.CompareOrdinal(owner.NodeId, best.NodeId) > 0))
            {
                best = owner;
            }
        }

        return best;
    }

    /// <summary>True when the peer is currently considered alive.</summary>
    /// <param name="nodeId">Node identifier to test.</param>
    private bool IsAlive(string nodeId)
        => _members.TryGetValue(nodeId, out var member)
           && member.Status(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(_options.NodeTimeoutSeconds)) == "alive";

    /// <summary>Advertise URLs of every live peer, excluding this node.</summary>
    private List<string> AlivePeerUrls()
    {
        if (!Enabled || _self is null)
        {
            return [];
        }

        var timeout = TimeSpan.FromSeconds(_options.NodeTimeoutSeconds);
        var now = DateTimeOffset.UtcNow;

        return _members.Values
            .Where(member => member.NodeId != _self.NodeId && member.Status(now, timeout) == "alive")
            .Select(member => member.AdvertiseUrl)
            .ToList();
    }

    /// <summary>Pulls the retained set from a peer once, so a joining node can serve it.</summary>
    /// <remarks>失败只记日志：保留消息会在下一次发布时重新复制，不值得阻止节点就绪。</remarks>
    /// <param name="baseUrl">Peer to ask for the snapshot.</param>
    /// <param name="cancellationToken">Stops the request on shutdown.</param>
    private async Task SyncRetainedAsync(string baseUrl, CancellationToken cancellationToken)
    {
        if (_broker is null || _self is null)
        {
            return;
        }

        try
        {
            var snapshot = await PostAsync<ClusterHeartbeatRequest, ClusterRetainedMessage[]>(
                baseUrl,
                "/internal/cluster/retained",
                new ClusterHeartbeatRequest(_self.NodeId, _self.AdvertiseUrl, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), []),
                cancellationToken).ConfigureAwait(false);

            if (snapshot is null)
            {
                return;
            }

            var applied = 0;
            var now = DateTimeOffset.UtcNow;

            foreach (var item in snapshot)
            {
                var storedAt = DateTimeOffset.FromUnixTimeSeconds(item.StoredAtUnix);
                var expiresAt = item.ExpiresAtUnix is { } expires ? DateTimeOffset.FromUnixTimeSeconds(expires) : (DateTimeOffset?)null;

                if (expiresAt is { } expiry && expiry <= now)
                {
                    continue;
                }

                _broker.Retained.Publish(
                    new PublishPacket
                    {
                        Topic = item.Topic,
                        Payload = Convert.FromBase64String(item.Payload),
                        QoS = (MqttQoS)item.Qos,
                        Retain = true,
                        Properties = ClusterPropertyDto.ToProperties(item.Properties),
                    },
                    storedAt);

                applied++;
            }

            _logger.LogInformation("Synchronised {Count} retained message(s) from {Peer}", applied, baseUrl);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown.
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or FormatException)
        {
            _logger.LogWarning(ex, "Retained snapshot from {Peer} could not be applied", baseUrl);
        }
    }

    /// <summary>Pulls the account set from a live peer when the local file is empty.</summary>
    /// <remarks>
    /// 新节点使用空数据目录时（例如 Kubernetes 的 emptyDir），从在线节点恢复账号。
    /// 本地已有账号时保持本地为准，避免加入节点覆盖正在运行的配置。
    /// 第一个节点可能也刚启动且没有账号，因此会继续询问其他在线节点。
    /// </remarks>
    /// <param name="cancellationToken">Stops the request on shutdown.</param>
    private async Task SyncUsersAsync(CancellationToken cancellationToken)
    {
        if (_users is null || _self is null || _users.List().Count > 0)
        {
            return;
        }

        foreach (var baseUrl in AlivePeerUrls())
        {
            try
            {
                var snapshot = await PostAsync<ClusterHeartbeatRequest, ClusterUserSync>(
                    baseUrl,
                    "/internal/cluster/users/snapshot",
                    new ClusterHeartbeatRequest(
                        _self.NodeId,
                        _self.AdvertiseUrl,
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                        []),
                    cancellationToken).ConfigureAwait(false);

                if (snapshot?.Users is not { Count: > 0 } users)
                {
                    continue;
                }

                _users.ReplaceAll(users);
                _logger.LogInformation(
                    "Synchronised {Count} user account(s) from {Peer}",
                    users.Count,
                    baseUrl);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "User snapshot from {Peer} could not be applied", baseUrl);
            }
        }
    }

    /// <summary>Pulls the ACL set from a live peer when this process created the file.</summary>
    /// <remarks>
    /// 新节点使用空数据目录时从在线节点恢复 ACL。已有文件或已处理过管理端变更时
    /// 保持本地为准，避免加入节点覆盖正在运行的规则。
    /// </remarks>
    /// <param name="cancellationToken">Stops the request on shutdown.</param>
    private async Task SyncAclAsync(CancellationToken cancellationToken)
    {
        if (_acl is null || _self is null || !_acl.IsNew)
        {
            return;
        }

        foreach (var baseUrl in AlivePeerUrls())
        {
            try
            {
                var snapshot = await PostAsync<ClusterHeartbeatRequest, ClusterAclSync>(
                    baseUrl,
                    "/internal/cluster/acl/snapshot",
                    new ClusterHeartbeatRequest(
                        _self.NodeId,
                        _self.AdvertiseUrl,
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                        []),
                    cancellationToken).ConfigureAwait(false);

                if (snapshot is null)
                {
                    continue;
                }

                _acl.Replace(snapshot.Settings);
                _broker?.ReauthorizeSubscriptions();
                _logger.LogInformation(
                    "Synchronised {Count} ACL rule(s) from {Peer}",
                    _acl.Current.Rules.Count,
                    baseUrl);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                _logger.LogWarning(ex, "ACL snapshot from {Peer} could not be applied", baseUrl);
            }
        }
    }

    /// <summary>Recomputes the per-node share after a peer joins or is removed.</summary>
    private void NotifyMembershipChanged() => _broker?.OnClusterMembershipChanged();

    /// <summary>Sends one heartbeat and merges the membership view it returns.</summary>
    private async Task SendHeartbeatAsync(string baseUrl, string[] filters, CancellationToken cancellationToken)
    {
        if (_self is null)
        {
            return;
        }

        var request = new ClusterHeartbeatRequest(
            _self.NodeId,
            _self.AdvertiseUrl,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            filters,
            _options.DataPort);

        var response = await PostHeartbeatAsync(baseUrl, request, cancellationToken).ConfigureAwait(false);

        if (response is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;

        foreach (var member in response.Members)
        {
            // Relayed rows keep the sender's observation time. Stamping them with
            // "now" would keep a crashed node alive forever, because every peer
            // would refresh it from its neighbours' member tables.
            var seenAt = member.LastSeenUnix > 0
                ? DateTimeOffset.FromUnixTimeSeconds(member.LastSeenUnix)
                : now;

            if (seenAt > now)
            {
                seenAt = now;
            }

            MergeMember(member.NodeId, member.AdvertiseUrl, member.Filters, member.DataPort, seenAt);
        }
    }

    /// <summary>Posts a heartbeat and treats an unreachable peer as a silent miss, not an error.</summary>
    private async Task<ClusterHeartbeatResponse?> PostHeartbeatAsync(
        string baseUrl,
        ClusterHeartbeatRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await PostAsync<ClusterHeartbeatRequest, ClusterHeartbeatResponse>(
                baseUrl,
                "/internal/cluster/heartbeat",
                request,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Peers can be unresolvable while their container or DNS entry is
            // still starting; treat the tick as a missed heartbeat.
            _logger.LogDebug(ex, "Heartbeat to {Url} failed", baseUrl);
            return null;
        }
    }

    /// <summary>Drains one peer queue and posts each batch in order.</summary>
    /// <remarks>没有人为延迟：只在队列已有积压时合并，单条消息仍立即发送。</remarks>
    /// <param name="queue">Peer queue to drain.</param>
    /// <param name="cancellationToken">Stops the pump when the router shuts down.</param>
    private async Task RunPeerQueueAsync(PeerQueue queue, CancellationToken cancellationToken)
    {
        var reader = queue.Reader;
        var maxMessages = Math.Clamp(_options.PublishBatchSize, 1, 4096);
        var maxBytes = Math.Clamp(_options.PublishBatchBytes, 4096, 3 * 1024 * 1024);
        var batch = new List<ClusterPublishMessage>(maxMessages);

        try
        {
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                batch.Clear();
                var bytes = 0;

                while (batch.Count < maxMessages && bytes < maxBytes && reader.TryRead(out var message))
                {
                    batch.Add(message);
                    bytes += message.Payload.Length + message.Topic.Length + 256;
                }

                if (batch.Count == 0)
                {
                    continue;
                }

                var retryDelay = TimeSpan.FromMilliseconds(250);

                while (true)
                {
                    try
                    {
                        if (await SendBatchAsync(queue.Url, queue.DataPort, batch, cancellationToken).ConfigureAwait(false))
                        {
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Forward batch to {Url} failed", queue.Url);
                    }

                    await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
                    retryDelay = TimeSpan.FromMilliseconds(Math.Min(retryDelay.TotalMilliseconds * 2, 30_000));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Router stopping.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Forward queue for {Url} ended", queue.Url);
        }
    }

    /// <summary>Posts one batch and reports whether the peer accepted it.</summary>
    /// <remarks>
    /// 失败时返回 false，让队列泵按指数退避重试当前批次；对端逐条去重，
    /// 重复消息仍算已处理。队列满时仍会丢弃新消息并计数，保持内存有界。
    /// </remarks>
    /// <param name="url">Peer base URL.</param>
    /// <param name="dataPort">TCP data-link port; zero uses HTTP.</param>
    /// <param name="batch">Messages to send together.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True when the peer accepted the batch.</returns>
    private async Task<bool> SendBatchAsync(
        string url,
        int dataPort,
        List<ClusterPublishMessage> batch,
        CancellationToken cancellationToken)
    {
        if (dataPort > 0)
        {
            var key = LinkKey(url, dataPort);
            var link = await GetLinkAsync(key, url, dataPort, cancellationToken).ConfigureAwait(false);

            if (link is null)
            {
                return false;
            }

            try
            {
                var payload = JsonSerializer.SerializeToUtf8Bytes(batch, ClusterJson.Options);
                await link.SendBatchAsync(payload, cancellationToken).ConfigureAwait(false);
                Interlocked.Add(ref _publishesSent, batch.Count);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _links.TryRemove(key, out _);
                link.Dispose();
                _logger.LogDebug(ex, "Cluster data link to {Url} failed", url);
                return false;
            }
        }

        var response = await PostAsync<List<ClusterPublishMessage>, ClusterPublishBatchResponse>(
            url,
            "/internal/cluster/publish/batch",
            batch,
            cancellationToken).ConfigureAwait(false);

        if (response is null)
        {
            return false;
        }

        Interlocked.Add(ref _publishesSent, response.Applied + response.Skipped);
        return true;
    }

    /// <summary>Returns a live data link to a peer, connecting on first use.</summary>
    /// <remarks>同一对端只有一个发送泵，因此这里不需要握手互斥。</remarks>
    /// <param name="key">Link cache key (URL plus port).</param>
    /// <param name="baseUrl">Peer base URL from its heartbeat.</param>
    /// <param name="dataPort">Advertised data port, or 0 to use the local default.</param>
    /// <param name="cancellationToken">Cancels the connect and handshake.</param>
    private async Task<ClusterPeerLink?> GetLinkAsync(
        string key,
        string baseUrl,
        int dataPort,
        CancellationToken cancellationToken)
    {
        if (_links.TryGetValue(key, out var link))
        {
            return link;
        }

        if (Volatile.Read(ref _stopped) != 0)
        {
            return null;
        }

        var created = await ConnectLinkAsync(baseUrl, dataPort, cancellationToken).ConfigureAwait(false);

        if (created is null)
        {
            return null;
        }

        if (_links.TryAdd(key, created))
        {
            return created;
        }

        created.Dispose();
        return _links.TryGetValue(key, out var existing) ? existing : null;
    }

    /// <summary>Builds the data-link cache key.</summary>
    /// <param name="url">Peer base URL.</param>
    /// <param name="dataPort">Advertised data port.</param>
    private static string LinkKey(string url, int dataPort) => $"{url}|{dataPort}";

    /// <summary>Connects and authenticates one outbound data link.</summary>
    /// <remarks>握手失败返回 null，由调用方按丢弃处理；下一次批次会重新连接。</remarks>
    /// <param name="baseUrl">Peer base URL.</param>
    /// <param name="dataPort">Advertised data port, or 0 to use the local default.</param>
    /// <param name="cancellationToken">Cancels the connect.</param>
    private async Task<ClusterPeerLink?> ConnectLinkAsync(
        string baseUrl,
        int dataPort,
        CancellationToken cancellationToken)
    {
        if (_self is null || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var port = dataPort > 0 ? dataPort : _options.DataPort;
        if (port <= 0)
        {
            return null;
        }

        var client = new TcpClient { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.RequestTimeoutSeconds)));

        try
        {
            await client.ConnectAsync(uri.Host, port, timeout.Token).ConfigureAwait(false);

            var stream = client.GetStream();
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var hello = new ClusterDataHello(
                _self.NodeId,
                timestamp,
                Convert.ToHexString(
                    ClusterDataProtocol.Sign(_options.Secret, _self.NodeId, timestamp)));

            await ClusterDataProtocol.WriteFrameAsync(
                stream,
                ClusterDataProtocol.Hello,
                JsonSerializer.SerializeToUtf8Bytes(hello, ClusterJson.Options),
                timeout.Token).ConfigureAwait(false);

            var reply = await ClusterDataProtocol.ReadFrameAsync(stream, timeout.Token).ConfigureAwait(false);

            if (reply is not { Type: ClusterDataProtocol.HelloAck })
            {
                client.Dispose();
                return null;
            }

            var ack = JsonSerializer.Deserialize<ClusterDataHelloAck>(
                reply.Value.Payload,
                ClusterJson.Options);

            if (ack is not { Accepted: true })
            {
                client.Dispose();
                return null;
            }

            return new ClusterPeerLink(client);
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or JsonException)
        {
            client.Dispose();
            return null;
        }
    }

    /// <summary>Signs and posts one cluster request, returning default on any non-success status.</summary>
    /// <remarks>転送自体の失敗も default として扱い、呼び出し側の処理を止めない。</remarks>
    private async Task<TResponse?> PostAsync<TRequest, TResponse>(
        string baseUrl,
        string path,
        TRequest request,
        CancellationToken cancellationToken)
    {
        var (_, _, body) = await TryPostAsync<TRequest, TResponse>(
            baseUrl,
            path,
            request,
            cancellationToken).ConfigureAwait(false);

        return body;
    }

    /// <summary>Signs and posts one cluster request, reporting whether the peer replied.</summary>
    /// <remarks>
    /// セッション引き継ぎでは「応答がなかった」と「セッションを持っていないと答えた」を
    /// 区別する必要がある。前者は到達不能、後者は 404 として扱う。
    /// </remarks>
    /// <returns>Whether any HTTP response arrived, its status, and the parsed body.</returns>
    private async Task<(bool Reached, HttpStatusCode Status, TResponse? Body)> TryPostAsync<TRequest, TResponse>(
        string baseUrl,
        string path,
        TRequest request,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(request, ClusterJson.Options);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var signature = ClusterSignature.Sign(_options.Secret, timestamp, json);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri($"{baseUrl.TrimEnd('/')}{path}"));

        httpRequest.Content = new StringContent(json, Encoding.UTF8, "application/json");
        httpRequest.Headers.TryAddWithoutValidation(ClusterSignature.TimestampHeader, timestamp);
        httpRequest.Headers.TryAddWithoutValidation(ClusterSignature.SignatureHeader, signature);

        try
        {
            using var response = await _httpClient.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode != HttpStatusCode.Unauthorized)
                {
                    _logger.LogDebug(
                        "Cluster request to {Url} returned {StatusCode}",
                        httpRequest.RequestUri,
                        (int)response.StatusCode);
                }

                return (true, response.StatusCode, default);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            return (true, response.StatusCode, string.IsNullOrEmpty(body)
                ? default
                : JsonSerializer.Deserialize<TResponse>(body, ClusterJson.Options));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            _logger.LogDebug(ex, "Cluster request to {Url} could not be completed", httpRequest.RequestUri);
            return (false, default, default);
        }
    }

    /// <summary>Filters advertised to peers, capped by MaxFiltersPerHeartbeat.</summary>
    private string[] LocalFilters()
    {
        if (_broker is null)
        {
            return [];
        }

        return _broker.Subscriptions.GetAll()
            .Select(subscription => subscription.Filter.Original)
            .Distinct(StringComparer.Ordinal)
            .Take(Math.Max(1, _options.MaxFiltersPerHeartbeat))
            .ToArray();
    }

    /// <summary>Validates and stores a member row, logging joins and address changes.</summary>
    private void MergeMember(
        string nodeId,
        string advertiseUrl,
        string[] filters,
        int dataPort,
        DateTimeOffset now)
    {
        if (_self is null
            || string.IsNullOrWhiteSpace(nodeId)
            || nodeId.Length > 128
            || nodeId == _self.NodeId
            || string.IsNullOrWhiteSpace(advertiseUrl)
            || !Uri.TryCreate(advertiseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        var normalizedFilters = filters
            .Where(filter => !string.IsNullOrEmpty(filter))
            .Distinct(StringComparer.Ordinal)
            .Take(Math.Max(1, _options.MaxFiltersPerHeartbeat))
            .ToArray();

        if (!_members.TryGetValue(nodeId, out var previous))
        {
            _logger.LogInformation("Cluster node {NodeId} joined at {AdvertiseUrl}", nodeId, advertiseUrl);
            NotifyMembershipChanged();
        }
        else if (!string.Equals(previous.AdvertiseUrl, advertiseUrl, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation(
                "Cluster node {NodeId} changed address from {OldAddress} to {NewAddress}",
                nodeId,
                previous.AdvertiseUrl,
                advertiseUrl);

            if (_queues.TryRemove(previous.AdvertiseUrl, out var stale))
            {
                stale.Stop();
                _ = DrainAndDisposeAsync(stale);
            }
        }

        _members[nodeId] = new Member(nodeId, advertiseUrl.TrimEnd('/'), now, normalizedFilters, dataPort);
    }

    /// <summary>Removes peers that have been silent for three node timeouts.</summary>
    private void PruneDeadMembers(DateTimeOffset now)
    {
        if (_self is null)
        {
            return;
        }

        var cutoff = now - TimeSpan.FromSeconds(_options.NodeTimeoutSeconds * 3.0);
        var removed = false;

        foreach (var (nodeId, member) in _members)
        {
            if (nodeId != _self.NodeId && member.LastSeen < cutoff)
            {
                _members.TryRemove(nodeId, out _);

                if (_queues.TryRemove(member.AdvertiseUrl, out var queue))
                {
                    queue.Stop();
                    _ = DrainAndDisposeAsync(queue);
                }

                _logger.LogWarning("Cluster node {NodeId} timed out and was removed", nodeId);
                removed = true;
            }
        }

        if (removed)
        {
            NotifyMembershipChanged();
        }
    }

    /// <summary>Drops duplicate-suppression ids older than ten minutes once the table grows.</summary>
    private void PruneSeenMessages(DateTimeOffset now)
    {
        if (_seenMessages.Count < 10_000)
        {
            return;
        }

        var cutoff = now.AddMinutes(-10);

        foreach (var (messageId, seenAt) in _seenMessages)
        {
            if (seenAt < cutoff)
            {
                _seenMessages.TryRemove(messageId, out _);
            }
        }
    }

    /// <summary>Packs one MQTT property into the JSON shape, choosing the field by data type.</summary>
    internal static ClusterPropertyDto EncodeProperty(MqttProperty property)
    {
        return MqttProperties.GetDataType(property.Id) switch
        {
            MqttPropertyDataType.Byte => new ClusterPropertyDto((int)property.Id, null, (byte)property.Value, null, null),
            MqttPropertyDataType.UInt16 => new ClusterPropertyDto((int)property.Id, null, (ushort)property.Value, null, null),
            MqttPropertyDataType.UInt32 => new ClusterPropertyDto((int)property.Id, null, (uint)property.Value, null, null),
            MqttPropertyDataType.VariableByteInteger => new ClusterPropertyDto((int)property.Id, null, (int)property.Value, null, null),
            MqttPropertyDataType.String => new ClusterPropertyDto((int)property.Id, (string)property.Value, null, null, null),
            MqttPropertyDataType.Binary => new ClusterPropertyDto(
                (int)property.Id,
                null,
                null,
                Convert.ToBase64String((byte[])property.Value),
                null),
            MqttPropertyDataType.StringPair => new ClusterPropertyDto(
                (int)property.Id,
                ((KeyValuePair<string, string>)property.Value).Key,
                null,
                null,
                ((KeyValuePair<string, string>)property.Value).Value),
            _ => throw new ArgumentOutOfRangeException(nameof(property)),
        };
    }

    /// <summary>Rebuilds a property value from the JSON shape.</summary>
    private static object DecodeProperty(ClusterPropertyDto property)
    {
        return MqttProperties.GetDataType((MqttPropertyId)property.Id) switch
        {
            MqttPropertyDataType.Byte => (byte)(property.Number ?? 0),
            MqttPropertyDataType.UInt16 => (ushort)(property.Number ?? 0),
            MqttPropertyDataType.UInt32 => (uint)(property.Number ?? 0),
            MqttPropertyDataType.VariableByteInteger => (int)(property.Number ?? 0),
            MqttPropertyDataType.String => property.Text ?? string.Empty,
            MqttPropertyDataType.Binary => Convert.FromBase64String(property.Binary ?? string.Empty),
            MqttPropertyDataType.StringPair => new KeyValuePair<string, string>(
                property.Text ?? string.Empty,
                property.UserValue ?? string.Empty),
            _ => throw new ArgumentOutOfRangeException(nameof(property)),
        };
    }

    /// <summary>Membership row exchanged in heartbeats and returned by the API.</summary>
    /// <remarks>JSON 契约，改字段名会影响滚动升级的兼容性。</remarks>
    /// <param name="NodeId">Member identifier.</param>
    /// <param name="AdvertiseUrl">Base URL for heartbeats and forwarding.</param>
    /// <param name="Status">alive, suspect or dead.</param>
    /// <param name="LastSeenUnix">Last successful contact, Unix seconds.</param>
    /// <param name="Filters">Filters the member advertised.</param>
    /// <param name="DataPort">Advertised TCP data-link port.</param>
    public sealed record MemberSnapshot(
        string NodeId,
        string AdvertiseUrl,
        string Status,
        long LastSeenUnix,
        string[] Filters,
        int DataPort = 0);

    /// <summary>One membership row: where to reach a peer and which filters it hosts.</summary>
    /// <param name="NodeId">Member identifier.</param>
    /// <param name="AdvertiseUrl">Base URL for heartbeats and the data-link host.</param>
    /// <param name="LastSeen">Last successful contact.</param>
    /// <param name="RawFilters">Filters advertised by the member.</param>
    /// <param name="DataPort">TCP port of the member's data link; 0 falls back to the local setting.</param>
    private sealed record Member(
        string NodeId,
        string AdvertiseUrl,
        DateTimeOffset LastSeen,
        string[] RawFilters,
        int DataPort)
    {
        /// <summary>Parsed filters, built on first use and reused for every message.</summary>
        private TopicFilter[]? _parsed;

        /// <summary>Parsed filters, computed once per member.</summary>
        /// <remarks>每个成员只解析一次，心跳很频繁。</remarks>
        private TopicFilter[] Parsed => _parsed ??= RawFilters
            .Select(filter => TopicFilter.TryParse(filter, out var parsed, out _) ? parsed : null)
            .Where(filter => filter is not null)
            .ToArray()!;

        /// <summary>True when a non-shared filter matches the topic.</summary>
        /// <remarks>共享过滤器不参与普通扇出，否则同一组被多个节点投递。</remarks>
        /// <param name="topic">Concrete topic name.</param>
        public bool MatchesNormal(string topic)
            => Parsed.Any(filter => !filter.IsShared && filter.Matches(topic));

        /// <summary>Shared groups this member hosts for the topic.</summary>
        /// <remarks>源节点据此计算候选节点。</remarks>
        /// <param name="topic">Concrete topic name.</param>
        public IEnumerable<string> SharedGroups(string topic)
            => Parsed
                .Where(filter => filter.IsShared && filter.Matches(topic))
                .Select(filter => filter.SharedGroup!)
                .Distinct(StringComparer.Ordinal);

        /// <summary>True when this node hosts the shared group for the topic.</summary>
        /// <remarks>有一个匹配的共享过滤器即可。</remarks>
        /// <param name="topic">Concrete topic name.</param>
        /// <param name="group">Shared group name.</param>
        public bool HasShared(string topic, string group)
            => Parsed.Any(filter => filter.IsShared
                && string.Equals(filter.SharedGroup, group, StringComparison.Ordinal)
                && filter.Matches(topic));

        /// <summary>Classifies the peer as alive, suspect or dead from its last contact time.</summary>
        public string Status(DateTimeOffset now, TimeSpan timeout)
        {
            var age = now - LastSeen;

            if (age <= timeout)
            {
                return "alive";
            }

            return age <= timeout * 2 ? "suspect" : "dead";
        }
    }

    /// <summary>Authenticated TCP link to one peer's data listener.</summary>
    /// <remarks>批次不逐帧应答；连接断开后由下一次发送重新握手。</remarks>
    private sealed class ClusterPeerLink : IDisposable
    {
        /// <summary>Underlying socket.</summary>
        private readonly TcpClient _client;
        /// <summary>Stream used for framed writes.</summary>
        private readonly NetworkStream _stream;

        /// <summary>Wraps a connected and authenticated socket.</summary>
        /// <param name="client">Socket after the hello handshake.</param>
        public ClusterPeerLink(TcpClient client)
        {
            _client = client;
            _stream = client.GetStream();
        }

        /// <summary>Writes one batch frame.</summary>
        /// <param name="payload">UTF-8 JSON batch.</param>
        /// <param name="cancellationToken">Cancels the write.</param>
        public Task SendBatchAsync(byte[] payload, CancellationToken cancellationToken)
            => ClusterDataProtocol.WriteFrameAsync(
                _stream,
                ClusterDataProtocol.Batch,
                payload,
                cancellationToken);

        /// <summary>Closes the socket.</summary>
        public void Dispose()
        {
            try
            {
                _stream.Dispose();
            }
            catch (Exception)
            {
                // Already closed.
            }

            _client.Dispose();
        }
    }

    /// <summary>Bounded outbound queue plus the pump that posts it in batches.</summary>
    /// <remarks>每个对端一条队列；队列满时发布路径直接丢弃，不阻塞本地路由。</remarks>
    private sealed class PeerQueue : IDisposable
    {
        /// <summary>Messages waiting to be forwarded.</summary>
        private readonly Channel<ClusterPublishMessage> _channel;
        /// <summary>Linked to the router lifetime so shutdown stops the pump.</summary>
        private readonly CancellationTokenSource _cancellation;

        /// <summary>Peer base URL; also part of the dictionary key.</summary>
        public string Url { get; }

        /// <summary>Data-link port advertised by the peer; 0 uses the local default.</summary>
        public int DataPort { get; }

        /// <summary>Reader consumed by the pump.</summary>
        public ChannelReader<ClusterPublishMessage> Reader => _channel.Reader;

        /// <summary>Background pump task, awaited on shutdown.</summary>
        public Task Pump { get; }

        /// <summary>Creates the queue and starts its pump.</summary>
        /// <param name="owner">Router that sends the batches.</param>
        /// <param name="url">Peer base URL.</param>
        /// <param name="dataPort">Data-link port advertised by the peer.</param>
        /// <param name="lifetime">Router lifetime token.</param>
        public PeerQueue(ClusterRouter owner, string url, int dataPort, CancellationToken lifetime)
        {
            Url = url;
            DataPort = dataPort;
            _cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            _channel = Channel.CreateBounded<ClusterPublishMessage>(
                new BoundedChannelOptions(Math.Clamp(owner._options.PublishQueueCapacity, 16, 1_000_000))
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.Wait,
                });

            Pump = Task.Run(() => owner.RunPeerQueueAsync(this, _cancellation.Token), CancellationToken.None);
        }

        /// <summary>Adds one message; false when the queue is full or completed.</summary>
        /// <param name="message">Message to enqueue.</param>
        public bool TryEnqueue(ClusterPublishMessage message) => _channel.Writer.TryWrite(message);

        /// <summary>Stops accepting messages and ends the pump.</summary>
        public void Stop()
        {
            _channel.Writer.TryComplete();
            _cancellation.Cancel();
        }

        /// <summary>Disposes the linked cancellation source after the pump has exited.</summary>
        public void Dispose() => _cancellation.Dispose();
    }

    /// <summary>Waits for a stopped queue pump and disposes it.</summary>
    /// <remarks>用后即弃的队列（成员超时或改地址）不会留在字典里。</remarks>
    /// <param name="queue">Queue that has already been stopped.</param>
    private static async Task DrainAndDisposeAsync(PeerQueue queue)
    {
        try
        {
            await queue.Pump.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The pump already logged its own failure.
        }

        queue.Dispose();
    }
}
