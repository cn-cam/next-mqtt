using System.Diagnostics;

namespace NextMqtt.Broker.Diagnostics;

/// <summary>Single entry point for broker trace spans.</summary>
/// <remarks>
/// 没有监听器时 <see cref="ActivitySource.StartActivity(string, ActivityKind)"/> 返回 null，
/// 调用点不需要判断追踪是否开启。跨度名与标签是对外契约，改名会影响面板。
/// </remarks>
public static class BrokerTracing
{
    /// <summary>Source name used by the exporter and by collectors.</summary>
    /// <remarks>与 ADR 0010 一起发布，改名需要同步仪表盘与告警。</remarks>
    public const string SourceName = "NextMqtt.Broker";

    /// <summary>Shared source for CONNECT, publish, delivery and cluster spans.</summary>
    /// <remarks>静态实例随进程存活；关闭追踪时不会产生 Activity。</remarks>
    public static readonly ActivitySource Source = new(SourceName, Version);

    /// <summary>Broker assembly version, used as the instrumentation scope version.</summary>
    /// <remarks>只用于展示，不参与采样或解析。</remarks>
    private static string Version =>
        typeof(BrokerTracing).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    /// <summary>Marks a span as failed with a short machine-readable reason.</summary>
    /// <remarks>丢弃与拒绝路径调用，消息保持简短，避免把大对象写进 span。</remarks>
    /// <param name="activity">Span to update; null is ignored.</param>
    /// <param name="reason">Short reason such as <c>policy</c> or <c>expired</c>.</param>
    public static void Fail(Activity? activity, string reason)
        => activity?.SetStatus(ActivityStatusCode.Error, reason);
}
