using System.Collections.Concurrent;
using NextMqtt.Broker.RateLimiting;
using NextMqtt.Server.Options;

namespace NextMqtt.Server.Security;

/// <summary>Per-address token buckets for the management API.</summary>
/// <remarks>
/// 登录与普通接口分开计数，密码尝试的速率更低。桶按来源地址保存在内存里，
/// 满载时淘汰已经回满的条目，内存上限由常量控制。
/// </remarks>
public sealed class AdminRateLimiter
{
    /// <summary>Maximum tracked addresses before idle buckets are pruned.</summary>
    private const int MaxAddresses = 10_000;

    /// <summary>Settings copied at construction.</summary>
    private readonly AdminOptions _options;
    /// <summary>One pair of buckets per source address.</summary>
    private readonly ConcurrentDictionary<string, AddressBuckets> _buckets = new(StringComparer.Ordinal);

    /// <summary>Creates the limiter from the admin settings.</summary>
    /// <remarks>桶在第一次见到某个地址时创建，关闭的限流不会分配对象。</remarks>
    /// <param name="options">Rates, bursts and the forwarded-header switch.</param>
    public AdminRateLimiter(AdminOptions options)
    {
        _options = options;
    }

    /// <summary>Consumes one request token for an address.</summary>
    /// <remarks>返回 false 时调用方应返回 429 并带上 <paramref name="retryAfter"/>。</remarks>
    /// <param name="address">Source address used as the bucket key.</param>
    /// <param name="login">True for <c>/api/v1/auth/login</c>.</param>
    /// <param name="retryAfter">Suggested wait before the next attempt.</param>
    /// <returns><c>true</c> when the request may proceed.</returns>
    public bool TryAcquire(string address, bool login, out TimeSpan retryAfter)
    {
        var rate = login ? _options.LoginsPerMinutePerIp : _options.RequestsPerSecondPerIp;

        if (rate <= 0)
        {
            retryAfter = TimeSpan.Zero;
            return true;
        }

        var buckets = GetBuckets(address);
        var bucket = login ? buckets.Login : buckets.General;

        if (bucket is not null && bucket.TryTake())
        {
            retryAfter = TimeSpan.Zero;
            return true;
        }

        var perSecond = login ? rate / 60.0 : rate;
        retryAfter = TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling(1 / perSecond)));
        return false;
    }

    /// <summary>Returns the bucket pair for an address, creating it when needed.</summary>
    /// <remarks>超过上限时先删已回满的地址，仍有压力就淘汰一个任意地址。</remarks>
    /// <param name="address">Source address.</param>
    private AddressBuckets GetBuckets(string address)
    {
        if (_buckets.TryGetValue(address, out var existing))
        {
            return existing;
        }

        if (_buckets.Count >= MaxAddresses)
        {
            Prune();
        }

        return _buckets.GetOrAdd(address, _ => new AddressBuckets(_options));
    }

    /// <summary>Drops buckets that have fully refilled.</summary>
    /// <remarks>只删除两个桶都回满的条目，避免影响正在限流的地址。</remarks>
    private void Prune()
    {
        foreach (var entry in _buckets)
        {
            if (entry.Value.IsIdle)
            {
                _buckets.TryRemove(entry.Key, out _);
            }
        }

        if (_buckets.Count < MaxAddresses)
        {
            return;
        }

        foreach (var entry in _buckets)
        {
            _buckets.TryRemove(entry.Key, out _);
            break;
        }
    }

    /// <summary>Token buckets for one source address.</summary>
    private sealed class AddressBuckets
    {
        /// <summary>General API bucket, or null when that limit is disabled.</summary>
        public TokenBucket? General { get; }
        /// <summary>Login bucket, or null when that limit is disabled.</summary>
        public TokenBucket? Login { get; }

        /// <summary>Creates buckets only for the limits that are enabled.</summary>
        /// <param name="options">Admin settings.</param>
        public AddressBuckets(AdminOptions options)
        {
            if (options.RequestsPerSecondPerIp > 0)
            {
                var burst = options.RequestBurst > 0 ? options.RequestBurst : options.RequestsPerSecondPerIp;
                General = new TokenBucket(options.RequestsPerSecondPerIp, burst);
            }

            if (options.LoginsPerMinutePerIp > 0)
            {
                var burst = options.LoginBurst > 0 ? options.LoginBurst : options.LoginsPerMinutePerIp;
                Login = new TokenBucket(options.LoginsPerMinutePerIp / 60.0, burst);
            }
        }

        /// <summary>True when both enabled buckets have fully refilled.</summary>
        public bool IsIdle => (General?.IsFull ?? true) && (Login?.IsFull ?? true);
    }
}
