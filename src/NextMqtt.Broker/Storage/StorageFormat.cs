namespace NextMqtt.Broker.Storage;

/// <summary>Format identifiers and the version this build can read and write.</summary>
/// <remarks>
/// 文件版本从 2 开始；没有版本标记的旧文件按 1 处理。读到更高版本时拒绝启动，
/// 避免降级后的旧进程用不完整的数据覆盖文件。
/// </remarks>
internal static class StorageFormat
{
    /// <summary>Highest on-disk format version this build understands.</summary>
    internal const int CurrentVersion = 2;

    /// <summary>Marker written in the first line of a retained journal.</summary>
    internal const string RetainedKind = "nextmqtt.retained";

    /// <summary>Marker stored on every persisted session record.</summary>
    internal const string SessionsKind = "nextmqtt.sessions";

    /// <summary>Marker stored on every persisted session replica.</summary>
    internal const string ReplicasKind = "nextmqtt.replicas";

    /// <summary>Throws when a file was written by a newer build.</summary>
    /// <remarks>调用方不要吞掉这个异常：继续运行可能覆盖无法理解的数据。</remarks>
    /// <param name="kind">Format marker, for example <see cref="RetainedKind"/>.</param>
    /// <param name="found">Version read from the file.</param>
    /// <param name="path">File being read, included in the message.</param>
    internal static void EnsureSupported(string kind, int found, string path)
    {
        if (found > CurrentVersion)
        {
            throw new StorageFormatVersionException(kind, found, CurrentVersion, path);
        }
    }
}

/// <summary>Raised when a data file was written by a newer NextMQTT format.</summary>
/// <remarks>
/// 这是拒绝启动而不是跳过文件：旧进程读不懂新字段，若继续运行会在下一次写入时
/// 覆盖掉新数据。升级到对应版本即可恢复。
/// </remarks>
public sealed class StorageFormatVersionException : Exception
{
    /// <summary>Creates the exception with the file, found and supported versions.</summary>
    /// <remarks>消息包含格式名与路径，便于直接从启动日志定位文件。</remarks>
    /// <param name="kind">Format marker from the file.</param>
    /// <param name="found">Version found in the file.</param>
    /// <param name="supported">Highest version this build supports.</param>
    /// <param name="path">Absolute path of the file.</param>
    public StorageFormatVersionException(string kind, int found, int supported, string path)
        : base(
            $"The {kind} file '{path}' uses format version {found}, but this build supports " +
            $"up to version {supported}. Upgrade NextMQTT before using this data directory.")
    {
        Kind = kind;
        FoundVersion = found;
        SupportedVersion = supported;
        FilePath = path;
    }

    /// <summary>Format marker read from the file.</summary>
    /// <remarks>用于日志与测试区分 retained、sessions 和 replicas。</remarks>
    public string Kind { get; }

    /// <summary>Version found in the file.</summary>
    /// <remarks>大于 <see cref="SupportedVersion"/> 时才会抛出。</remarks>
    public int FoundVersion { get; }

    /// <summary>Highest version this build supports.</summary>
    /// <remarks>与当前发布版本一起增长。</remarks>
    public int SupportedVersion { get; }

    /// <summary>Absolute path of the rejected file.</summary>
    /// <remarks>消息里也包含同一路径，便于直接定位。</remarks>
    public string FilePath { get; }
}
