using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NextMqtt.Broker.Options;
using NextMqtt.Broker.Security;
using NextMqtt.Server.Options;

namespace NextMqtt.Server.Security;

/// <summary>
/// Dashboard authentication: PBKDF2 password login issues a short-lived
/// HS256 token; API keys are accepted through the X-API-Key header.
/// </summary>
/// <remarks>令牌与 API Key 各自独立校验，任一通过即视为超管；没有配置密钥时会生成临时密钥并在日志里告警。</remarks>
public sealed class AdminAuthService
{
    /// <summary>Account name accepted by the login endpoint.</summary>
    private readonly string _username;
    /// <summary>PBKDF2 hash of the admin password.</summary>
    private readonly string _passwordHash;
    /// <summary>Validators shared by tokens issued and tokens presented.</summary>
    private readonly JwtValidator[] _validators;
    /// <summary>Signing secrets, newest first; the first one signs new tokens.</summary>
    private readonly string[] _tokenSecrets;
    /// <summary>Token lifetime after clamping to the allowed range.</summary>
    private readonly int _tokenLifetimeMinutes;
    /// <summary>Accepted API key digests, compared case-insensitively.</summary>
    private readonly HashSet<string> _apiKeyHashes;
    /// <summary>Logger for bootstrap warnings.</summary>
    private readonly ILogger _logger;

    /// <summary>Stores the resolved settings and builds the token validator.</summary>
    private AdminAuthService(
        string username,
        string passwordHash,
        IReadOnlyList<string> tokenSecrets,
        int tokenLifetimeMinutes,
        IEnumerable<string> apiKeyHashes,
        ILogger logger)
    {
        _username = username;
        _passwordHash = passwordHash;
        _tokenSecrets = [.. tokenSecrets];
        _tokenLifetimeMinutes = tokenLifetimeMinutes;
        _apiKeyHashes = new HashSet<string>(apiKeyHashes, StringComparer.OrdinalIgnoreCase);
        _logger = logger;

        _validators = [.. _tokenSecrets.Select(secret => new JwtValidator(new JwtOptions
        {
            Secret = secret,
            RequireExpiration = true,
        }))];

        if (_tokenSecrets.Length > 1)
        {
            logger.LogInformation(
                "Admin tokens accept {Count} previous signing secret(s); rotate them out after the token lifetime",
                _tokenSecrets.Length - 1);
        }
    }

    /// <summary>Builds the service from configuration and environment overrides.</summary>
    /// <remarks>环境变量优先于配置文件；两者都没有时生成随机密码并打进日志。</remarks>
    /// <param name="options">Admin username, hash, token secret and API key digests.</param>
    /// <param name="logger">Logger used for bootstrap warnings.</param>
    public static AdminAuthService Create(AdminOptions options, ILogger logger)
    {
        var username = Environment.GetEnvironmentVariable("NEXTMQTT_ADMIN_USERNAME") ?? options.Username;

        var passwordHash = options.PasswordHash;
        var environmentPassword = Environment.GetEnvironmentVariable("NEXTMQTT_ADMIN_PASSWORD");

        if (!string.IsNullOrEmpty(environmentPassword))
        {
            passwordHash = PasswordHasher.Hash(environmentPassword);
        }
        else if (string.IsNullOrEmpty(passwordHash))
        {
            var generated = GenerateSecret(18);
            passwordHash = PasswordHasher.Hash(generated);
            logger.LogWarning(
                "No admin password configured. Generated bootstrap password for user '{Username}': {Password}",
                username,
                generated);
            logger.LogWarning("Set NEXTMQTT_ADMIN_PASSWORD before exposing the dashboard.");
        }

        var tokenSecret = Environment.GetEnvironmentVariable("NEXTMQTT_ADMIN_TOKEN_SECRET") ?? options.TokenSecret;
        var tokenSecrets = new List<string>();

        if (!string.IsNullOrWhiteSpace(tokenSecret))
        {
            tokenSecrets.Add(tokenSecret);
        }

        var previous = Environment.GetEnvironmentVariable("NEXTMQTT_ADMIN_PREVIOUS_TOKEN_SECRETS");

        if (!string.IsNullOrWhiteSpace(previous))
        {
            tokenSecrets.AddRange(
                previous.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        tokenSecrets.AddRange(options.PreviousTokenSecrets.Where(secret => !string.IsNullOrWhiteSpace(secret)));
        tokenSecrets = [.. tokenSecrets.Distinct(StringComparer.Ordinal)];

        if (tokenSecrets.Count == 0)
        {
            tokenSecrets.Add(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            logger.LogWarning("No admin token secret configured. Generated an ephemeral signing key; tokens will not survive a restart.");
        }

        return new AdminAuthService(
            username,
            passwordHash!,
            tokenSecrets,
            Math.Clamp(options.TokenLifetimeMinutes, 5, 10_080),
            options.ApiKeySha256,
            logger);
    }

    /// <summary>Verifies a username/password pair in constant time.</summary>
    /// <remarks>用户名与哈希各比较一次，失败原因不区分。</remarks>
    /// <param name="username">Submitted username.</param>
    /// <param name="password">Submitted plaintext password.</param>
    public bool ValidateCredentials(string username, string password)
        => string.Equals(username, _username, StringComparison.Ordinal)
           && PasswordHasher.Verify(password, _passwordHash);

    /// <summary>Issues a bearer token for the configured admin user.</summary>
    /// <remarks>角色固定为 admin，有效期来自配置并被夹在 5 分钟到 7 天之间。</remarks>
    /// <param name="expiresAt">Expiry written into the token.</param>
    /// <returns>The encoded JWT.</returns>
    public string IssueToken(out DateTimeOffset expiresAt)
    {
        var now = DateTimeOffset.UtcNow;
        expiresAt = now.AddMinutes(_tokenLifetimeMinutes);

        var payload = new Dictionary<string, object>
        {
            ["sub"] = _username,
            ["roles"] = new[] { "admin" },
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = expiresAt.ToUnixTimeSeconds(),
            ["iss"] = "nextmqtt",
        };

        var header = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"HS256","typ":"JWT"}"""));
        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        var signature = Base64Url(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(_tokenSecrets[0]),
            Encoding.ASCII.GetBytes($"{header}.{body}")));

        return $"{header}.{body}.{signature}";
    }

    /// <summary>Authenticates a request by bearer token or API key.</summary>
    /// <remarks>先看 API Key，再看 Bearer；都失败返回 null，由端点回 401。</remarks>
    /// <param name="request">Incoming HTTP request.</param>
    /// <returns>Principal on success, null otherwise.</returns>
    public ClientPrincipal? Authenticate(HttpRequest request)
    {
        if (request.Headers.TryGetValue("X-API-Key", out var apiKey))
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey.ToString())));

            if (_apiKeyHashes.Contains(hash))
            {
                return ClientPrincipal.Create("api-key", string.Empty, isSuperuser: true);
            }
        }

        var authorization = request.Headers.Authorization.ToString();

        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = authorization["Bearer ".Length..].Trim();
            return ValidateToken(token);
        }

        return null;
    }

    /// <summary>Validates an HS256 token against the current and previous secrets.</summary>
    /// <remarks>旧密钥保留到已签发令牌过期，轮换期间不会把面板用户踢下线。</remarks>
    /// <param name="token">JWT without the <c>Bearer</c> prefix.</param>
    public ClientPrincipal? ValidateToken(string token)
    {
        foreach (var validator in _validators)
        {
            if (validator.TryValidate(token, out var principal, out _))
            {
                return principal with { ClientId = string.Empty, IsSuperuser = true };
            }
        }

        return null;
    }

    /// <summary>Hashes an API key for comparison with configured digests.</summary>
    /// <remarks>配置里只存 SHA-256，泄露配置也拿不到可用密钥。</remarks>
    /// <param name="apiKey">Plaintext key.</param>
    public static string HashApiKey(string apiKey)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)));

    /// <summary>Creates a URL-safe random secret for the bootstrap password.</summary>
    private static string GenerateSecret(int bytes)
    {
        var value = Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes));
        return value.TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Encodes without padding and with the URL-safe alphabet.</summary>
    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
