namespace NextMqtt.Broker.Tests;

/// <summary>Covers broker shutdown idempotency.</summary>
public sealed class BrokerLifecycleTests
{
    /// <summary>Stopping twice and stopping after dispose must not touch a disposed token source.</summary>
    [Fact]
    public async Task Stop_is_idempotent_before_and_after_dispose()
    {
        var broker = TestBroker.Create();

        await broker.StopAsync();
        await broker.StopAsync();
        await broker.DisposeAsync();
        await broker.StopAsync();
        await broker.DisposeAsync();
    }
}
