using System.Text.Json;
using System.Text.Json.Serialization;
using NextMqtt.Broker.Options;
using NextMqtt.Broker.Storage;

namespace NextMqtt.Broker.Security;

/// <summary>One locally managed MQTT username.</summary>
/// <remarks>密码只保存 PBKDF2 哈希；文件与 API 都不返回明文。</remarks>
public sealed record UserAccount
{
    /// <summary>Login name, matched with ordinal comparison.</summary>
    /// <remarks>创建后不可改名；改名等于新建账号。</remarks>
    public string Username { get; init; } = string.Empty;

    /// <summary>PBKDF2 hash produced by <see cref="PasswordHasher.Hash"/>.</summary>
    /// <remarks>格式变更由 <see cref="PasswordHasher"/> 自己识别。</remarks>
    public string PasswordHash { get; init; } = string.Empty;

    /// <summary>Roles used for ACL placeholder expansion.</summary>
    /// <remarks>包含 <c>admin</c> 时按超级用户处理。</remarks>
    public string[] Roles { get; init; } = [];

    /// <summary>True when ACL checks are bypassed for this account.</summary>
    /// <remarks>与 <see cref="AuthenticationOptions.Superusers"/> 叠加。</remarks>
    public bool IsSuperuser { get; init; }

    /// <summary>False disables password login without deleting the account.</summary>
    /// <remarks>已连接的会话不会被强制断开。</remarks>
    public bool Enabled { get; init; } = true;

    /// <summary>When the account was created, UTC.</summary>
    /// <remarks>用于管理页排序与审计。</remarks>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the password or flags last changed, UTC.</summary>
    /// <remarks>重命名不在此字段体现。</remarks>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Projects a configured user into the runtime account shape.</summary>
    /// <remarks>用于首次启动时把 <c>Authentication:Users</c> 写入文件。</remarks>
    /// <param name="options">Configured user.</param>
    /// <param name="isSuperuser">True when the username or admin role grants superuser.</param>
    /// <param name="now">Creation timestamp.</param>
    public static UserAccount FromOptions(LocalUserOptions options, bool isSuperuser, DateTimeOffset now)
        => new()
        {
            Username = options.Username,
            PasswordHash = options.PasswordHash,
            Roles = options.Roles,
            IsSuperuser = isSuperuser,
            Enabled = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
}

/// <summary>Mutable set of local MQTT accounts with optional file persistence.</summary>
/// <remarks>
/// 默认使用一个 JSON 文件，写入走临时文件替换；接口保持很小，未来可以换成
/// SQLite 或外部库而不改认证器与 API。
/// </remarks>
public interface IUserStore
{
    /// <summary>Returns a snapshot of every account.</summary>
    /// <remarks>顺序按用户名排序，角色数组已复制。</remarks>
    IReadOnlyList<UserAccount> List();

    /// <summary>Finds one account by username.</summary>
    /// <remarks>比较区分大小写。</remarks>
    /// <param name="username">Login name.</param>
    UserAccount? Find(string username);

    /// <summary>Creates or replaces one account and persists it.</summary>
    /// <remarks>调用方负责校验用户名与密码哈希。</remarks>
    /// <param name="account">Account to store.</param>
    void Upsert(UserAccount account);

    /// <summary>Deletes one account.</summary>
    /// <remarks>不存在时返回 false。</remarks>
    /// <param name="username">Login name.</param>
    bool Delete(string username);

    /// <summary>Replaces the whole set, used by cluster synchronization.</summary>
    /// <remarks>一次写入完成，失败时保留旧集合。</remarks>
    /// <param name="accounts">Authoritative accounts.</param>
    void ReplaceAll(IEnumerable<UserAccount> accounts);
}

/// <summary>JSON-file backed user store with an in-memory mode when path is null.</summary>
/// <remarks>
/// 文件格式：<c>{ formatVersion: 1, users: [...] }</c>。首次启动时用配置账号播种；
/// 之后以文件为准。<c>formatVersion</c> 更高时拒绝启动，避免覆盖新数据。
/// </remarks>
public sealed class UserStore : IUserStore
{
    /// <summary>Current on-disk version for the user file.</summary>
    private const int FormatVersion = 1;

    /// <summary>Serializer settings; camelCase and null omission.</summary>
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Absolute path, or null for memory-only mode.</summary>
    private readonly string? _path;
    /// <summary>Accounts by username.</summary>
    private readonly Dictionary<string, UserAccount> _users = new(StringComparer.Ordinal);
    /// <summary>Guards reads, writes and persistence.</summary>
    private readonly object _gate = new();

    /// <summary>Loads the file or seeds it from configured users.</summary>
    /// <remarks>文件损坏或版本过高时抛出，避免静默清空账号。</remarks>
    /// <param name="path">File path, or null for memory-only.</param>
    /// <param name="seed">Accounts used when the file does not exist.</param>
    public UserStore(string? path, IEnumerable<UserAccount> seed)
    {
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
            Load();
            return;
        }

        foreach (var account in seed)
        {
            if (!string.IsNullOrWhiteSpace(account.Username))
            {
                _users[account.Username] = Copy(account);
            }
        }

        Persist();
    }

    /// <summary>Returns a sorted snapshot.</summary>
    /// <remarks>每个账号的角色数组都是副本，调用方修改不会影响存储。</remarks>
    public IReadOnlyList<UserAccount> List()
    {
        lock (_gate)
        {
            return _users.Values
                .OrderBy(user => user.Username, StringComparer.Ordinal)
                .Select(Copy)
                .ToList();
        }
    }

    /// <summary>Finds an account by exact username.</summary>
    /// <remarks>返回副本，调用方无法绕过 Upsert 修改文件。</remarks>
    /// <param name="username">Login name.</param>
    public UserAccount? Find(string username)
    {
        lock (_gate)
        {
            return _users.TryGetValue(username, out var account) ? Copy(account) : null;
        }
    }

    /// <summary>Creates or replaces an account and writes the file.</summary>
    /// <remarks>用户名不能为空；写入失败时内存集合保持不变。</remarks>
    /// <param name="account">Account to store.</param>
    public void Upsert(UserAccount account)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Username);

        lock (_gate)
        {
            var previous = _users.GetValueOrDefault(account.Username);
            _users[account.Username] = Copy(account);

            try
            {
                Persist();
            }
            catch
            {
                if (previous is null)
                {
                    _users.Remove(account.Username);
                }
                else
                {
                    _users[account.Username] = previous;
                }

                throw;
            }
        }
    }

    /// <summary>Deletes an account and writes the file.</summary>
    /// <remarks>删除失败时恢复内存集合。</remarks>
    /// <param name="username">Login name.</param>
    public bool Delete(string username)
    {
        lock (_gate)
        {
            if (!_users.Remove(username, out var previous))
            {
                return false;
            }

            try
            {
                Persist();
                return true;
            }
            catch
            {
                _users[username] = previous;
                throw;
            }
        }
    }

    /// <summary>Replaces every account, used by cluster synchronization.</summary>
    /// <remarks>先在内存构建新字典，再一次性写入；空集合是合法状态。</remarks>
    /// <param name="accounts">Authoritative accounts.</param>
    public void ReplaceAll(IEnumerable<UserAccount> accounts)
    {
        var next = new Dictionary<string, UserAccount>(StringComparer.Ordinal);

        foreach (var account in accounts)
        {
            if (!string.IsNullOrWhiteSpace(account.Username))
            {
                next[account.Username] = Copy(account);
            }
        }

        lock (_gate)
        {
            var previous = new Dictionary<string, UserAccount>(_users, StringComparer.Ordinal);
            _users.Clear();

            foreach (var entry in next)
            {
                _users[entry.Key] = entry.Value;
            }

            try
            {
                Persist();
            }
            catch
            {
                _users.Clear();
                foreach (var entry in previous)
                {
                    _users[entry.Key] = entry.Value;
                }

                throw;
            }
        }
    }

    /// <summary>Loads and validates the versioned user file.</summary>
    /// <remarks>文件损坏、重复用户名或更高版本都拒绝启动。</remarks>
    private void Load()
    {
        var json = File.ReadAllText(_path!);
        var file = JsonSerializer.Deserialize<UserFile>(json, Options)
            ?? throw new InvalidDataException($"User file '{_path}' is empty or invalid.");

        if (file.FormatVersion > FormatVersion)
        {
            throw new StorageFormatVersionException(
                "nextmqtt.users",
                file.FormatVersion,
                FormatVersion,
                _path!);
        }

        foreach (var account in file.Users)
        {
            if (string.IsNullOrWhiteSpace(account.Username))
            {
                throw new InvalidDataException($"User file '{_path}' contains an empty username.");
            }

            if (!_users.TryAdd(account.Username, Copy(account)))
            {
                throw new InvalidDataException(
                    $"User file '{_path}' contains duplicate username '{account.Username}'.");
            }
        }
    }

    /// <summary>Writes the current set through a temporary sibling.</summary>
    /// <remarks>内存模式不落盘；文件模式先写临时文件再替换。</remarks>
    private void Persist()
    {
        if (_path is null)
        {
            return;
        }

        var file = new UserFile
        {
            FormatVersion = FormatVersion,
            Users = _users.Values
                .OrderBy(user => user.Username, StringComparer.Ordinal)
                .Select(Copy)
                .ToList(),
        };

        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(file, Options));
        File.Move(temporary, _path, overwrite: true);
    }

    /// <summary>Copies an account so callers cannot mutate stored arrays.</summary>
    /// <param name="account">Account to copy.</param>
    private static UserAccount Copy(UserAccount account)
        => account with { Roles = [.. account.Roles] };

    /// <summary>Versioned envelope stored in the JSON file.</summary>
    private sealed class UserFile
    {
        /// <summary>On-disk format version.</summary>
        public int FormatVersion { get; set; } = 1;

        /// <summary>Stored accounts.</summary>
        public List<UserAccount> Users { get; set; } = [];
    }
}
