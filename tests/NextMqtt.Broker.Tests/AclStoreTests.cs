using System.Text.Json;
using NextMqtt.Broker.Clustering;
using NextMqtt.Broker.Options;
using NextMqtt.Broker.Security;
using NextMqtt.Broker.Storage;
using NextMqtt.Broker.Subscriptions;
using NextMqtt.Core.Protocol;
using NextMqtt.Core.Topics;

namespace NextMqtt.Broker.Tests;

/// <summary>Covers persistent ACL rules and their live authorizer.</summary>
public sealed class AclStoreTests : IDisposable
{
    /// <summary>Temporary directory holding the ACL file for the current test.</summary>
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "nextmqtt-acl-tests",
        Guid.NewGuid().ToString("N"));

    /// <summary>Removes the temporary directory after the test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>Rules and the default policy survive a new store instance.</summary>
    [Fact]
    public void Rules_are_persisted_and_reloaded()
    {
        var path = Path.Combine(_directory, "acl.json");
        var store = new AclStore(path, new AclOptions { DefaultPolicy = AclDefaultPolicy.Allow });

        Assert.True(store.IsNew);

        store.Replace(new AclSettings(
            AclDefaultPolicy.Deny,
            [Rule(AclEffect.Allow, AclAction.Both, "devices/${clientid}/#")]));

        var reloaded = new AclStore(path, new AclOptions { DefaultPolicy = AclDefaultPolicy.Allow });

        Assert.False(reloaded.IsNew);
        Assert.Equal(AclDefaultPolicy.Deny, reloaded.Current.DefaultPolicy);
        var rule = Assert.Single(reloaded.Current.Rules);
        Assert.Equal("devices/${clientid}/#", rule.Topic);
        Assert.Equal(AclAction.Both, rule.Action);
    }

    /// <summary>Configuration seeds only a new file and never overwrites stored rules.</summary>
    [Fact]
    public void Configuration_seeds_only_a_new_file()
    {
        var path = Path.Combine(_directory, "acl.json");

        _ = new AclStore(path, new AclOptions
        {
            DefaultPolicy = AclDefaultPolicy.Deny,
            Rules = [OptionRule("seed/#")],
        });

        var store = new AclStore(path, new AclOptions
        {
            DefaultPolicy = AclDefaultPolicy.Allow,
            Rules = [OptionRule("later/#")],
        });

        Assert.Equal(AclDefaultPolicy.Deny, store.Current.DefaultPolicy);
        Assert.Equal("seed/#", Assert.Single(store.Current.Rules).Topic);
    }

    /// <summary>A newer file version is rejected instead of being overwritten.</summary>
    [Fact]
    public void Newer_file_version_is_rejected()
    {
        var path = Path.Combine(_directory, "acl.json");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, """{"formatVersion":2,"defaultPolicy":"deny","rules":[]}""");

        var error = Assert.Throws<StorageFormatVersionException>(() => new AclStore(path, new AclOptions()));

        Assert.Equal("nextmqtt.acl", error.Kind);
    }

    /// <summary>Memory mode keeps rules in process without creating a file.</summary>
    [Fact]
    public void Memory_mode_does_not_write_a_file()
    {
        var store = new AclStore(null, new AclOptions { DefaultPolicy = AclDefaultPolicy.Allow });

        store.Replace(new AclSettings(
            AclDefaultPolicy.Deny,
            [Rule(AclEffect.Allow, AclAction.Both, "public/#")]));

        Assert.Equal(AclDefaultPolicy.Deny, store.Current.DefaultPolicy);
        Assert.Empty(Directory.Exists(_directory) ? Directory.GetFiles(_directory) : []);
        Assert.False(store.IsNew);
    }

    /// <summary>Replacing rules changes the authorizer without rebuilding the broker.</summary>
    [Fact]
    public void Replacement_updates_the_live_authorizer()
    {
        var store = new AclStore(null, new AclOptions { DefaultPolicy = AclDefaultPolicy.Allow });
        var authorizer = new StoreTopicAuthorizer(store);
        var alice = ClientPrincipal.Create("alice", "client-1", isSuperuser: false);

        Assert.True(authorizer.CanPublish(alice, "private/data"));

        store.Replace(new AclSettings(
            AclDefaultPolicy.Deny,
            [Rule(AclEffect.Allow, AclAction.Both, "public/#")]));

        Assert.True(authorizer.CanPublish(alice, "public/data"));
        Assert.False(authorizer.CanPublish(alice, "private/data"));
        Assert.False(authorizer.CanSubscribe(alice, "#"));
    }

    /// <summary>An invalid replacement leaves the previous snapshot active.</summary>
    [Fact]
    public void Invalid_replacement_keeps_the_previous_rules()
    {
        var store = new AclStore(null, new AclOptions { DefaultPolicy = AclDefaultPolicy.Allow });
        var alice = ClientPrincipal.Create("alice", "client-1", isSuperuser: false);

        Assert.Throws<ArgumentException>(() => store.Replace(new AclSettings(
            AclDefaultPolicy.Deny,
            [Rule(AclEffect.Allow, AclAction.Both, "a/#/b")])));

        Assert.Equal(AclDefaultPolicy.Allow, store.Current.DefaultPolicy);
        Assert.True(store.Authorizer.CanPublish(alice, "private/data"));
    }

    /// <summary>Placeholders are validated after substitution and empty topics are rejected.</summary>
    [Fact]
    public void Placeholder_filters_are_validated()
    {
        Assert.True(AclStore.TryNormalize(
            new AclSettings(
                AclDefaultPolicy.Deny,
                [Rule(AclEffect.Allow, AclAction.Both, "devices/${username}/#")]),
            out _,
            out _));

        Assert.False(AclStore.TryNormalize(
            new AclSettings(
                AclDefaultPolicy.Deny,
                [Rule(AclEffect.Allow, AclAction.Both, string.Empty)]),
            out _,
            out _));
    }

    /// <summary>ACL replacement removes subscriptions that the new rules deny.</summary>
    [Fact]
    public async Task Reauthorizing_removes_newly_denied_subscriptions()
    {
        var store = new AclStore(null, new AclOptions { DefaultPolicy = AclDefaultPolicy.Allow });
        var broker = TestBroker.Create(authorizer: new StoreTopicAuthorizer(store));

        try
        {
            await TestBroker.ConnectAsync("device-1", broker: broker);

            broker.Subscriptions.AddOrReplace(Sub("device-1", "device/#"));
            broker.Subscriptions.AddOrReplace(Sub("device-1", "public/#"));

            store.Replace(new AclSettings(
                AclDefaultPolicy.Allow,
                [new AclRule(AclEffect.Deny, AclAction.Subscribe, "device/#")]));

            Assert.Equal(1, broker.ReauthorizeSubscriptions());

            var remaining = broker.Subscriptions.GetByClient("device-1");
            Assert.Equal("public/#", Assert.Single(remaining).Filter.Original);
        }
        finally
        {
            await broker.DisposeAsync();
        }
    }

    /// <summary>Cluster synchronization keeps rule order and values.</summary>
    [Fact]
    public void Cluster_acl_sync_roundtrips()
    {
        var settings = new AclSettings(
            AclDefaultPolicy.Deny,
            [
                Rule(AclEffect.Deny, AclAction.Publish, "audit/#"),
                Rule(AclEffect.Allow, AclAction.Subscribe, "devices/+/state", "operator*", "sensor-?"),
            ]);

        var json = JsonSerializer.Serialize(new ClusterAclSync(settings), ClusterJson.Options);
        var decoded = JsonSerializer.Deserialize<ClusterAclSync>(json, ClusterJson.Options);

        Assert.NotNull(decoded);
        Assert.Equal(AclDefaultPolicy.Deny, decoded.Settings.DefaultPolicy);
        Assert.Equal(2, decoded.Settings.Rules.Count);
        Assert.Equal("audit/#", decoded.Settings.Rules[0].Topic);
        Assert.Equal(AclEffect.Allow, decoded.Settings.Rules[1].Effect);
        Assert.Equal("operator*", decoded.Settings.Rules[1].Username);
    }

    /// <summary>Builds one subscription for a reauthorization test.</summary>
    private static Subscription Sub(string clientId, string filter) => new()
    {
        ClientId = clientId,
        Filter = TopicFilter.Parse(filter),
        Options = new MqttSubscriptionOptions(MqttQoS.AtMostOnce),
    };

    /// <summary>Builds one configured rule for a seed test.</summary>
    private static AclRuleOptions OptionRule(string topic) => new()
    {
        Effect = AclEffect.Allow,
        Action = AclAction.Both,
        Topic = topic,
    };

    /// <summary>Builds one rule for a test.</summary>
    private static AclRule Rule(
        AclEffect effect,
        AclAction action,
        string topic,
        string? username = null,
        string? clientId = null)
        => new(effect, action, topic, username, clientId);
}
