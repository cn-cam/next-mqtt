namespace NextMqtt.Server.Options;

/// <summary>OTLP/HTTP trace export settings.</summary>
/// <remarks>
/// 默认关闭；开启后只导出 Broker 自己创建的跨度，不引入 OpenTelemetry SDK（ADR 0010）。
/// 采集器必须支持 OTLP/HTTP JSON。
/// </remarks>
public sealed class TracingOptions
{
    /// <summary>Configuration section name.</summary>
    /// <remarks>环境变量使用 <c>NEXTMQTT_TRACING__</c> 前缀。</remarks>
    public const string SectionName = "Tracing";

    /// <summary>Enables the activity listener and the exporter.</summary>
    /// <remarks>关闭时 <c>StartActivity</c> 直接返回 null，不产生额外开销。</remarks>
    public bool Enabled { get; set; }

    /// <summary>OTLP/HTTP traces endpoint.</summary>
    /// <remarks>默认指向本地 OpenTelemetry Collector 的 4318 端口。</remarks>
    public string Endpoint { get; set; } = "http://localhost:4318/v1/traces";

    /// <summary>Value of the <c>service.name</c> resource attribute.</summary>
    /// <remarks>建议在集群里各节点使用同一服务名，用 <c>node.id</c> 标签区分。</remarks>
    public string ServiceName { get; set; } = "nextmqtt";

    /// <summary>Head-based sampling ratio between 0 and 1.</summary>
    /// <remarks>按 trace id 稳定采样；未采样的 trace 仍传播上下文但不导出。</remarks>
    public double SampleRatio { get; set; } = 1.0;

    /// <summary>Seconds between export attempts.</summary>
    /// <remarks>最小 1 秒；关闭时忽略。</remarks>
    public int ExportIntervalSeconds { get; set; } = 5;

    /// <summary>Maximum spans per exported request.</summary>
    /// <remarks>批次越小，请求越频繁；默认 512。</remarks>
    public int MaxBatchSize { get; set; } = 512;

    /// <summary>Bounded in-memory span queue.</summary>
    /// <remarks>队列满时丢弃新跨度，绝不阻塞发布路径。</remarks>
    public int MaxQueue { get; set; } = 4096;

    /// <summary>Extra HTTP headers sent with every export.</summary>
    /// <remarks>用于采集器要求的认证头；值不要写进日志。</remarks>
    public Dictionary<string, string> Headers { get; set; } = [];
}
