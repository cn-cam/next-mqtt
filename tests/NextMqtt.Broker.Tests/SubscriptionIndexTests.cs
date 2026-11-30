using System.Collections.Concurrent;
using NextMqtt.Broker.Subscriptions;
using NextMqtt.Core.Protocol;
using NextMqtt.Core.Topics;

namespace NextMqtt.Broker.Tests;

public class SubscriptionIndexTests
{
    private static Subscription Sub(string clientId, string filter, MqttQoS qos = MqttQoS.AtMostOnce, int? identifier = null)
        => new()
        {
            ClientId = clientId,
            Filter = TopicFilter.Parse(filter),
            Options = new MqttSubscriptionOptions(qos),
            Identifier = identifier,
        };

    [Fact]
    public void Matches_wildcards_and_reports_identifier()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "a/+/c", MqttQoS.AtLeastOnce, 7));
        index.AddOrReplace(Sub("c2", "a/#"));

        var matches = index.Match("a/b/c");

        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, match => match.Subscription.ClientId == "c1" && match.Subscription.Identifier == 7);
        Assert.Contains(matches, match => match.Subscription.ClientId == "c2");
    }

    [Fact]
    public void Replace_updates_options_without_duplicates()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "a/#", MqttQoS.AtMostOnce));
        index.AddOrReplace(Sub("c1", "a/#", MqttQoS.ExactlyOnce));

        var matches = index.Match("a/b");

        var match = Assert.Single(matches);
        Assert.Equal(MqttQoS.ExactlyOnce, match.Subscription.Options.QoS);
        Assert.Equal(1, index.Count);
    }

    [Fact]
    public void Shared_subscriptions_round_robin()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "$share/work/jobs/#"));
        index.AddOrReplace(Sub("c2", "$share/work/jobs/#"));
        index.AddOrReplace(Sub("c3", "$share/work/jobs/#"));

        var seen = new HashSet<string>();

        for (var i = 0; i < 6; i++)
        {
            var match = Assert.Single(index.Match("jobs/1"));
            Assert.Equal("work", match.SharedGroup);
            seen.Add(match.Subscription.ClientId);
        }

        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public void Different_groups_each_receive_one_copy()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "$share/g1/jobs/#"));
        index.AddOrReplace(Sub("c2", "$share/g2/jobs/#"));

        var matches = index.Match("jobs/1");

        Assert.Equal(2, matches.Count);
    }

    [Fact]
    public void Has_shared_match_finds_group_member_for_topic()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "$share/work/jobs/#"));

        Assert.True(index.HasSharedMatch("work", "jobs/1"));
        Assert.False(index.HasSharedMatch("other", "jobs/1"));
        Assert.False(index.HasSharedMatch("work", "other/1"));
    }

    [Fact]
    public void Has_shared_match_ignores_normal_subscriptions()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "jobs/#"));

        Assert.False(index.HasSharedMatch("work", "jobs/1"));
    }

    [Fact]
    public void Match_appends_to_a_caller_buffer()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "a/#"));

        var buffer = new List<SubscriptionMatch>();
        index.Match("a/b", buffer);
        index.Match("a/b", buffer);

        Assert.Equal(2, buffer.Count);
    }

    [Fact]
    public async Task Concurrent_match_and_mutation_is_safe()
    {
        var index = new SubscriptionIndex();

        for (var i = 0; i < 50; i++)
        {
            index.AddOrReplace(Sub($"c{i}", "jobs/#"));
        }

        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var mismatches = 0;

        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            var buffer = new List<SubscriptionMatch>();

            while (!stop.IsCancellationRequested)
            {
                buffer.Clear();
                index.Match("jobs/1", buffer);

                if (buffer.Count is < 50 or > 70)
                {
                    Interlocked.Increment(ref mismatches);
                }
            }
        })).ToArray();

        var writer = Task.Run(() =>
        {
            var i = 0;

            while (!stop.IsCancellationRequested)
            {
                var id = $"d{i++ % 20}";
                index.AddOrReplace(Sub(id, "jobs/#"));
                index.Remove(id, "jobs/#");
            }
        });

        await Task.WhenAll([.. readers, writer]);

        Assert.Equal(0, mismatches);    }

    [Fact]
    public void Concurrent_shared_picks_are_evenly_distributed()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "$share/work/jobs/#"));
        index.AddOrReplace(Sub("c2", "$share/work/jobs/#"));
        index.AddOrReplace(Sub("c3", "$share/work/jobs/#"));

        var counts = new ConcurrentDictionary<string, int>();

        Parallel.For(0, 3000, _ =>
        {
            var buffer = new List<SubscriptionMatch>();
            index.Match("jobs/1", buffer);

            var match = Assert.Single(buffer);
            counts.AddOrUpdate(match.Subscription.ClientId, 1, (_, value) => value + 1);
        });

        Assert.Equal(3, counts.Count);
        Assert.All(counts.Values, value => Assert.Equal(1000, value));
    }

    [Fact]
    public void Remove_all_cleans_shared_groups()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "$share/work/jobs/#"));
        index.AddOrReplace(Sub("c1", "a/b"));

        Assert.Equal(2, index.RemoveAll("c1").Count);
        Assert.Empty(index.Match("jobs/1"));
        Assert.Empty(index.Match("a/b"));
        Assert.Equal(0, index.Count);
    }

    [Fact]
    public void No_local_is_exposed_to_the_router()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(new Subscription
        {
            ClientId = "c1",
            Filter = TopicFilter.Parse("a/#"),
            Options = new MqttSubscriptionOptions(MqttQoS.AtMostOnce, NoLocal: true),
        });

        var match = Assert.Single(index.Match("a/b"));
        Assert.True(match.Subscription.Options.NoLocal);
    }

    [Fact]
    public void Case_sensitive_matching()
    {
        var index = new SubscriptionIndex();
        index.AddOrReplace(Sub("c1", "A/#"));

        Assert.Empty(index.Match("a/b"));
    }
}
