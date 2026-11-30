using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NextMqtt.Broker.Security;

namespace NextMqtt.Broker.Integrations;

/// <summary>External plugin loading settings.</summary>
/// <remarks>插件与 Broker 同进程、同权限，这里不做沙箱。</remarks>
public sealed class PluginOptions
{
    /// <summary>Configuration section name (<c>Plugins</c>).</summary>
    /// <remarks>环境变量前缀 NEXTMQTT_PLUGINS__。</remarks>
    public const string SectionName = "Plugins";

    /// <summary>Load plugins at startup.</summary>
    /// <remarks>关闭时完全不扫描目录，配好的类型名也不会生效。</remarks>
    public bool Enabled { get; set; }

    /// <summary>Directory scanned for plugin assemblies and their manifests.</summary>
    /// <remarks>递归查找 plugin.json；相对路径按进程工作目录解析。</remarks>
    public string Directory { get; set; } = "plugins";

    /// <summary>Full type name of the authenticator plugin to use, when any.</summary>
    /// <remarks>留空则取第一个实现认证契约的类型。</remarks>
    public string? Authenticator { get; set; }

    /// <summary>Full type name of the authorizer plugin to use, when any.</summary>
    /// <remarks>同上；类型名区分大小写。</remarks>
    public string? Authorizer { get; set; }

    /// <summary>Seconds allowed for one plugin Initialize or Dispose callback.</summary>
    /// <remarks>
    /// 超时视为该插件加载/卸载失败。同步回调无法强制中止，插件必须自己快速返回；
    /// 0 表示不设超时（仅用于本机调试）。
    /// </remarks>
    public int LifecycleTimeoutSeconds { get; set; } = 10;
}

/// <summary>A plugin assembly that passed manifest validation.</summary>
/// <remarks>只有清单完整且契约版本匹配的才会出现在这里。</remarks>
/// <param name="Name">Manifest name.</param>
/// <param name="Version">Manifest version.</param>
/// <param name="Directory">Folder the assembly was loaded from.</param>
/// <param name="Assembly">Loaded assembly.</param>
public sealed record LoadedPlugin(string Name, string Version, string Directory, Assembly Assembly);

/// <summary>
/// Loads first-party plugins from a directory into a collectible load context.
/// </summary>
/// <remarks>
/// 插件运行在 Broker 进程内，拥有与 Broker 相同的权限；这里只做加载与隔离，
/// 不声称沙箱。契约程序集与宿主共享，避免同一接口出现两份类型身份。
/// </remarks>
public sealed class PluginHost : IDisposable
{
    /// <summary>Contract version this host accepts.</summary>
    /// <remarks>清单里的版本必须完全相等，不做兼容范围。</remarks>
    public const int ContractVersion = 1;

    /// <summary>Load contexts, kept so they can be unloaded later.</summary>
    private readonly List<PluginLoadContext> _contexts = [];
    /// <summary>Plugins that loaded successfully.</summary>
    private readonly List<LoadedPlugin> _plugins = [];
    /// <summary>Objects created from plugin assemblies, searched by contract type.</summary>
    private readonly List<object> _instances = [];
    /// <summary>Logger for rejected plugins and lifecycle timeouts.</summary>
    private readonly ILogger _logger;
    /// <summary>Upper bound for one lifecycle callback; zero disables it.</summary>
    private readonly TimeSpan _lifecycleTimeout;
    /// <summary>Shared counters written by every host in the process.</summary>
    private readonly PluginMetrics? _metrics;

    /// <summary>Assemblies whose types must stay identical to the host's.</summary>
    /// <remarks>契约程序集必须共享，否则插件实现的接口在宿主看来是另一个类型。</remarks>
    private static readonly Assembly[] SharedAssemblies =
    [
        typeof(PluginHost).Assembly,
        typeof(Core.Protocol.MqttProtocolVersion).Assembly,
    ];

    /// <summary>Creates an empty host bound to the current options.</summary>
    /// <param name="options">Plugin settings, including the lifecycle timeout.</param>
    /// <param name="logger">Logger for rejected plugins and timeouts.</param>
    /// <param name="metrics">Optional lifecycle counters shared by the process.</param>
    private PluginHost(PluginOptions options, ILogger logger, PluginMetrics? metrics = null)
    {
        _logger = logger;
        _lifecycleTimeout = TimeSpan.FromSeconds(Math.Max(0, options.LifecycleTimeoutSeconds));
        _metrics = metrics;
    }

    /// <summary>Plugins that were loaded successfully.</summary>
    /// <remarks>加载失败的不会出现在列表里，只留日志。</remarks>
    public IReadOnlyList<LoadedPlugin> Plugins => _plugins;

    /// <summary>Instances created from plugin assemblies.</summary>
    /// <remarks>每个公开无参类型一个实例，按程序集顺序排列。</remarks>
    public IReadOnlyList<object> Instances => _instances;

    /// <summary>Scans a directory and loads every valid plugin, skipping failures.</summary>
    /// <remarks>启动路径使用这个宽松版本：单个插件失败只跳过它，其余继续加载。</remarks>
    /// <param name="options">Directory and enable flag.</param>
    /// <param name="logger">Logger for rejected plugins.</param>
    /// <param name="metrics">Optional lifecycle counters shared by the process.</param>
    /// <returns>Host with whatever loaded successfully.</returns>
    public static PluginHost Load(PluginOptions options, ILogger logger, PluginMetrics? metrics = null)
        => LoadCore(options, logger, strict: false, metrics, out _)
            ?? new PluginHost(options, logger, metrics);

    /// <summary>Loads every plugin, aborting and rolling back on the first failure.</summary>
    /// <remarks>
    /// 热加载使用严格版本：清单、契约版本、程序集或初始化任一失败，都释放本次已加载的
    /// 上下文并返回 false，调用方可以继续使用旧宿主。
    /// </remarks>
    /// <param name="options">Directory and enable flag.</param>
    /// <param name="logger">Logger for rejected plugins and timeouts.</param>
    /// <param name="host">Loaded host on success, otherwise null.</param>
    /// <param name="error">Failure reason, or null on success.</param>
    /// <param name="metrics">Optional lifecycle counters shared by the process.</param>
    /// <returns><c>true</c> when every discovered plugin loaded.</returns>
    public static bool TryLoad(
        PluginOptions options,
        ILogger logger,
        out PluginHost? host,
        out string? error,
        PluginMetrics? metrics = null)
    {
        host = LoadCore(options, logger, strict: true, metrics, out error);
        return host is not null;
    }

    /// <summary>Shared loader for the lenient and strict paths.</summary>
    /// <remarks>严格模式下任何失败都会释放已加载的上下文并返回 null。</remarks>
    /// <param name="options">Directory and enable flag.</param>
    /// <param name="logger">Logger for rejected plugins.</param>
    /// <param name="strict">Whether the first failure aborts the load.</param>
    /// <param name="metrics">Optional lifecycle counters shared by the process.</param>
    /// <param name="error">Failure reason when strict loading fails.</param>
    private static PluginHost? LoadCore(
        PluginOptions options,
        ILogger logger,
        bool strict,
        PluginMetrics? metrics,
        out string? error)
    {
        error = null;
        var host = new PluginHost(options, logger, metrics);

        if (!options.Enabled)
        {
            return host;
        }

        var directory = Path.GetFullPath(options.Directory);

        if (!System.IO.Directory.Exists(directory))
        {
            if (strict)
            {
                error = $"Plugin directory {directory} does not exist.";
                host.Dispose();
                return null;
            }

            logger.LogWarning("Plugin directory {Directory} does not exist", directory);
            return host;
        }

        try
        {
            foreach (var manifestPath in System.IO.Directory.EnumerateFiles(
                directory,
                "plugin.json",
                SearchOption.AllDirectories))
            {
                host.LoadManifest(manifestPath, strict);
            }

            return host;
        }
        catch (PluginLoadException ex)
        {
            error = ex.Message;
            host.Dispose();
            return null;
        }
    }

    /// <summary>Loads one manifest and its instances.</summary>
    /// <remarks>宽松模式记录并跳过；严格模式抛出 <see cref="PluginLoadException"/>。</remarks>
    /// <param name="manifestPath">Path to plugin.json.</param>
    /// <param name="strict">Whether failures abort the load.</param>
    private void LoadManifest(string manifestPath, bool strict)
    {
        var folder = Path.GetDirectoryName(manifestPath)!;

        try
        {
            var manifest = JsonSerializer.Deserialize<Manifest>(
                File.ReadAllText(manifestPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (manifest is null || string.IsNullOrWhiteSpace(manifest.EntryAssembly))
            {
                Reject($"Ignoring {manifestPath}: no entryAssembly", null, strict);
                return;
            }

            if (manifest.ContractVersion != ContractVersion)
            {
                Reject(
                    $"Ignoring plugin {manifest.Name}: contract version {manifest.ContractVersion} is not supported",
                    null,
                    strict);
                return;
            }

            var assemblyPath = Path.Combine(folder, manifest.EntryAssembly);

            if (!File.Exists(assemblyPath))
            {
                Reject(
                    $"Ignoring plugin {manifest.Name}: {manifest.EntryAssembly} not found",
                    null,
                    strict);
                return;
            }

            var context = new PluginLoadContext(assemblyPath, SharedAssemblies);
            var assembly = context.LoadFromAssemblyPath(assemblyPath);
            var pluginName = manifest.Name ?? Path.GetFileNameWithoutExtension(assemblyPath);

            _contexts.Add(context);
            _plugins.Add(new LoadedPlugin(
                pluginName,
                manifest.Version ?? "0.0.0",
                folder,
                assembly));

            foreach (var instance in CreateInstances(assembly, _logger))
            {
                if (instance is IPluginLifecycle lifecycle)
                {
                    var started = Stopwatch.GetTimestamp();

                    try
                    {
                        RunLifecycle(
                            () => lifecycle.Initialize(new PluginContext(folder, ContractVersion)),
                            pluginName,
                            "Initialize");
                        _metrics?.Initialized(Stopwatch.GetElapsedTime(started));
                    }
                    catch (Exception ex)
                    {
                        _metrics?.InitializeFailed(Stopwatch.GetElapsedTime(started));
                        // A timed-out callback may still be running; the context is
                        // unloaded by the caller, so the plugin cannot be used again.
                        Reject(
                            $"Plugin {pluginName} failed to initialise: {ex.Message}",
                            ex,
                            strict);
                        continue;
                    }
                }

                _instances.Add(instance);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or BadImageFormatException)
        {
            Reject($"Failed to load plugin from {manifestPath}: {ex.Message}", ex, strict);
        }
    }

    /// <summary>Reports a plugin failure, or throws when strict loading is on.</summary>
    /// <remarks>严格模式由调用方统一释放本次已加载的宿主。</remarks>
    /// <param name="message">Failure description.</param>
    /// <param name="exception">Underlying exception, when any.</param>
    /// <param name="strict">Whether to abort the load.</param>
    private void Reject(string message, Exception? exception, bool strict)
    {
        if (strict)
        {
            throw new PluginLoadException(message, exception);
        }

        _logger.LogWarning(exception, "{Message}", message);
    }

    /// <summary>Runs one lifecycle callback with the configured timeout.</summary>
    /// <remarks>同步回调无法中止；超时后后台任务仍可能继续，插件必须自行返回。</remarks>
    /// <param name="action">Callback to run.</param>
    /// <param name="plugin">Plugin name, used in the error.</param>
    /// <param name="phase">Initialize or Dispose.</param>
    private void RunLifecycle(Action action, string plugin, string phase)
    {
        if (_lifecycleTimeout <= TimeSpan.Zero)
        {
            action();
            return;
        }

        var task = Task.Run(action);

        if (!task.Wait(_lifecycleTimeout))
        {
            throw new TimeoutException(
                $"{plugin} {phase} exceeded {_lifecycleTimeout.TotalSeconds:0} s.");
        }

        task.GetAwaiter().GetResult();
    }

    /// <summary>Finds a loaded authenticator by full type name.</summary>
    /// <remarks>找不到返回 null，调用方回退到内置认证。</remarks>
    /// <param name="typeName">Configured type name, or null.</param>
    public IClientAuthenticator? FindAuthenticator(string? typeName)
        => Find<IClientAuthenticator>(typeName);

    /// <summary>Finds a loaded authorizer by full type name.</summary>
    /// <remarks>同上，回退到配置里的 ACL。</remarks>
    /// <param name="typeName">Configured type name, or null.</param>
    public ITopicAuthorizer? FindAuthorizer(string? typeName)
        => Find<ITopicAuthorizer>(typeName);

    /// <summary>Disposes lifecycle plugins, then unloads every context.</summary>
    /// <remarks>
    /// 实现了 <see cref="IPluginLifecycle"/> 的实例先收到 Dispose，再卸载上下文，
    /// 这样插件可以释放文件、线程与套接字；其余实例保持原有行为。
    /// </remarks>
    public void Dispose()
    {
        foreach (var instance in _instances)
        {
            if (instance is IPluginLifecycle lifecycle)
            {
                var name = instance.GetType().FullName ?? instance.GetType().Name;
                var started = Stopwatch.GetTimestamp();

                try
                {
                    RunLifecycle(lifecycle.Dispose, name, "Dispose");
                    _metrics?.Disposed(Stopwatch.GetElapsedTime(started));
                }
                catch (Exception ex)
                {
                    _metrics?.DisposeFailed(Stopwatch.GetElapsedTime(started));
                    _logger.LogWarning(ex, "Plugin {Plugin} Dispose failed", name);
                }
            }
        }

        foreach (var context in _contexts)
        {
            context.Unload();
        }

        _contexts.Clear();
        _instances.Clear();
        _plugins.Clear();
    }

    /// <summary>Searches instances of a contract type by full name.</summary>
    /// <remarks>类型名为空时取第一个匹配契约的实例。</remarks>
    /// <typeparam name="T">Contract type.</typeparam>
    /// <param name="typeName">Full type name, or null for "no preference".</param>
    private T? Find<T>(string? typeName) where T : class
        => _instances
            .OfType<T>()
            .FirstOrDefault(instance => typeName is null
                || string.Equals(instance.GetType().FullName, typeName, StringComparison.Ordinal));

    /// <summary>Instantiates every public parameterless type in the assembly.</summary>
    /// <remarks>只支持无参构造；有依赖的类型由插件自己在内部组装。</remarks>
    /// <param name="assembly">Plugin assembly.</param>
    /// <param name="logger">Logger for construction failures.</param>
    private static IEnumerable<object> CreateInstances(Assembly assembly, ILogger logger)
    {
        Type[] types;

        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            logger.LogWarning(ex, "Plugin {Assembly} exposes types that cannot be resolved", assembly.GetName().Name);
            types = ex.Types.Where(type => type is not null).ToArray()!;
        }

        foreach (var type in types)
        {
            if (!type.IsClass || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null)
            {
                continue;
            }

            object? instance = null;

            try
            {
                instance = Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to construct plugin type {Type}", type.FullName);
            }

            if (instance is not null)
            {
                yield return instance;
            }
        }
    }

    /// <summary>Manifest shape stored next to the plugin assembly.</summary>
    /// <remarks>字段名不区分大小写，未知字段被忽略。</remarks>
    /// <param name="Name">Human-readable plugin name.</param>
    /// <param name="Version">Plugin version.</param>
    /// <param name="ContractVersion">Contract version the plugin was built against.</param>
    /// <param name="EntryAssembly">Assembly file name to load.</param>
    private sealed record Manifest(string? Name, string? Version, int ContractVersion, string? EntryAssembly);

    /// <summary>
    /// Load context that shares contract assemblies with the host and isolates
    /// everything else so the plugin can be unloaded.
    /// </summary>
    /// <remarks>只共享契约与核心协议两个程序集；其余依赖从插件目录解析，各插件之间互不干扰。</remarks>
    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        /// <summary>Resolves plugin dependencies from its .deps.json, or null when there is none.</summary>
        private readonly AssemblyDependencyResolver? _resolver;
        /// <summary>Assemblies that must resolve to the host copy instead of the plugin folder.</summary>
        private readonly Assembly[] _shared;

        /// <summary>Creates a collectible context for one plugin assembly.</summary>
        /// <remarks>可卸载上下文在卸载后释放程序集，但残留引用会让它退化成普通上下文。</remarks>
        /// <param name="assemblyPath">Plugin assembly path.</param>
        /// <param name="shared">Assemblies that must resolve to the host copies.</param>
        public PluginLoadContext(string assemblyPath, Assembly[] shared)
            : base(isCollectible: true)
        {
            _shared = shared;
            _resolver = File.Exists(Path.ChangeExtension(assemblyPath, ".deps.json"))
                ? new AssemblyDependencyResolver(assemblyPath)
                : null;
        }

        /// <summary>Resolves contracts from the host and the rest from the plugin folder.</summary>
        /// <remarks>契约走宿主、其余走插件目录，避免版本漂移。</remarks>
        /// <param name="assemblyName">Requested assembly.</param>
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            foreach (var assembly in _shared)
            {
                if (string.Equals(assembly.GetName().Name, assemblyName.Name, StringComparison.Ordinal))
                {
                    return assembly;
                }
            }

            var path = _resolver?.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}

/// <summary>Signals that a strict plugin load must abort.</summary>
/// <remarks>只在 Broker 内部使用；宽松启动不会抛出它。</remarks>
internal sealed class PluginLoadException : Exception
{
    /// <summary>Creates the exception with a message and optional inner error.</summary>
    /// <param name="message">Failure description.</param>
    /// <param name="inner">Underlying error, when any.</param>
    public PluginLoadException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
