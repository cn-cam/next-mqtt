using NextMqtt.Broker.Diagnostics;

namespace NextMqtt.Broker.Integrations;

/// <summary>Counts and times plugin lifecycle callbacks across hosts.</summary>
/// <remarks>
/// 对象在进程内共享，热重载会创建新的宿主但仍写同一份计数，因此面板能看到累计值。
/// 所有写入使用 <see cref="Interlocked"/>，读取快照不会阻塞加载。
/// </remarks>
public sealed class PluginMetrics
{
    /// <summary>Callbacks that returned normally.</summary>
    private long _initialized;
    /// <summary>Initialize callbacks that threw or timed out.</summary>
    private long _initializeFailed;
    /// <summary>Dispose callbacks that returned normally.</summary>
    private long _disposed;
    /// <summary>Dispose callbacks that threw or timed out.</summary>
    private long _disposeFailed;
    /// <summary>Initialize durations in seconds.</summary>
    private readonly LatencyHistogram _initializeLatency = new();
    /// <summary>Dispose durations in seconds.</summary>
    private readonly LatencyHistogram _disposeLatency = new();

    /// <summary>Records a successful Initialize callback.</summary>
    /// <remarks>成功与失败分别计数，失败也记录耗时。</remarks>
    /// <param name="elapsed">Callback duration.</param>
    public void Initialized(TimeSpan elapsed)
    {
        Interlocked.Increment(ref _initialized);
        _initializeLatency.Observe(elapsed);
    }

    /// <summary>Records an Initialize callback that threw or timed out.</summary>
    /// <remarks>超时会被宿主当作失败，插件不再参与本次加载。</remarks>
    /// <param name="elapsed">Time spent before the failure.</param>
    public void InitializeFailed(TimeSpan elapsed)
    {
        Interlocked.Increment(ref _initializeFailed);
        _initializeLatency.Observe(elapsed);
    }

    /// <summary>Records a successful Dispose callback.</summary>
    /// <remarks>卸载旧宿主时逐个插件调用。</remarks>
    /// <param name="elapsed">Callback duration.</param>
    public void Disposed(TimeSpan elapsed)
    {
        Interlocked.Increment(ref _disposed);
        _disposeLatency.Observe(elapsed);
    }

    /// <summary>Records a Dispose callback that threw or timed out.</summary>
    /// <remarks>失败不会阻止其余插件继续卸载。</remarks>
    /// <param name="elapsed">Time spent before the failure.</param>
    public void DisposeFailed(TimeSpan elapsed)
    {
        Interlocked.Increment(ref _disposeFailed);
        _disposeLatency.Observe(elapsed);
    }

    /// <summary>Takes an immutable snapshot for the metrics endpoint.</summary>
    /// <remarks>四个计数与两个直方图在同一时刻读取，序列之间可能有纳秒级偏差。</remarks>
    /// <returns>Counts and latency snapshots.</returns>
    public PluginMetricsSnapshot Snapshot() => new(
        Interlocked.Read(ref _initialized),
        Interlocked.Read(ref _initializeFailed),
        Interlocked.Read(ref _disposed),
        Interlocked.Read(ref _disposeFailed),
        _initializeLatency.Snapshot(),
        _disposeLatency.Snapshot());
}

/// <summary>Immutable plugin lifecycle counters and histograms.</summary>
/// <remarks>由 <see cref="PluginMetrics.Snapshot"/> 生成，供 Prometheus 渲染。</remarks>
/// <param name="Initializations">Successful Initialize callbacks.</param>
/// <param name="InitializeFailures">Failed or timed-out Initialize callbacks.</param>
/// <param name="Disposals">Successful Dispose callbacks.</param>
/// <param name="DisposeFailures">Failed or timed-out Dispose callbacks.</param>
/// <param name="InitializeLatency">Initialize durations.</param>
/// <param name="DisposeLatency">Dispose durations.</param>
public sealed record PluginMetricsSnapshot(
    long Initializations,
    long InitializeFailures,
    long Disposals,
    long DisposeFailures,
    LatencySnapshot InitializeLatency,
    LatencySnapshot DisposeLatency);
