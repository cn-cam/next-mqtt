using System.Text;
using System.Text.Json;
using NextMqtt.Broker.Clustering;
using NextMqtt.Broker.Options;
using NextMqtt.Broker.Security;
using NextMqtt.Broker.Storage;

namespace NextMqtt.Broker.Tests;

/// <summary>Covers the file-backed runtime account store and its authenticator integration.</summary>
public sealed class UserStoreTests : IDisposable
{
    /// <summary>Temporary directory holding the user file for the current test.</summary>
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "nextmqtt-user-tests",
        Guid.NewGuid().ToString("N"));

    /// <summary>Removes the temporary directory after the test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>Accounts survive a new store instance pointed at the same file.</summary>
    [Fact]
    public void Accounts_are_persisted_and_reloaded()
    {
        var path = Path.Combine(_directory, "users.json");
        var store = new UserStore(path, []);
        var account = Account("device-1", "first-password", roles: ["devices"]);

        store.Upsert(account);
        store.Delete("missing");

        var reloaded = new UserStore(path, [Account("ignored", "seed-password")]);

        var loaded = Assert.Single(reloaded.List());
        Assert.Equal("device-1", loaded.Username);
        Assert.True(PasswordHasher.Verify("first-password", loaded.PasswordHash));
        Assert.Equal(["devices"], loaded.Roles);
    }

    /// <summary>Configuration accounts seed an empty file but never overwrite stored ones.</summary>
    [Fact]
    public void Configuration_seeds_only_a_new_file()
    {
        var path = Path.Combine(_directory, "users.json");

        _ = new UserStore(path, [Account("seed", "seed-password")]);
        var store = new UserStore(path, [Account("later", "later-password")]);

        Assert.Equal("seed", Assert.Single(store.List()).Username);
    }

    /// <summary>A newer file version is rejected instead of being overwritten.</summary>
    [Fact]
    public void Newer_file_version_is_rejected()
    {
        var path = Path.Combine(_directory, "users.json");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, """{"formatVersion":2,"users":[]}""");

        var error = Assert.Throws<StorageFormatVersionException>(() => new UserStore(path, []));

        Assert.Equal("nextmqtt.users", error.Kind);
    }

    /// <summary>Memory mode keeps accounts in process without creating a file.</summary>
    [Fact]
    public void Memory_mode_does_not_write_a_file()
    {
        var store = new UserStore(null, [Account("seed", "seed-password")]);

        store.Upsert(Account("runtime", "runtime-password"));

        Assert.Equal(2, store.List().Count);
        Assert.Empty(Directory.Exists(_directory) ? Directory.GetFiles(_directory) : []);
    }

    /// <summary>The authenticator reads the runtime store and ignores stale configuration passwords.</summary>
    [Fact]
    public async Task Authenticator_uses_runtime_store()
    {
        var options = new AuthenticationOptions
        {
            Users =
            [
                new LocalUserOptions
                {
                    Username = "device-1",
                    PasswordHash = PasswordHasher.Hash("configured-password", 10_000),
                },
            ],
        };
        var store = new UserStore(null, [Account("device-1", "runtime-password")]);
        var authenticator = new ClientAuthenticator(options, store);

        var current = await authenticator.AuthenticateAsync(Context("runtime-password"));
        var stale = await authenticator.AuthenticateAsync(Context("configured-password"));

        Assert.True(current.Succeeded);
        Assert.False(stale.Succeeded);
    }

    /// <summary>Disabled accounts cannot log in and the admin role grants superuser.</summary>
    [Fact]
    public async Task Disabled_accounts_are_rejected_and_admin_role_is_superuser()
    {
        var store = new UserStore(null, []);
        store.Upsert(Account("blocked", "blocked-password", enabled: false));
        store.Upsert(Account("operator", "operator-password", roles: ["admin"]));

        var authenticator = new ClientAuthenticator(new AuthenticationOptions(), store);

        Assert.False((await authenticator.AuthenticateAsync(Context("blocked-password", "blocked"))).Succeeded);

        var operatorResult = await authenticator.AuthenticateAsync(Context("operator-password", "operator"));
        Assert.True(operatorResult.Succeeded);
        Assert.True(operatorResult.Principal!.IsSuperuser);
    }

    /// <summary>Cluster synchronization keeps password hashes and account flags.</summary>
    [Fact]
    public void Cluster_user_sync_roundtrips_hashes()
    {
        var account = Account("device-1", "cluster-password", roles: ["devices"], enabled: false) with
        {
            IsSuperuser = true,
        };

        var json = JsonSerializer.Serialize(new ClusterUserSync([account]), ClusterJson.Options);
        var decoded = JsonSerializer.Deserialize<ClusterUserSync>(json, ClusterJson.Options);

        var loaded = Assert.Single(decoded!.Users);
        Assert.Equal("device-1", loaded.Username);
        Assert.True(PasswordHasher.Verify("cluster-password", loaded.PasswordHash));
        Assert.True(loaded.IsSuperuser);
        Assert.False(loaded.Enabled);
        Assert.Equal(["devices"], loaded.Roles);
    }

    /// <summary>Creates a valid account for storage.</summary>
    private static UserAccount Account(
        string username,
        string password,
        string[]? roles = null,
        bool enabled = true)
    {
        var now = DateTimeOffset.UtcNow;

        return new UserAccount
        {
            Username = username,
            PasswordHash = PasswordHasher.Hash(password, 10_000),
            Roles = roles ?? [],
            Enabled = enabled,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>Builds a CONNECT context for the given password.</summary>
    private static ClientAuthenticationContext Context(string password, string username = "device-1") =>
        new(username, username, Encoding.UTF8.GetBytes(password), "test", Core.Protocol.MqttProtocolVersion.V500);
}
