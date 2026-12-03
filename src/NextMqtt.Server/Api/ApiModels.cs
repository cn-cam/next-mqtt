namespace NextMqtt.Server.Api;

/// <summary>Dashboard login form.</summary>
/// <remarks>只走 POST，密码不写日志；凭据错误统一返回 401。</remarks>
/// <param name="Username">Admin username.</param>
/// <param name="Password">Plaintext password; compared against the stored hash.</param>
public sealed record LoginRequest(string Username, string Password);

/// <summary>Bearer token issued by the login endpoint.</summary>
/// <remarks>ExpiresAt 供前端提前续期，不必自己解析 JWT。</remarks>
/// <param name="Token">HS256 token to send as <c>Authorization: Bearer</c>.</param>
/// <param name="ExpiresAt">Expiry of the token, UTC.</param>
/// <param name="Username">Account the token belongs to.</param>
public sealed record LoginResponse(string Token, DateTimeOffset ExpiresAt, string Username);

/// <summary>Body of the administrative publish endpoint.</summary>
/// <remarks>编码字段决定 Payload 怎么解码，默认按 UTF-8 文本。</remarks>
/// <param name="Topic">Topic name to publish to.</param>
/// <param name="Payload">Payload as text; interpretation depends on <paramref name="Encoding"/>.</param>
/// <param name="Encoding">plain, base64 or hex.</param>
/// <param name="QoS">Delivery QoS (0-2).</param>
/// <param name="Retain">Store the message as retained.</param>
public sealed record PublishRequest(
    string Topic,
    string Payload,
    string? Encoding = "plain",
    int QoS = 0,
    bool Retain = false);

/// <summary>Paged list returned by table endpoints.</summary>
/// <remarks>Total 是分页前的总数，前端据此算页数。</remarks>
/// <typeparam name="T">Row type.</typeparam>
/// <param name="Items">Rows for the requested page.</param>
/// <param name="Total">Total rows before paging.</param>
/// <param name="Page">1-based page number.</param>
/// <param name="PageSize">Rows per page.</param>
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

/// <summary>Machine-readable error body.</summary>
/// <remarks>Code 稳定、可编程判断；Message 只给人看，措辞可能变化。</remarks>
/// <param name="Code">Stable error code, for example <c>unauthorized</c>.</param>
/// <param name="Message">Human-readable explanation.</param>
public sealed record ApiError(string Code, string Message);

/// <summary>Build and runtime information shown on the settings page.</summary>
/// <remarks>版本取自程序集信息，运行时描述来自 .NET 自身。</remarks>
/// <param name="Name">Product name.</param>
/// <param name="Version">Assembly informational version.</param>
/// <param name="Runtime">.NET runtime description.</param>
/// <param name="Environment">ASP.NET environment name.</param>
public sealed record VersionInfo(string Name, string Version, string Runtime, string Environment);

/// <summary>One MQTT account returned by the user endpoints.</summary>
/// <remarks>不返回密码哈希；角色与启用状态可直接展示。</remarks>
/// <param name="Username">Login name.</param>
/// <param name="Roles">Roles used for ACL placeholders.</param>
/// <param name="IsSuperuser">True when ACL checks are bypassed.</param>
/// <param name="Enabled">False disables password login.</param>
/// <param name="CreatedAt">Creation timestamp, UTC.</param>
/// <param name="UpdatedAt">Last password or flag change, UTC.</param>
public sealed record UserInfo(
    string Username,
    string[] Roles,
    bool IsSuperuser,
    bool Enabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Body for creating an MQTT account.</summary>
/// <remarks>密码只在这里以明文传输，服务端立刻做 PBKDF2 哈希。</remarks>
/// <param name="Username">Login name, unique and case-sensitive.</param>
/// <param name="Password">Plaintext password, at least eight characters.</param>
/// <param name="Roles">Optional roles; <c>admin</c> grants superuser.</param>
/// <param name="IsSuperuser">Explicitly bypass ACL checks.</param>
/// <param name="Enabled">Create the account enabled.</param>
public sealed record CreateUserRequest(
    string Username,
    string Password,
    string[]? Roles = null,
    bool IsSuperuser = false,
    bool Enabled = true);

/// <summary>Body for updating an MQTT account; omitted fields stay unchanged.</summary>
/// <remarks>密码为空表示不修改；不能通过此接口改用户名。</remarks>
/// <param name="Password">New plaintext password, or null to keep it.</param>
/// <param name="Roles">New roles, or null to keep them.</param>
/// <param name="IsSuperuser">New superuser flag, or null to keep it.</param>
/// <param name="Enabled">New enabled flag, or null to keep it.</param>
public sealed record UpdateUserRequest(
    string? Password = null,
    string[]? Roles = null,
    bool? IsSuperuser = null,
    bool? Enabled = null);

/// <summary>One ACL rule in the management API.</summary>
/// <remarks>枚举以 <c>allow</c>/<c>deny</c>、<c>publish</c>/<c>subscribe</c>/<c>both</c> 返回。</remarks>
/// <param name="Effect">Allow or deny.</param>
/// <param name="Action">Publish, subscribe or both.</param>
/// <param name="Topic">Topic filter with optional placeholders.</param>
/// <param name="Username">Optional username glob.</param>
/// <param name="ClientId">Optional client identifier glob.</param>
public sealed record AclRuleInfo(
    string Effect,
    string Action,
    string Topic,
    string? Username = null,
    string? ClientId = null);

/// <summary>Current default policy and ordered ACL rules.</summary>
/// <remarks>规则顺序就是求值顺序，第一条匹配的规则生效。</remarks>
/// <param name="DefaultPolicy">Policy used when no rule matches.</param>
/// <param name="Rules">Rules in evaluation order.</param>
public sealed record AclInfo(string DefaultPolicy, AclRuleInfo[] Rules);

/// <summary>Body for replacing the whole ACL rule set.</summary>
/// <remarks>一次替换保证顺序与服务端快照一致，避免逐条修改出现中间状态。</remarks>
/// <param name="DefaultPolicy">Policy used when no rule matches.</param>
/// <param name="Rules">New rules in evaluation order; null means an empty list.</param>
public sealed record AclUpdateRequest(string DefaultPolicy, AclRuleInfo[]? Rules);
