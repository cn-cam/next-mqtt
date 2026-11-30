using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NextMqtt.Broker.Diagnostics;
using NextMqtt.Server.Options;

namespace NextMqtt.Server.Diagnostics;

/// <summary>Copies the fields of one stopped activity into plain values.</summary>
/// <remarks>在回调里复制，避免持有 Activity 引用或依赖其生命周期。</remarks>
/// <param name="TraceId">32 hex characters.</param>
/// <param name="SpanId">16 hex characters.</param>
/// <param name="ParentSpanId">Parent span, or null for a root span.</param>
/// <param name="Name">Span name.</param>
/// <param name="Kind">OTLP span kind (1 internal, 2 server, 3 client, 4 producer, 5 consumer).</param>
/// <param name="StartUnixNano">Start timestamp in Unix nanoseconds.</param>
/// <param name="EndUnixNano">End timestamp in Unix nanoseconds.</param>
/// <param name="Tags">Attributes copied from the activity.</param>
/// <param name="Status">Activity status code.</param>
/// <param name="StatusDescription">Optional status message.</param>
internal sealed record SpanData(
    string TraceId,
    string SpanId,
    string? ParentSpanId,
    string Name,
    int Kind,
    long StartUnixNano,
    long EndUnixNano,
    IReadOnlyList<KeyValuePair<string, object?>> Tags,
    ActivityStatusCode Status,
    string? StatusDescription);

/// <summary>Renders spans as OTLP/HTTP JSON without the OpenTelemetry SDK.</summary>
/// <remarks>
/// 字段名遵循 OTLP JSON 映射；int64 以字符串输出，状态码 0/1/2 与规范一致。
/// 这是对外契约，采集器按它解析。
/// </remarks>
internal static class OtlpSpanSerializer
{
    /// <summary>Omits null fields such as <c>parentSpanId</c>.</summary>
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Serializes one batch as an OTLP <c>resourceSpans</c> document.</summary>
    /// <remarks>同一批只包含一个 resource 与一个 instrumentation scope。</remarks>
    /// <param name="spans">Spans captured from the listener.</param>
    /// <param name="serviceName">Value of <c>service.name</c>.</param>
    /// <param name="scopeName">Instrumentation scope name.</param>
    /// <param name="scopeVersion">Instrumentation scope version.</param>
    /// <returns>UTF-8 JSON text ready for a POST body.</returns>
    public static string Serialize(
        IReadOnlyCollection<SpanData> spans,
        string serviceName,
        string scopeName,
        string scopeVersion)
    {
        var payload = new
        {
            resourceSpans = new[]
            {
                new
                {
                    resource = new
                    {
                        attributes = new object[]
                        {
                            Attribute("service.name", serviceName),
                            Attribute("service.version", scopeVersion),
                        },
                    },
                    scopeSpans = new[]
                    {
                        new
                        {
                            scope = new { name = scopeName, version = scopeVersion },
                            spans = spans.Select(Span).ToArray(),
                        },
                    },
                },
            },
        };

        return JsonSerializer.Serialize(payload, Options);
    }

    /// <summary>Projects one span into the OTLP shape.</summary>
    /// <remarks>空标签列表也输出空数组，保持结构稳定。</remarks>
    /// <param name="span">Span to project.</param>
    private static object Span(SpanData span)
    {
        var status = new Dictionary<string, object>
        {
            ["code"] = (int)span.Status,
        };

        if (span.StatusDescription is { Length: > 0 } description)
        {
            status["message"] = description;
        }

        return new
        {
            traceId = span.TraceId,
            spanId = span.SpanId,
            parentSpanId = span.ParentSpanId,
            name = span.Name,
            kind = span.Kind,
            startTimeUnixNano = span.StartUnixNano.ToString(CultureInfo.InvariantCulture),
            endTimeUnixNano = span.EndUnixNano.ToString(CultureInfo.InvariantCulture),
            attributes = span.Tags.Select(tag => Attribute(tag.Key, tag.Value)).ToArray(),
            status,
        };
    }

    /// <summary>Builds one OTLP key/value attribute.</summary>
    /// <remarks>复杂值降级为字符串，避免把任意对象引用写进导出。</remarks>
    /// <param name="key">Attribute name.</param>
    /// <param name="value">Attribute value.</param>
    private static object Attribute(string key, object? value)
    {
        var any = value switch
        {
            null => new Dictionary<string, object>(),
            string text => new Dictionary<string, object> { ["stringValue"] = text },
            bool flag => new Dictionary<string, object> { ["boolValue"] = flag },
            byte number => Int(number),
            sbyte number => Int(number),
            short number => Int(number),
            ushort number => Int(number),
            int number => Int(number),
            uint number => Int(number),
            long number => Int(number),
            ulong number => Int(unchecked((long)number)),
            float number => Double(number),
            double number => Double(number),
            decimal number => Double((double)number),
            _ => new Dictionary<string, object> { ["stringValue"] = value.ToString() ?? string.Empty },
        };

        return new Dictionary<string, object>
        {
            ["key"] = key,
            ["value"] = any,
        };
    }

    /// <summary>Wraps an integer as an OTLP int64 string.</summary>
    /// <param name="value">Numeric value.</param>
    private static Dictionary<string, object> Int(long value)
        => new() { ["intValue"] = value.ToString(CultureInfo.InvariantCulture) };

    /// <summary>Wraps a floating point value as an OTLP double.</summary>
    /// <param name="value">Numeric value.</param>
    private static Dictionary<string, object> Double(double value)
        => new() { ["doubleValue"] = value };
}

/// <summary>Batches recorded spans and posts them to an OTLP/HTTP endpoint.</summary>
/// <remarks>
/// 只在 <see cref="TracingOptions.Enabled"/> 时注册。队列有界，采集器慢时丢弃跨度而不是
/// 阻塞 publisher；导出失败只记录日志，下一批继续。
/// </remarks>
internal sealed class OtlpTraceExporter : BackgroundService
{
    /// <summary>Settings copied at construction.</summary>
    private readonly TracingOptions _options;
    /// <summary>Logger for export failures and dropped spans.</summary>
    private readonly ILogger<OtlpTraceExporter> _logger;
    /// <summary>HTTP client with a short timeout so a hung collector is abandoned.</summary>
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    /// <summary>Bounded queue shared with the activity listener.</summary>
    private readonly Channel<SpanData> _queue;
    /// <summary>Listener registered while the service runs.</summary>
    private ActivityListener? _listener;
    /// <summary>Spans dropped because the queue was full.</summary>
    private long _dropped;

    /// <summary>Creates the exporter; the listener starts in <see cref="ExecuteAsync"/>.</summary>
    /// <param name="options">Tracing settings.</param>
    /// <param name="logger">Logger for export failures.</param>
    public OtlpTraceExporter(TracingOptions options, ILogger<OtlpTraceExporter> logger)
    {
        _options = options;
        _logger = logger;
        _queue = Channel.CreateBounded<SpanData>(new BoundedChannelOptions(Math.Max(1, options.MaxQueue))
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
        });
    }

    /// <summary>Registers the listener and exports until shutdown.</summary>
    /// <remarks>停止时再排空一次队列，进程退出前尽量送出最后一批。</remarks>
    /// <param name="stoppingToken">Cancels the export loop.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == BrokerTracing.SourceName,
            Sample = Sample,
            SampleUsingParentId = SampleUsingParentId,
            ActivityStopped = OnStopped,
        };

        ActivitySource.AddActivityListener(_listener);

        _logger.LogInformation(
            "OTLP trace export enabled: {Endpoint} (service {Service}, sample {Ratio})",
            _options.Endpoint,
            _options.ServiceName,
            _options.SampleRatio);

        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.ExportIntervalSeconds));
        var batch = new List<SpanData>(Math.Max(1, _options.MaxBatchSize));

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(interval, stoppingToken).ConfigureAwait(false);
                await DrainAsync(batch, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
        finally
        {
            _listener.Dispose();

            // Leave at most two seconds for the final batch so shutdown still
            // respects the host drain timeout when the collector is unreachable.
            using var flush = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await DrainAsync(batch, flush.Token).ConfigureAwait(false);
        }
    }

    /// <summary>Releases the HTTP client after the loop stops.</summary>
    /// <remarks>由宿主在停止后台服务后调用。</remarks>
    public override void Dispose()
    {
        _http.Dispose();
        base.Dispose();
    }

    /// <summary>Sends queued spans in bounded batches.</summary>
    /// <remarks>导出失败只记录，不重新入队，避免慢采集器放大内存占用。</remarks>
    /// <param name="batch">Reusable buffer.</param>
    /// <param name="cancellationToken">Cancels the export.</param>
    private async Task DrainAsync(List<SpanData> batch, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            batch.Clear();

            while (batch.Count < _options.MaxBatchSize && _queue.Reader.TryRead(out var span))
            {
                batch.Add(span);
            }

            if (batch.Count == 0)
            {
                return;
            }

            await ExportAsync(batch, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Posts one batch as OTLP/HTTP JSON.</summary>
    /// <param name="batch">Spans to export.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    private async Task ExportAsync(List<SpanData> batch, CancellationToken cancellationToken)
    {
        var json = OtlpSpanSerializer.Serialize(
            batch,
            _options.ServiceName,
            BrokerTracing.SourceName,
            BrokerTracing.Source.Version ?? "0.0.0");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };

            foreach (var header in _options.Headers)
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "OTLP export failed with HTTP {Status} for {Count} span(s)",
                    (int)response.StatusCode,
                    batch.Count);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "OTLP export to {Endpoint} failed; dropping {Count} span(s)", _options.Endpoint, batch.Count);
        }
    }

    /// <summary>Applies the configured ratio to a root trace id.</summary>
    /// <param name="options">Creation options supplied by the runtime.</param>
    private ActivitySamplingResult Sample(ref ActivityCreationOptions<ActivityContext> options)
        => Decide(options.TraceId.ToHexString());

    /// <summary>Applies the same ratio to a child using its parent id.</summary>
    /// <param name="options">Creation options supplied by the runtime.</param>
    private ActivitySamplingResult SampleUsingParentId(ref ActivityCreationOptions<string> options)
    {
        var parent = options.Parent;

        // W3C traceparent: 00-<32 hex trace id>-<16 hex span id>-<flags>.
        if (parent.Length >= 36
            && parent[2] == '-'
            && parent[35] == '-')
        {
            return Decide(parent.Substring(3, 32));
        }

        return Decide(parent);
    }

    /// <summary>Stable sampling decision shared by every span in one trace.</summary>
    /// <remarks>用 trace id 的 FNV-1a 值取模，比例变化时不需要重算已有 trace。</remarks>
    /// <param name="traceId">Hex trace id.</param>
    private ActivitySamplingResult Decide(string traceId)
    {
        if (_options.SampleRatio <= 0)
        {
            return ActivitySamplingResult.PropagationData;
        }

        if (_options.SampleRatio >= 1)
        {
            return ActivitySamplingResult.AllDataAndRecorded;
        }

        var hash = 2166136261u;

        foreach (var character in traceId)
        {
            hash ^= character;
            hash *= 16777619u;
        }

        var threshold = (uint)Math.Clamp(_options.SampleRatio * 10_000, 0, 10_000);
        return hash % 10_000 < threshold
            ? ActivitySamplingResult.AllDataAndRecorded
            : ActivitySamplingResult.PropagationData;
    }

    /// <summary>Copies a recorded activity into the queue.</summary>
    /// <param name="activity">Activity that just stopped.</param>
    private void OnStopped(Activity activity)
    {
        if (!activity.Recorded || activity.Source.Name != BrokerTracing.SourceName)
        {
            return;
        }

        var start = ToUnixNano(activity.StartTimeUtc);
        var span = new SpanData(
            activity.TraceId.ToHexString(),
            activity.SpanId.ToHexString(),
            activity.ParentSpanId == default ? null : activity.ParentSpanId.ToHexString(),
            activity.DisplayName,
            Kind(activity.Kind),
            start,
            start + (activity.Duration.Ticks * 100),
            activity.TagObjects.ToList(),
            activity.Status,
            activity.StatusDescription);

        if (!_queue.Writer.TryWrite(span))
        {
            var dropped = Interlocked.Increment(ref _dropped);

            if (dropped % 1000 == 1)
            {
                _logger.LogWarning("Trace queue is full; dropped {Count} span(s) so far", dropped);
            }
        }
    }

    /// <summary>Converts a UTC timestamp to Unix nanoseconds.</summary>
    /// <param name="value">Timestamp to convert.</param>
    private static long ToUnixNano(DateTime value)
        => (value.ToUniversalTime().Ticks - DateTime.UnixEpoch.Ticks) * 100;

    /// <summary>Maps <see cref="ActivityKind"/> to the OTLP enum.</summary>
    /// <remarks>OTLP 的 Internal 是 1，而 .NET 的 Internal 是 0，不能直接强转。</remarks>
    /// <param name="kind">Activity kind.</param>
    private static int Kind(ActivityKind kind) => kind switch
    {
        ActivityKind.Server => 2,
        ActivityKind.Client => 3,
        ActivityKind.Producer => 4,
        ActivityKind.Consumer => 5,
        _ => 1,
    };
}
