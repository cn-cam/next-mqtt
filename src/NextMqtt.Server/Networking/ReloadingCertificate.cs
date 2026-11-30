using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace NextMqtt.Server.Networking;

/// <summary>One loaded certificate together with the chain context TLS needs.</summary>
/// <remarks>上下文按证书缓存，避免每次握手重新构建证书链。</remarks>
/// <param name="Certificate">Server certificate with its private key.</param>
/// <param name="Chain">Intermediates, or null when the file had none.</param>
/// <param name="Context">Prebuilt context passed to SslStream and Kestrel.</param>
internal sealed record CertificateSnapshot(
    X509Certificate2 Certificate,
    X509Certificate2Collection? Chain,
    SslStreamCertificateContext Context);

/// <summary>Loads a TLS certificate and optionally reloads it from disk.</summary>
/// <remarks>
/// 替换文件后，新连接使用新证书，已经建立的连接继续用旧证书直到断开。旧证书保留到
/// 进程退出再释放，避免在途握手拿到已释放的对象。加载失败时保留当前证书并记录日志。
/// </remarks>
internal sealed class ReloadingCertificate : IDisposable
{
    /// <summary>Certificate or PFX path.</summary>
    private readonly string _path;
    /// <summary>PEM private key path, when separate.</summary>
    private readonly string? _keyPath;
    /// <summary>PFX password, when any.</summary>
    private readonly string? _password;
    /// <summary>Expected DNS name, used only for warnings.</summary>
    private readonly string? _domain;
    /// <summary>Reload interval; zero disables the timer.</summary>
    private readonly TimeSpan _interval;
    /// <summary>Logger attached after the host is built, so HTTP can log reloads.</summary>
    private ILogger _logger = NullLogger.Instance;
    /// <summary>Current snapshot read by every handshake.</summary>
    private CertificateSnapshot? _current;
    /// <summary>Old certificates kept alive until shutdown.</summary>
    private readonly List<CertificateSnapshot> _retired = [];
    /// <summary>Serialises reloads and guards the retired list.</summary>
    private readonly object _gate = new();
    /// <summary>Periodic reload timer, or null when disabled.</summary>
    private Timer? _timer;
    /// <summary>Set once disposal starts so a late timer tick does nothing.</summary>
    private volatile bool _disposed;

    /// <summary>Loads the first certificate and prepares the reload interval.</summary>
    /// <remarks>首次加载失败直接抛出，启动阶段不静默降级为明文。</remarks>
    /// <param name="path">Certificate or PFX path.</param>
    /// <param name="keyPath">PEM private key path, or null for a sibling <c>.key</c>.</param>
    /// <param name="password">PFX password, or null.</param>
    /// <param name="domain">Expected DNS name for a startup warning.</param>
    /// <param name="reloadSeconds">Seconds between reloads; zero disables reloading.</param>
    public ReloadingCertificate(
        string path,
        string? keyPath,
        string? password,
        string? domain,
        int reloadSeconds)
    {
        _path = path;
        _keyPath = keyPath;
        _password = password;
        _domain = domain;
        _interval = TimeSpan.FromSeconds(Math.Max(0, reloadSeconds));

        Reload(initial: true);
    }

    /// <summary>Current certificate snapshot, or null before the first load.</summary>
    /// <remarks>读取是原子的；重载过程中不会看到半个证书。</remarks>
    public CertificateSnapshot? Current => Volatile.Read(ref _current);

    /// <summary>Attaches the host logger once one exists.</summary>
    /// <remarks>Kestrel 配置早于日志工厂构建，所以日志在启动后补上。</remarks>
    /// <param name="logger">Logger used for reload results.</param>
    public void AttachLogger(ILogger logger) => _logger = logger;

    /// <summary>Starts periodic reloading when an interval is configured.</summary>
    /// <remarks>首次加载已在构造时完成，这里只记录证书信息。</remarks>
    public void StartWatching()
    {
        if (_current is { } snapshot)
        {
            LogLoaded(snapshot);
        }

        if (_interval <= TimeSpan.Zero)
        {
            return;
        }

        _timer = new Timer(
            _ => Reload(initial: false),
            null,
            _interval,
            _interval);
    }

    /// <summary>Reloads once, for tests and administrative checks.</summary>
    /// <remarks>失败时保留当前证书。</remarks>
    internal void ReloadNow() => Reload(initial: false);

    /// <summary>Loads the file and swaps the snapshot atomically.</summary>
    /// <remarks>失败时首次加载抛出，后续重载只记录警告。</remarks>
    /// <param name="initial">True during construction.</param>
    private void Reload(bool initial)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                var bundle = MqttCertificateLoader.Load(_path, _keyPath, _password);
                var snapshot = new CertificateSnapshot(
                    bundle.Certificate,
                    bundle.Chain,
                    SslStreamCertificateContext.Create(bundle.Certificate, bundle.Chain, offline: false));

                var current = Volatile.Read(ref _current);

                if (current is not null
                    && string.Equals(
                        current.Certificate.Thumbprint,
                        snapshot.Certificate.Thumbprint,
                        StringComparison.OrdinalIgnoreCase))
                {
                    // Same certificate: skip the swap and the log line so a
                    // short reload interval does not spam the journal.
                    Dispose(snapshot);
                    return;
                }

                var previous = Interlocked.Exchange(ref _current, snapshot);

                if (previous is not null)
                {
                    _retired.Add(previous);
                }

                if (!initial)
                {
                    _logger.LogInformation(
                        "TLS certificate reloaded from {Path}; valid until {Expiry:u}",
                        _path,
                        snapshot.Certificate.NotAfter);
                }

                if (!string.IsNullOrWhiteSpace(_domain)
                    && !MqttCertificateLoader.CoversDomain(snapshot.Certificate, _domain))
                {
                    _logger.LogWarning(
                        "TLS certificate does not cover {Domain}; clients will reject it unless they disable validation",
                        _domain);
                }
            }
            catch (Exception ex)
            {
                if (initial)
                {
                    throw;
                }

                _logger.LogWarning(ex, "TLS certificate reload from {Path} failed; keeping the current certificate", _path);
            }
        }
    }

    /// <summary>Logs the certificate that is currently served.</summary>
    /// <param name="snapshot">Loaded certificate.</param>
    private void LogLoaded(CertificateSnapshot snapshot)
    {
        _logger.LogInformation(
            "TLS certificate loaded from {Path}; valid until {Expiry:u}",
            _path,
            snapshot.Certificate.NotAfter);
    }

    /// <summary>Stops the timer and releases every certificate held by the provider.</summary>
    /// <remarks>只在监听器停止后调用。</remarks>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;

            if (_current is { } current)
            {
                _retired.Add(current);
                _current = null;
            }

            foreach (var snapshot in _retired)
            {
                Dispose(snapshot);
            }

            _retired.Clear();
        }
    }

    /// <summary>Releases one certificate snapshot and its intermediates.</summary>
    /// <param name="snapshot">Snapshot no longer served.</param>
    private static void Dispose(CertificateSnapshot snapshot)
    {
        snapshot.Certificate.Dispose();

        if (snapshot.Chain is not null)
        {
            foreach (var intermediate in snapshot.Chain)
            {
                intermediate.Dispose();
            }
        }
    }
}
