using NextMqtt.Broker.Options;
using NextMqtt.Broker.Security;

namespace NextMqtt.Server.Api;

/// <summary>Maps ACL documents between the management API and the broker settings.</summary>
/// <remarks>枚举以字符串传输，解析时不区分大小写；主题过滤器由 ACL 存储做最终校验。</remarks>
public static class AclApiMapper
{
    /// <summary>Projects ACL settings into the API response shape.</summary>
    /// <remarks>枚举使用小写字符串，便于控制台直接绑定。</remarks>
    /// <param name="settings">Current ACL snapshot.</param>
    public static AclInfo ToInfo(AclSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new AclInfo(
            settings.DefaultPolicy.ToString().ToLowerInvariant(),
            settings.Rules
                .Select(rule => new AclRuleInfo(
                    rule.Effect.ToString().ToLowerInvariant(),
                    rule.Action.ToString().ToLowerInvariant(),
                    rule.Topic,
                    rule.Username,
                    rule.ClientId))
                .ToArray());
    }

    /// <summary>Parses and validates an ACL update request.</summary>
    /// <remarks>字符串枚举不区分大小写；空白身份 glob 表示不限制。</remarks>
    /// <param name="request">Request body, or null when no body was sent.</param>
    /// <param name="settings">Parsed settings when validation succeeds.</param>
    /// <param name="error">Human-readable reason when parsing fails.</param>
    public static bool TryParse(AclUpdateRequest? request, out AclSettings settings, out string error)
    {
        settings = new AclSettings(AclDefaultPolicy.Deny, Array.Empty<AclRule>());

        if (request is null)
        {
            error = "ACL request body is required.";
            return false;
        }

        if (!Enum.TryParse<AclDefaultPolicy>(request.DefaultPolicy, ignoreCase: true, out var policy)
            || !Enum.IsDefined(policy))
        {
            error = "ACL default policy must be allow or deny.";
            return false;
        }

        var rules = new List<AclRule>();

        if (request.Rules is not null)
        {
            foreach (var rule in request.Rules)
            {
                if (rule is null)
                {
                    error = "ACL rules must not contain null entries.";
                    return false;
                }

                if (!Enum.TryParse<AclEffect>(rule.Effect, ignoreCase: true, out var effect)
                    || !Enum.IsDefined(effect))
                {
                    error = "ACL effect must be allow or deny.";
                    return false;
                }

                if (!Enum.TryParse<AclAction>(rule.Action, ignoreCase: true, out var action)
                    || !Enum.IsDefined(action))
                {
                    error = "ACL action must be publish, subscribe or both.";
                    return false;
                }

                var topic = rule.Topic?.Trim() ?? string.Empty;

                if (topic.Length == 0)
                {
                    error = "ACL topic filter must not be empty.";
                    return false;
                }

                rules.Add(new AclRule(
                    effect,
                    action,
                    topic,
                    NormalizeGlob(rule.Username),
                    NormalizeGlob(rule.ClientId)));
            }
        }

        if (!AclStore.TryNormalize(new AclSettings(policy, rules), out var normalized, out error))
        {
            return false;
        }

        settings = normalized;
        return true;
    }

    /// <summary>Treats a blank glob as no restriction.</summary>
    /// <param name="value">Raw glob from the request.</param>
    private static string? NormalizeGlob(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
