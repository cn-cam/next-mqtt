using System.Text.Json;
using System.Text.Json.Serialization;
using NextMqtt.Broker.Options;
using NextMqtt.Broker.Storage;
using NextMqtt.Core.Topics;

namespace NextMqtt.Broker.Security;

/// <summary>One immutable topic ACL rule.</summary>
/// <remarks>
/// 规则按列表顺序求值，第一条匹配的规则决定结果。主题支持
/// <c>${username}</c> 与 <c>${clientid}</c> 占位符。
/// </remarks>
/// <param name="Effect">Allow or deny.</param>
/// <param name="Action">Directions the rule covers.</param>
/// <param name="Topic">Topic filter, with optional placeholders.</param>
/// <param name="Username">Optional username glob.</param>
/// <param name="ClientId">Optional client identifier glob.</param>
public sealed record AclRule(
    AclEffect Effect,
    AclAction Action,
    string Topic,
    string? Username = null,
    string? ClientId = null);

/// <summary>Default policy plus the ordered ACL rule list.</summary>
/// <remarks>整个对象作为一个快照替换，避免读者看到一半更新的规则。</remarks>
/// <param name="DefaultPolicy">Policy used when no rule matches.</param>
/// <param name="Rules">Rules in evaluation order.</param>
public sealed record AclSettings(
    AclDefaultPolicy DefaultPolicy,
    IReadOnlyList<AclRule> Rules)
{
    /// <summary>Projects configured ACL options into the runtime shape.</summary>
    /// <remarks>列表与每条规则都会复制，调用方之后修改配置不会影响快照。</remarks>
    /// <param name="options">Configured ACL rules.</param>
    public static AclSettings FromOptions(AclOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new AclSettings(
            options.DefaultPolicy,
            options.Rules
                .Select(rule => new AclRule(
                    rule.Effect,
                    rule.Action,
                    rule.Topic,
                    rule.Username,
                    rule.ClientId))
                .ToArray());
    }

    /// <summary>Converts the snapshot back into the authorizer's options shape.</summary>
    /// <remarks>每次替换都会重新编译，旧规则不会与新规则混用。</remarks>
    public AclOptions ToOptions() => new()
    {
        DefaultPolicy = DefaultPolicy,
        Rules = Rules
            .Select(rule => new AclRuleOptions
            {
                Effect = rule.Effect,
                Action = rule.Action,
                Topic = rule.Topic,
                Username = rule.Username,
                ClientId = rule.ClientId,
            })
            .ToList(),
    };
}

/// <summary>Persistent, replaceable topic ACL rules.</summary>
/// <remarks>
/// 管理 API 与集群同步都通过 <see cref="Replace"/> 一次替换整套规则。
/// <see cref="Authorizer"/> 始终指向当前完整快照，因此不需要重启。
/// </remarks>
public interface IAclRuleStore
{
    /// <summary>Current default policy and ordered rules.</summary>
    /// <remarks>返回的对象不可变，调用方可以安全持有。</remarks>
    AclSettings Current { get; }

    /// <summary>Authorizer for the current snapshot.</summary>
    /// <remarks>每次读取都返回一个完整、已编译的快照。</remarks>
    ITopicAuthorizer Authorizer { get; }

    /// <summary>True when the backing file was created by this process.</summary>
    /// <remarks>仅用于集群首次加入时从在线节点恢复，已有文件不会被覆盖。</remarks>
    bool IsNew { get; }

    /// <summary>Validates, persists and publishes a new rule set.</summary>
    /// <remarks>验证或写入失败时保留旧规则，异常由调用方处理。</remarks>
    /// <param name="settings">New default policy and rules.</param>
    void Replace(AclSettings settings);
}

/// <summary>JSON-file backed ACL store with an in-memory mode when path is null.</summary>
/// <remarks>
/// 文件格式为 <c>{ formatVersion: 1, defaultPolicy, rules }</c>。首次启动使用
/// <c>Acl</c> 配置播种，之后以文件为准；写入走临时文件替换。
/// </remarks>
public sealed class AclStore : IAclRuleStore
{
    /// <summary>Current on-disk version for the ACL file.</summary>
    private const int FormatVersion = 1;

    /// <summary>Maximum number of rules accepted in one snapshot.</summary>
    /// <remarks>规则按顺序线性求值，上限防止一次请求拖慢所有连接。</remarks>
    private const int MaxRules = 1000;

    /// <summary>Maximum length of a username or client id glob.</summary>
    private const int MaxGlobLength = 1024;

    /// <summary>Serializer settings; camelCase, string enums and null omission.</summary>
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Absolute path, or null for memory-only mode.</summary>
    private readonly string? _path;
    /// <summary>Guards persistence and snapshot replacement.</summary>
    private readonly object _gate = new();
    /// <summary>Current immutable settings snapshot.</summary>
    private AclSettings _settings;
    /// <summary>Authorizer compiled from <see cref="_settings"/>.</summary>
    private ITopicAuthorizer _authorizer;
    /// <summary>1 until the first replacement or until a pre-existing file is loaded.</summary>
    private int _isNew;

    /// <summary>Loads the file or seeds it from the configured ACL rules.</summary>
    /// <remarks>文件损坏、版本过高或规则非法时抛出，避免静默清空访问控制。</remarks>
    /// <param name="path">File path, or null for memory-only.</param>
    /// <param name="seed">Rules used when the file does not exist.</param>
    public AclStore(string? path, AclOptions seed)
    {
        ArgumentNullException.ThrowIfNull(seed);

        _path = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);

        if (_path is not null)
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        if (_path is not null && File.Exists(_path))
        {
            _settings = Load();
            _isNew = 0;
        }
        else
        {
            if (!TryNormalize(AclSettings.FromOptions(seed), out var normalized, out var error))
            {
                throw new ArgumentException(error, nameof(seed));
            }

            _settings = normalized;
            _isNew = 1;

            if (_path is not null)
            {
                Persist(_settings);
            }
        }

        _authorizer = new TopicAuthorizer(_settings.ToOptions());
    }

    /// <summary>Current immutable snapshot.</summary>
    /// <remarks>替换后立即返回新对象。</remarks>
    public AclSettings Current => Volatile.Read(ref _settings);

    /// <summary>Authorizer compiled from the current snapshot.</summary>
    /// <remarks>读取是原子的，检查不会混用两套规则。</remarks>
    public ITopicAuthorizer Authorizer => Volatile.Read(ref _authorizer);

    /// <summary>True until this process replaces the file or loads an existing one.</summary>
    /// <remarks>内存模式始终为 false，因为不存在可恢复的新文件。</remarks>
    public bool IsNew => Volatile.Read(ref _isNew) == 1;

    /// <summary>Validates, persists and atomically publishes a new rule set.</summary>
    /// <remarks>编译在写入前完成；任何一步失败都不会改变当前授权结果。</remarks>
    /// <param name="settings">New default policy and rules.</param>
    public void Replace(AclSettings settings)
    {
        if (!TryNormalize(settings, out var normalized, out var error))
        {
            throw new ArgumentException(error, nameof(settings));
        }

        var authorizer = new TopicAuthorizer(normalized.ToOptions());

        lock (_gate)
        {
            Persist(normalized);
            Volatile.Write(ref _settings, normalized);
            Volatile.Write(ref _authorizer, authorizer);
            Volatile.Write(ref _isNew, 0);
        }
    }

    /// <summary>Validates and copies a snapshot into its canonical form.</summary>
    /// <remarks>主题占位符会先替换为普通字符再按 MQTT 过滤器规则校验。</remarks>
    /// <param name="settings">Candidate settings.</param>
    /// <param name="normalized">Copied settings when validation succeeds.</param>
    /// <param name="error">Human-readable reason when validation fails.</param>
    public static bool TryNormalize(
        AclSettings? settings,
        out AclSettings normalized,
        out string error)
    {
        normalized = new AclSettings(AclDefaultPolicy.Deny, Array.Empty<AclRule>());

        if (settings is null)
        {
            error = "ACL settings must not be null.";
            return false;
        }

        if (!Enum.IsDefined(settings.DefaultPolicy))
        {
            error = "ACL default policy is not valid.";
            return false;
        }

        var rules = settings.Rules ?? Array.Empty<AclRule>();

        if (rules.Count > MaxRules)
        {
            error = $"ACL supports at most {MaxRules} rules.";
            return false;
        }

        var copy = new List<AclRule>(rules.Count);

        foreach (var rule in rules)
        {
            if (rule is null)
            {
                error = "ACL rules must not contain null entries.";
                return false;
            }

            if (!Enum.IsDefined(rule.Effect))
            {
                error = "ACL effect must be allow or deny.";
                return false;
            }

            if (!Enum.IsDefined(rule.Action))
            {
                error = "ACL action must be publish, subscribe or both.";
                return false;
            }

            if (string.IsNullOrEmpty(rule.Topic))
            {
                error = "ACL topic filter must not be empty.";
                return false;
            }

            var expanded = rule.Topic
                .Replace("${username}", "user", StringComparison.Ordinal)
                .Replace("${clientid}", "client", StringComparison.Ordinal);

            if (!MqttTopic.IsValidFilter(expanded, out var topicError))
            {
                error = $"ACL topic filter is invalid: {topicError}";
                return false;
            }

            if (!IsValidGlob(rule.Username) || !IsValidGlob(rule.ClientId))
            {
                error = $"ACL username and client id globs must be at most {MaxGlobLength} characters without control characters.";
                return false;
            }

            copy.Add(rule with { Topic = rule.Topic });
        }

        normalized = new AclSettings(settings.DefaultPolicy, copy.ToArray());
        error = string.Empty;
        return true;
    }

    /// <summary>Rejects overlong or control-character globs; null and empty are allowed.</summary>
    private static bool IsValidGlob(string? value)
        => value is null
           || (value.Length <= MaxGlobLength && !value.Any(char.IsControl));

    /// <summary>Loads and validates the versioned ACL file.</summary>
    /// <remarks>更高版本会被拒绝，避免旧构建覆盖新字段。</remarks>
    private AclSettings Load()
    {
        var json = File.ReadAllText(_path!);
        var file = JsonSerializer.Deserialize<AclFile>(json, Options)
            ?? throw new InvalidDataException($"ACL file '{_path}' is empty or invalid.");

        if (file.FormatVersion > FormatVersion)
        {
            throw new StorageFormatVersionException(
                "nextmqtt.acl",
                file.FormatVersion,
                FormatVersion,
                _path!);
        }

        var candidate = new AclSettings(
            file.DefaultPolicy,
            file.Rules.Select(rule => new AclRule(
                rule.Effect,
                rule.Action,
                rule.Topic,
                rule.Username,
                rule.ClientId)).ToArray());

        if (!TryNormalize(candidate, out var normalized, out var error))
        {
            throw new InvalidDataException($"ACL file '{_path}' is invalid: {error}");
        }

        return normalized;
    }

    /// <summary>Writes one snapshot through a temporary sibling.</summary>
    /// <remarks>内存模式不落盘；文件模式先写临时文件再替换。</remarks>
    private void Persist(AclSettings settings)
    {
        if (_path is null)
        {
            return;
        }

        var file = new AclFile
        {
            FormatVersion = FormatVersion,
            DefaultPolicy = settings.DefaultPolicy,
            Rules = settings.Rules
                .Select(rule => new AclRule(
                    rule.Effect,
                    rule.Action,
                    rule.Topic,
                    rule.Username,
                    rule.ClientId))
                .ToList(),
        };

        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(file, Options));
        File.Move(temporary, _path, overwrite: true);
    }

    /// <summary>Versioned envelope stored in the JSON file.</summary>
    private sealed class AclFile
    {
        /// <summary>On-disk format version.</summary>
        public int FormatVersion { get; set; } = 1;

        /// <summary>Policy used when no rule matches.</summary>
        public AclDefaultPolicy DefaultPolicy { get; set; } = AclDefaultPolicy.Deny;

        /// <summary>Ordered rules.</summary>
        public List<AclRule> Rules { get; set; } = [];
    }
}

/// <summary>Authorizer that follows the current snapshot of an ACL store.</summary>
/// <remarks>
/// 这个包装器本身不持有规则，插件热重载时可以安全地把它作为内置授权器恢复。
/// </remarks>
public sealed class StoreTopicAuthorizer : ITopicAuthorizer
{
    /// <summary>Store whose current snapshot is used.</summary>
    private readonly IAclRuleStore _store;

    /// <summary>Wraps the given store.</summary>
    /// <remarks>只保存引用，不复制规则；每次检查都读取存储的当前快照。</remarks>
    /// <param name="store">Persistent ACL rule store.</param>
    public StoreTopicAuthorizer(IAclRuleStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>Delegates publish checks to the current snapshot.</summary>
    /// <remarks>替换规则后，下一次调用立即使用新快照。</remarks>
    /// <param name="principal">Authenticated identity.</param>
    /// <param name="topic">Concrete topic name.</param>
    public bool CanPublish(ClientPrincipal principal, string topic)
        => _store.Authorizer.CanPublish(principal, topic);

    /// <summary>Delegates subscribe checks to the current snapshot.</summary>
    /// <remarks>共享订阅前缀会先由内部授权器展开，再按当前规则判断。</remarks>
    /// <param name="principal">Authenticated identity.</param>
    /// <param name="filter">Requested filter.</param>
    public bool CanSubscribe(ClientPrincipal principal, string filter)
        => _store.Authorizer.CanSubscribe(principal, filter);
}
