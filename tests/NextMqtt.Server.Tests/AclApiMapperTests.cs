using NextMqtt.Broker.Options;
using NextMqtt.Broker.Security;
using NextMqtt.Server.Api;

namespace NextMqtt.Server.Tests;

/// <summary>Covers the management API mapping for ACL documents.</summary>
public sealed class AclApiMapperTests
{
    /// <summary>Formatting then parsing preserves policy, order and globs.</summary>
    [Fact]
    public void Acl_document_roundtrips()
    {
        var settings = new AclSettings(
            AclDefaultPolicy.Deny,
            [
                new AclRule(AclEffect.Deny, AclAction.Publish, "audit/#"),
                new AclRule(
                    AclEffect.Allow,
                    AclAction.Both,
                    "devices/${clientid}/#",
                    "device-*",
                    "sensor-?"),
            ]);

        var info = AclApiMapper.ToInfo(settings);

        Assert.Equal("deny", info.DefaultPolicy);
        Assert.Equal(2, info.Rules.Length);
        Assert.Equal("allow", info.Rules[1].Effect);
        Assert.Equal("both", info.Rules[1].Action);

        Assert.True(AclApiMapper.TryParse(
            new AclUpdateRequest(info.DefaultPolicy, info.Rules),
            out var parsed,
            out var error), error);

        Assert.Equal(AclDefaultPolicy.Deny, parsed.DefaultPolicy);
        Assert.Equal(2, parsed.Rules.Count);
        Assert.Equal("devices/${clientid}/#", parsed.Rules[1].Topic);
        Assert.Equal("device-*", parsed.Rules[1].Username);
    }

    /// <summary>Enums are case-insensitive and whitespace globs become unrestricted.</summary>
    [Fact]
    public void Case_insensitive_values_and_blank_globs_are_normalized()
    {
        var request = new AclUpdateRequest(
            "ALLOW",
            [
                new AclRuleInfo("Deny", "Publish", " audit/# ", "  ", "\t"),
                new AclRuleInfo("Allow", "Subscribe", "public/#", "operator*", "client-?"),
            ]);

        Assert.True(AclApiMapper.TryParse(request, out var settings, out var error), error);
        Assert.Equal(AclDefaultPolicy.Allow, settings.DefaultPolicy);
        Assert.Equal("audit/#", settings.Rules[0].Topic);
        Assert.Null(settings.Rules[0].Username);
        Assert.Null(settings.Rules[0].ClientId);
        Assert.Equal("operator*", settings.Rules[1].Username);
    }

    /// <summary>A missing body and unknown enum values are rejected.</summary>
    [Fact]
    public void Invalid_documents_are_rejected()
    {
        Assert.False(AclApiMapper.TryParse(null, out _, out var nullError));
        Assert.Contains("required", nullError);

        Assert.False(AclApiMapper.TryParse(
            new AclUpdateRequest("maybe", []),
            out _,
            out var policyError));
        Assert.Contains("default policy", policyError);

        Assert.False(AclApiMapper.TryParse(
            new AclUpdateRequest("deny", [new AclRuleInfo("block", "both", "#")]),
            out _,
            out var effectError));
        Assert.Contains("effect", effectError);

        Assert.False(AclApiMapper.TryParse(
            new AclUpdateRequest("deny", [new AclRuleInfo("allow", "write", "#")]),
            out _,
            out var actionError));
        Assert.Contains("action", actionError);
    }

    /// <summary>Empty topics and invalid MQTT filters are rejected.</summary>
    [Fact]
    public void Invalid_topics_are_rejected()
    {
        Assert.False(AclApiMapper.TryParse(
            new AclUpdateRequest("deny", [new AclRuleInfo("allow", "both", "   ")]),
            out _,
            out var emptyError));
        Assert.Contains("must not be empty", emptyError);

        Assert.False(AclApiMapper.TryParse(
            new AclUpdateRequest("deny", [new AclRuleInfo("allow", "both", "a/#/b")]),
            out _,
            out var filterError));
        Assert.Contains("invalid", filterError);
    }

    /// <summary>A null rule list becomes an empty ACL and the rule limit is enforced.</summary>
    [Fact]
    public void Null_and_oversized_rule_lists_are_handled()
    {
        Assert.True(AclApiMapper.TryParse(new AclUpdateRequest("allow", null), out var empty, out _));
        Assert.Empty(empty.Rules);

        var rules = Enumerable
            .Range(0, 1001)
            .Select(index => new AclRuleInfo("allow", "both", $"topic/{index}"))
            .ToArray();

        Assert.False(AclApiMapper.TryParse(
            new AclUpdateRequest("allow", rules),
            out _,
            out var error));
        Assert.Contains("at most", error);
    }
}
