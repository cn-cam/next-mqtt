using Microsoft.Extensions.Logging.Abstractions;
using NextMqtt.Server.Options;
using NextMqtt.Server.Security;

namespace NextMqtt.Server.Tests;

/// <summary>Covers management-API limits and token rotation.</summary>
public sealed class AdminSecurityTests
{
    /// <summary>General requests are limited per address and other addresses are unaffected.</summary>
    [Fact]
    public void General_limit_rejects_after_the_burst()
    {
        var limiter = new AdminRateLimiter(new AdminOptions
        {
            RequestsPerSecondPerIp = 1,
            RequestBurst = 2,
            LoginsPerMinutePerIp = 0,
        });

        Assert.True(limiter.TryAcquire("10.0.0.1", login: false, out _));
        Assert.True(limiter.TryAcquire("10.0.0.1", login: false, out _));
        Assert.False(limiter.TryAcquire("10.0.0.1", login: false, out var retryAfter));
        Assert.True(retryAfter >= TimeSpan.FromSeconds(1));
        Assert.True(limiter.TryAcquire("10.0.0.2", login: false, out _));
    }

    /// <summary>The login bucket is separate and stricter than the general bucket.</summary>
    [Fact]
    public void Login_limit_is_independent()
    {
        var limiter = new AdminRateLimiter(new AdminOptions
        {
            RequestsPerSecondPerIp = 100,
            RequestBurst = 100,
            LoginsPerMinutePerIp = 60,
            LoginBurst = 1,
        });

        Assert.True(limiter.TryAcquire("10.0.0.3", login: true, out _));
        Assert.False(limiter.TryAcquire("10.0.0.3", login: true, out _));
        Assert.True(limiter.TryAcquire("10.0.0.3", login: false, out _));
    }

    /// <summary>A zero rate disables that bucket.</summary>
    [Fact]
    public void Zero_rates_disable_the_limiter()
    {
        var limiter = new AdminRateLimiter(new AdminOptions
        {
            RequestsPerSecondPerIp = 0,
            LoginsPerMinutePerIp = 0,
        });

        for (var index = 0; index < 100; index++)
        {
            Assert.True(limiter.TryAcquire("10.0.0.4", login: index % 2 == 0, out _));
        }
    }

    /// <summary>Tokens signed with a previous secret stay valid after rotation.</summary>
    [Fact]
    public void Previous_token_secrets_are_accepted()
    {
        var oldService = AdminAuthService.Create(
            new AdminOptions { TokenSecret = "old-secret-value-0123456789" },
            NullLogger.Instance);
        var oldToken = oldService.IssueToken(out _);

        var rotated = AdminAuthService.Create(
            new AdminOptions
            {
                TokenSecret = "new-secret-value-0123456789",
                PreviousTokenSecrets = ["old-secret-value-0123456789"],
            },
            NullLogger.Instance);
        var newToken = rotated.IssueToken(out _);

        Assert.NotNull(rotated.ValidateToken(oldToken));
        Assert.NotNull(rotated.ValidateToken(newToken));

        var oldOnly = AdminAuthService.Create(
            new AdminOptions { TokenSecret = "old-secret-value-0123456789" },
            NullLogger.Instance);

        Assert.Null(oldOnly.ValidateToken(newToken));
    }
}
