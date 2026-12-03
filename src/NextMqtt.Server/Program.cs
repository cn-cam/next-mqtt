using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.FileProviders;
using NextMqtt.Broker;
using NextMqtt.Broker.Clustering;
using NextMqtt.Broker.Connections;
using NextMqtt.Broker.Options;
using NextMqtt.Broker.Security;
using NextMqtt.Broker.Integrations;
using Microsoft.Extensions.Logging;
using NextMqtt.Broker.Storage;
using NextMqtt.Server.Api;
using NextMqtt.Server.Diagnostics;
using NextMqtt.Server.Hosting;
using NextMqtt.Server.Networking;
using NextMqtt.Server.Options;
using NextMqtt.Server.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddEnvironmentVariables("NEXTMQTT_");

var serverOptions = builder.Configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>() ?? new ServerOptions();
var brokerOptions = builder.Configuration.GetSection(BrokerOptions.SectionName).Get<BrokerOptions>() ?? new BrokerOptions();
var authenticationOptions = builder.Configuration.GetSection(AuthenticationOptions.SectionName).Get<AuthenticationOptions>() ?? new AuthenticationOptions();
var aclOptions = builder.Configuration.GetSection(AclOptions.SectionName).Get<AclOptions>() ?? new AclOptions();
var adminOptions = builder.Configuration.GetSection(AdminOptions.SectionName).Get<AdminOptions>() ?? new AdminOptions();
var clusterOptions = builder.Configuration.GetSection(ClusterOptions.SectionName).Get<ClusterOptions>() ?? new ClusterOptions();
brokerOptions.RateLimits = builder.Configuration.GetSection(RateLimitOptions.SectionName).Get<RateLimitOptions>()
    ?? brokerOptions.RateLimits;
var storageOptions = builder.Configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>()
    ?? new StorageOptions();
var integrationsOptions = builder.Configuration.GetSection(IntegrationsOptions.SectionName).Get<IntegrationsOptions>()
    ?? new IntegrationsOptions();
var tracingOptions = builder.Configuration.GetSection(TracingOptions.SectionName).Get<TracingOptions>()
    ?? new TracingOptions();

if (tracingOptions.Enabled)
{
    if (!Uri.TryCreate(tracingOptions.Endpoint, UriKind.Absolute, out var tracingUri)
        || (tracingUri.Scheme != Uri.UriSchemeHttp && tracingUri.Scheme != Uri.UriSchemeHttps))
    {
        throw new InvalidOperationException(
            $"Tracing:Endpoint must be an absolute HTTP(S) URL, got '{tracingOptions.Endpoint}'.");
    }

    if (tracingOptions.SampleRatio is < 0 or > 1)
    {
        throw new InvalidOperationException(
            $"Tracing:SampleRatio must be between 0 and 1, got {tracingOptions.SampleRatio}.");
    }
}

var enhancedAuthenticators = new List<IEnhancedAuthenticator>();

if (authenticationOptions.Jwt.Enabled)
{
    enhancedAuthenticators.Add(new JwtEnhancedAuthenticator(authenticationOptions.Jwt));
}

if (bool.TryParse(Environment.GetEnvironmentVariable("NEXTMQTT_ALLOW_ANONYMOUS"), out var allowAnonymous))
{
    authenticationOptions.AllowAnonymous = allowAnonymous;
}

ReloadingCertificate? httpsCertificate = null;

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 16 * 1024 * 1024;
    kestrel.ListenAnyIP(serverOptions.Http.Port);

    if (serverOptions.Http.WebSocketPort > 0 && serverOptions.Http.WebSocketPort != serverOptions.Http.Port)
    {
        kestrel.ListenAnyIP(serverOptions.Http.WebSocketPort);
    }

    if (serverOptions.Http.TlsPort is { } tlsPort && !string.IsNullOrEmpty(serverOptions.Http.CertificatePath))
    {
        var certificate = new ReloadingCertificate(
            serverOptions.Http.CertificatePath,
            serverOptions.Http.CertificateKeyPath,
            serverOptions.Http.CertificatePassword,
            serverOptions.Http.Domain,
            serverOptions.Http.CertificateReloadSeconds);
        httpsCertificate = certificate;

        var initialCertificate = certificate.Current?.Certificate
            ?? throw new InvalidOperationException("HTTPS certificate could not be loaded.");

        kestrel.ListenAnyIP(tlsPort, listen => listen.UseHttps(options =>
        {
            // Kestrel validates that a certificate is configured before the
            // server starts. The selector below supplies the live certificate;
            // this initial value only satisfies that validation.
            options.ServerCertificate = initialCertificate;
            options.OnAuthenticate = (_, ssl) =>
            {
                if (certificate.Current is { } snapshot)
                {
                    ssl.ServerCertificateContext = snapshot.Context;
                }
            };
        }));
    }
});

builder.Services.AddProblemDetails();
builder.Services.Configure<JsonOptions>(json =>
{
    json.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    json.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.AddCors(options =>
{
    options.AddPolicy("dashboard", policy =>
    {
        if (serverOptions.Http.AllowedOrigins.Count > 0)
        {
            policy.WithOrigins(serverOptions.Http.AllowedOrigins.ToArray())
                .AllowAnyHeader()
                .AllowAnyMethod();
        }
    });
});

builder.Services.AddSingleton(serverOptions);
builder.Services.AddSingleton(brokerOptions);
builder.Services.AddSingleton(adminOptions);
builder.Services.AddSingleton(_ => new AdminRateLimiter(adminOptions));

var logBuffer = new LogBuffer(2000);

if (builder.Configuration.GetValue<bool>("Logging:JsonConsole"))
{
    // The host registers a simple console provider by default; replace it so
    // scopes (clientId, nodeId, messageId) are emitted as structured fields.
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(options =>
    {
        options.IncludeScopes = true;
        options.UseUtcTimestamp = true;
        options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
    });
}

builder.Logging.AddProvider(new LogBufferProvider(logBuffer));
builder.Services.AddSingleton(logBuffer);

if (tracingOptions.Enabled)
{
    builder.Services.AddSingleton(tracingOptions);
    builder.Services.AddHostedService<OtlpTraceExporter>();
}

var userStore = CreateUserStore();
var builtinAuthenticator = new ClientAuthenticator(authenticationOptions, userStore);
builder.Services.AddSingleton<IUserStore>(userStore);

/// <summary>Builds the runtime account store and seeds it from configuration.</summary>
/// <remarks>账号文件只在首次创建时使用配置内容，之后以文件为准。</remarks>
IUserStore CreateUserStore()
{
    var now = DateTimeOffset.UtcNow;
    var seed = authenticationOptions.Users
        .Where(user => !string.IsNullOrWhiteSpace(user.Username))
        .Select(user => UserAccount.FromOptions(
            user,
            authenticationOptions.Superusers.Contains(user.Username, StringComparer.Ordinal)
                || user.Roles.Contains("admin", StringComparer.OrdinalIgnoreCase),
            now));

    return new UserStore(
        storageOptions.Users.Mode == StorageMode.File ? storageOptions.Users.Path : null,
        seed);
}

var aclStore = CreateAclStore();
var builtinAuthorizer = new StoreTopicAuthorizer(aclStore);
builder.Services.AddSingleton<IAclRuleStore>(aclStore);

/// <summary>Builds the runtime ACL store and seeds it from configuration.</summary>
/// <remarks>规则文件只在首次创建时使用 Acl 配置，之后以文件为准。</remarks>
IAclRuleStore CreateAclStore() => new AclStore(
    storageOptions.Acl.Mode == StorageMode.File ? storageOptions.Acl.Path : null,
    aclOptions);

var switchableAuthenticator = new SwitchableAuthenticator(builtinAuthenticator);
var switchableAuthorizer = new SwitchableAuthorizer(builtinAuthorizer);

builder.Services.AddSingleton(switchableAuthenticator);
builder.Services.AddSingleton<IClientAuthenticator>(switchableAuthenticator);
builder.Services.AddSingleton(switchableAuthorizer);
builder.Services.AddSingleton<ITopicAuthorizer>(switchableAuthorizer);
builder.Services.AddSingleton(sp => new PluginRuntime(
    () => builder.Configuration.GetSection(PluginOptions.SectionName).Get<PluginOptions>()
        ?? new PluginOptions(),
    sp.GetRequiredService<ILoggerFactory>(),
    switchableAuthenticator,
    switchableAuthorizer,
    builtinAuthenticator,
    builtinAuthorizer));
builder.Services.AddSingleton(clusterOptions);
builder.Services.AddSingleton(_ => new HttpClient
{
    Timeout = TimeSpan.FromSeconds(Math.Max(1, clusterOptions.RequestTimeoutSeconds)),
});
builder.Services.AddSingleton(sp => new ClusterRouter(
    clusterOptions,
    sp.GetRequiredService<ILogger<ClusterRouter>>(),
    sp.GetRequiredService<HttpClient>(),
    sp.GetRequiredService<IUserStore>(),
    sp.GetRequiredService<IAclRuleStore>()));
builder.Services.AddSingleton<IClusterRouter>(sp => sp.GetRequiredService<ClusterRouter>());

if (storageOptions.Retained.Mode == StorageMode.File)
{
    builder.Services.AddSingleton<IRetainedJournal>(sp =>
    {
        var journal = new FileRetainedJournal(
            storageOptions.Retained.Path,
            storageOptions.Retained.CompactThresholdBytes);

        sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(journal.Dispose);
        return journal;
    });
}

if (storageOptions.Replicas.Mode == StorageMode.File)
{
    builder.Services.AddSingleton<ISessionReplicaStore>(
        _ => new FileSessionReplicaStore(
            storageOptions.Replicas.Path,
            storageOptions.Replicas.ShardCount));
}

if (integrationsOptions.Webhooks.Count > 0)
{    builder.Services.AddSingleton(sp =>
    {
        var dispatcher = new WebhookDispatcher(
            integrationsOptions,
            new HttpClient { Timeout = Timeout.InfiniteTimeSpan },
            sp.GetRequiredService<ILogger<WebhookDispatcher>>());

        sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
            dispatcher.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)));

        return dispatcher;
    });
}

if (integrationsOptions.Nats.Enabled)
{
    builder.Services.AddSingleton(sp =>
    {
        var bridge = new NatsBridge(
            integrationsOptions.Nats,
            sp.GetRequiredService<ILogger<NatsBridge>>());

        sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
            bridge.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)));

        return bridge;
    });
}

if (integrationsOptions.Kafka.Enabled)
{
    builder.Services.AddSingleton(sp =>
    {
        var bridge = new KafkaBridge(
            integrationsOptions.Kafka,
            sp.GetRequiredService<ILogger<KafkaBridge>>());

        sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
            bridge.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)));

        return bridge;
    });
}

if (integrationsOptions.Rabbit.Enabled)
{
    builder.Services.AddSingleton(sp =>
    {
        var bridge = new RabbitBridge(
            integrationsOptions.Rabbit,
            sp.GetRequiredService<ILogger<RabbitBridge>>());

        sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
            bridge.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)));

        return bridge;
    });
}

if (integrationsOptions.Rules.Count > 0)
{
    builder.Services.AddSingleton(sp => new RuleEngine(
        integrationsOptions,
        sp.GetRequiredService<ILogger<RuleEngine>>()));
}

if (storageOptions.Session.Mode == StorageMode.File)
{
    builder.Services.AddSingleton<ISessionSnapshotStore>(
        new FileSessionSnapshotStore(storageOptions.Session.Path));
}

builder.Services.AddSingleton(sp =>
{
    var cluster = sp.GetRequiredService<IClusterRouter>();
    var broker = new MqttBroker(
        brokerOptions,
        sp.GetRequiredService<IClientAuthenticator>(),
        sp.GetRequiredService<ITopicAuthorizer>(),
        cluster,
        sp.GetRequiredService<ILogger<MqttBroker>>(),
        sp.GetService<IRetainedJournal>(),
        sp.GetService<ISessionSnapshotStore>(),
        storageOptions.Session.SnapshotSeconds,
        enhancedAuthenticators,
        sp.GetService<WebhookDispatcher>(),
        sp.GetService<RuleEngine>(),
        sp.GetService<NatsBridge>(),
        sp.GetService<KafkaBridge>(),
        sp.GetService<RabbitBridge>(),
        sp.GetService<ISessionReplicaStore>());

    if (cluster is ClusterRouter clusterRouter)
    {
        clusterRouter.AttachBroker(broker);
    }

    return broker;
});
builder.Services.AddSingleton(sp => AdminAuthService.Create(
    adminOptions,
    sp.GetRequiredService<ILoggerFactory>().CreateLogger<AdminAuthService>()));
builder.Services.AddSingleton<BrokerLifecycleService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BrokerLifecycleService>());
builder.Services.AddHostedService<MqttTcpListenerService>();

var app = builder.Build();
var broker = app.Services.GetRequiredService<MqttBroker>();

// Construct the plugin runtime before serving: plugins must be active from the
// first connection, not from the first /plugins request.
app.Services.GetRequiredService<PluginRuntime>();
var adminAuth = app.Services.GetRequiredService<AdminAuthService>();
var adminLimiter = app.Services.GetRequiredService<AdminRateLimiter>();
var clusterRouter = app.Services.GetRequiredService<ClusterRouter>();
var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.1.2";

if (httpsCertificate is not null)
{
    httpsCertificate.AttachLogger(app.Logger);
    httpsCertificate.StartWatching();
    app.Lifetime.ApplicationStopping.Register(httpsCertificate.Dispose);
}

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(20),
});

app.UseCors("dashboard");

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/v1"))
    {
        var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        if (adminOptions.TrustForwardedFor
            && context.Request.Headers.TryGetValue("X-Forwarded-For", out var forwarded))
        {
            var first = forwarded.ToString().Split(',')[0].Trim();

            if (IPAddress.TryParse(first, out var parsed))
            {
                address = parsed.ToString();
            }
        }

        var login = string.Equals(
            context.Request.Path.Value,
            "/api/v1/auth/login",
            StringComparison.OrdinalIgnoreCase);

        if (!adminLimiter.TryAcquire(address, login, out var retryAfter))
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers["Retry-After"] = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
            await context.Response.WriteAsJsonAsync(
                new ApiError("rate_limited", "Too many requests; retry later."));
            return;
        }
    }

    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; worker-src 'self' blob:; connect-src 'self' ws: wss:; font-src 'self'; base-uri 'none'; frame-ancestors 'none'";

    if (context.Request.Path.StartsWithSegments("/api/v1") && !IsPublicApi(context.Request.Path))
    {
        var principal = adminAuth.Authenticate(context.Request);

        if (principal is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            await context.Response.WriteAsJsonAsync(
                new ApiError("unauthorized", "A valid bearer token or API key is required."));
            return;
        }

        context.Items["principal"] = principal;
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

if (clusterRouter.Enabled)
{
    ClusterEndpoints.Map(app, clusterRouter, broker, userStore, aclStore);
}

var dashboardDist = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "..", "web", "dist"));

if (Directory.Exists(dashboardDist))
{
    app.UseDefaultFiles(new DefaultFilesOptions
    {
        FileProvider = new PhysicalFileProvider(dashboardDist),
    });

    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(dashboardDist),
    });
}

if (serverOptions.WebSocket.Enabled)
{
    app.Map(serverOptions.WebSocket.Path, async context =>
    {        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("This endpoint expects a WebSocket upgrade.");
            return;
        }

        var subProtocol = context.WebSockets.WebSocketRequestedProtocols.Contains("mqtt", StringComparer.OrdinalIgnoreCase)
            ? "mqtt"
            : null;

        using var webSocket = await context.WebSockets.AcceptWebSocketAsync(subProtocol);
        await using var stream = new WebSocketStream(webSocket);

        var connection = new ClientConnection(
            stream,
            context.Connection.RemoteIpAddress?.ToString() ?? "websocket",
            broker,
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger<ClientConnection>());

        await connection.RunAsync(context.RequestAborted);
    });
}

var api = app.MapGroup("/api/v1");

api.MapGet("/health", () => Results.Ok(new { status = "ok", version }));
api.MapGet("/ready", (MqttBroker b) => Results.Ok(new { status = "ready", sessions = b.Sessions.Count }));
api.MapGet("/version", () => Results.Ok(new VersionInfo(
    "NextMQTT",
    version,
    System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
    app.Environment.EnvironmentName)));

api.MapPost("/auth/login", (LoginRequest request, AdminAuthService auth) =>
{
    if (string.IsNullOrEmpty(request.Username)
        || string.IsNullOrEmpty(request.Password)
        || !auth.ValidateCredentials(request.Username, request.Password))
    {
        return Results.Json(
            new ApiError("invalid_credentials", "Invalid username or password."),
            statusCode: StatusCodes.Status401Unauthorized);
    }

    var token = auth.IssueToken(out var expiresAt);
    return Results.Ok(new LoginResponse(token, expiresAt, request.Username));
});

api.MapGet("/auth/me", (HttpContext context) =>
{
    var principal = context.Items["principal"] as ClientPrincipal;
    return Results.Ok(new
    {
        username = principal?.Username,
        superuser = principal?.IsSuperuser ?? false,
    });
});

api.MapGet("/stats", (MqttBroker b) => Results.Ok(b.GetStats()));

api.MapGet("/clients", (MqttBroker b, string? search, int page = 1, int pageSize = 50) =>
{
    page = Math.Max(1, page);
    pageSize = Math.Clamp(pageSize, 1, 200);

    var query = b.GetClients().AsEnumerable();

    if (!string.IsNullOrWhiteSpace(search))
    {
        query = query.Where(client =>
            client.ClientId.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (client.Username?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (client.RemoteAddress?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    var filtered = query.ToList();
    var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

    return Results.Ok(new PagedResponse<NextMqtt.Broker.Diagnostics.ClientSnapshot>(
        items, filtered.Count, page, pageSize));
});

api.MapGet("/clients/{clientId}", (string clientId, MqttBroker b) =>
{
    var client = b.GetClients().FirstOrDefault(item => string.Equals(item.ClientId, clientId, StringComparison.Ordinal));
    return client is null ? Results.NotFound() : Results.Ok(client);
});

api.MapDelete("/clients/{clientId}", async (string clientId, MqttBroker b, CancellationToken cancellationToken) =>
    await b.KickClientAsync(clientId, cancellationToken)
        ? Results.NoContent()
        : Results.NotFound());

api.MapGet("/subscriptions", (MqttBroker b, string? search, int page = 1, int pageSize = 100) =>
{
    page = Math.Max(1, page);
    pageSize = Math.Clamp(pageSize, 1, 500);

    var query = b.GetSubscriptions().AsEnumerable();

    if (!string.IsNullOrWhiteSpace(search))
    {
        query = query.Where(subscription =>
            subscription.ClientId.Contains(search, StringComparison.OrdinalIgnoreCase)
            || subscription.Filter.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    var filtered = query.ToList();
    var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

    return Results.Ok(new PagedResponse<NextMqtt.Broker.Diagnostics.SubscriptionSnapshot>(
        items, filtered.Count, page, pageSize));
});

api.MapGet("/retained", (MqttBroker b, string? search, int page = 1, int pageSize = 100) =>
{
    page = Math.Max(1, page);
    pageSize = Math.Clamp(pageSize, 1, 500);

    var query = b.GetRetained().AsEnumerable();

    if (!string.IsNullOrWhiteSpace(search))
    {
        query = query.Where(message => message.Topic.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    var filtered = query.ToList();
    var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

    return Results.Ok(new PagedResponse<NextMqtt.Broker.Diagnostics.RetainedSnapshot>(
        items, filtered.Count, page, pageSize));
});

api.MapDelete("/retained", (string topic, MqttBroker b) =>
    b.DeleteRetained(topic) ? Results.NoContent() : Results.NotFound());

api.MapPost("/publish", async (PublishRequest request, MqttBroker b, CancellationToken cancellationToken) =>
{
    if (request.QoS is < 0 or > 2)
    {
        return Results.BadRequest(new ApiError("invalid_qos", "QoS must be 0, 1 or 2."));
    }

    byte[] payload;

    try
    {
        payload = string.Equals(request.Encoding, "base64", StringComparison.OrdinalIgnoreCase)
            ? Convert.FromBase64String(request.Payload ?? string.Empty)
            : Encoding.UTF8.GetBytes(request.Payload ?? string.Empty);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new ApiError("invalid_payload", "Payload is not valid base64."));
    }

    try
    {
        await b.PublishAsync(request.Topic, payload, (NextMqtt.Core.Protocol.MqttQoS)request.QoS, request.Retain, cancellationToken);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new ApiError("invalid_topic", ex.Message));
    }

    return Results.Ok(new { topic = request.Topic, bytes = payload.Length, qos = request.QoS, retain = request.Retain });
});

api.MapGet("/cluster", (MqttBroker b) => Results.Ok(b.GetCluster()));

api.MapGet("/logs", (LogBuffer buffer, string? level, string? search, int limit = 200) =>
{
    var floor = LogBuffer.ParseLevel(level);
    var entries = buffer.Snapshot(floor, search, limit);

    return Results.Ok(new
    {
        entries,
        total = buffer.Total,
        capacity = buffer.Capacity,
        level = floor ?? "Trace",
    });
});

api.MapGet("/plugins", (PluginRuntime runtime) => Results.Ok(runtime.Status()));

api.MapPost("/plugins/reload", (PluginRuntime runtime) =>
{
    try
    {
        return Results.Ok(runtime.Reload());
    }
    catch (Exception ex) when (ex is IOException or BadImageFormatException or System.Text.Json.JsonException)
    {
        return Results.Problem(
            title: "Plugin reload failed",
            detail: ex.Message,
            statusCode: StatusCodes.Status500InternalServerError);
    }
});

api.MapGet("/users", (IUserStore store) =>
    Results.Ok(store.List().Select(ToUserInfo)));

api.MapPost("/users", async (
    CreateUserRequest request,
    IUserStore store,
    ClusterRouter cluster,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    var username = request.Username?.Trim() ?? string.Empty;

    if (!IsValidUsername(username))
    {
        return Results.BadRequest(new ApiError("invalid_username", "Username must be 1-128 characters without control characters or slashes."));
    }

    if (string.IsNullOrEmpty(request.Password) || request.Password.Length < 8)
    {
        return Results.BadRequest(new ApiError("invalid_password", "Password must be at least 8 characters."));
    }

    if (store.Find(username) is not null)
    {
        return Results.Conflict(new ApiError("user_exists", "A user with this username already exists."));
    }

    var now = DateTimeOffset.UtcNow;
    var account = new UserAccount
    {
        Username = username,
        PasswordHash = PasswordHasher.Hash(request.Password),
        Roles = NormalizeRoles(request.Roles),
        IsSuperuser = request.IsSuperuser,
        Enabled = request.Enabled,
        CreatedAt = now,
        UpdatedAt = now,
    };

    store.Upsert(account);
    logger.LogInformation("MQTT user {Username} created", username);
    await cluster.BroadcastUsersAsync(store.List(), cancellationToken).ConfigureAwait(false);
    return Results.Created($"/api/v1/users/{Uri.EscapeDataString(username)}", ToUserInfo(account));
});

api.MapPut("/users/{username}", async (
    string username,
    UpdateUserRequest request,
    IUserStore store,
    ClusterRouter cluster,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    var existing = store.Find(username);

    if (existing is null)
    {
        return Results.NotFound(new ApiError("user_not_found", "User does not exist."));
    }

    if (!string.IsNullOrEmpty(request.Password) && request.Password.Length < 8)
    {
        return Results.BadRequest(new ApiError("invalid_password", "Password must be at least 8 characters."));
    }

    var updated = existing with
    {
        PasswordHash = string.IsNullOrEmpty(request.Password)
            ? existing.PasswordHash
            : PasswordHasher.Hash(request.Password),
        Roles = request.Roles is null ? existing.Roles : NormalizeRoles(request.Roles),
        IsSuperuser = request.IsSuperuser ?? existing.IsSuperuser,
        Enabled = request.Enabled ?? existing.Enabled,
        UpdatedAt = DateTimeOffset.UtcNow,
    };

    store.Upsert(updated);
    logger.LogInformation("MQTT user {Username} updated", username);
    await cluster.BroadcastUsersAsync(store.List(), cancellationToken).ConfigureAwait(false);
    return Results.Ok(ToUserInfo(updated));
});

api.MapDelete("/users/{username}", async (
    string username,
    IUserStore store,
    ClusterRouter cluster,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    if (!store.Delete(username))
    {
        return Results.NotFound(new ApiError("user_not_found", "User does not exist."));
    }

    logger.LogInformation("MQTT user {Username} deleted", username);
    await cluster.BroadcastUsersAsync(store.List(), cancellationToken).ConfigureAwait(false);
    return Results.NoContent();
});

api.MapGet("/acl", (IAclRuleStore store) => Results.Ok(ToAclInfo(store.Current)));

api.MapPut("/acl", async (
    AclUpdateRequest? request,
    IAclRuleStore store,
    ClusterRouter cluster,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    if (!TryParseAcl(request, out var settings, out var error))
    {
        return Results.BadRequest(new ApiError("invalid_acl", error));
    }

    try
    {
        store.Replace(settings);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new ApiError("invalid_acl", ex.Message));
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        return Results.Problem(
            title: "ACL update failed",
            detail: ex.Message,
            statusCode: StatusCodes.Status500InternalServerError);
    }

    logger.LogInformation(
        "ACL updated with {Count} rule(s), default policy {Policy}",
        store.Current.Rules.Count,
        store.Current.DefaultPolicy);

    await cluster.BroadcastAclAsync(store.Current, cancellationToken).ConfigureAwait(false);
    return Results.Ok(ToAclInfo(store.Current));
});

api.MapGet("/backup", (MqttBroker b) => Results.Ok(b.CreateBackup()));

api.MapPost("/backup", (MqttBroker b, BrokerBackup backup) =>
{
    var result = b.RestoreBackup(backup);
    return Results.Ok(new { retained = result.Retained, sessions = result.Sessions });
});

api.MapGet("/config", (MqttBroker b) => Results.Ok(new
{
    server = new
    {
        tcp = new { serverOptions.Tcp.Enabled, serverOptions.Tcp.Host, serverOptions.Tcp.Port },
        tls = new { serverOptions.Tls.Enabled, serverOptions.Tls.Port, serverOptions.Tls.Domain },
        websocket = new { serverOptions.WebSocket.Enabled, serverOptions.WebSocket.Path },
        http = new
        {
            serverOptions.Http.Port,
            serverOptions.Http.WebSocketPort,
            serverOptions.Http.TlsPort,
            serverOptions.Http.Domain,
        },
    },
    broker = new
    {
        brokerOptions.MaxPacketSize,
        brokerOptions.MaxInflightMessages,
        brokerOptions.MaxQueuedMessages,
        brokerOptions.MaxSubscriptionsPerSession,
        brokerOptions.MaxTopicAlias,
    },
    cluster = b.GetCluster(),
}));

app.MapGet("/metrics", (HttpContext context, PluginRuntime plugins) =>
{
    if (adminOptions.MetricsRequireAuth && adminAuth.Authenticate(context.Request) is null)
    {
        return Results.Unauthorized();
    }

    var text = PrometheusFormatter.Format(
        broker.GetStats(),
        Math.Max(1, broker.GetCluster().Nodes.Count),
        version,
        plugins.Metrics.Snapshot());
    return Results.Text(text, "text/plain; version=0.0.4; charset=utf-8");
});

app.MapGet("/healthz", () => Results.Ok(new { status = "ok", version }));
app.MapGet("/readyz", (MqttBroker b) => Results.Ok(new { status = "ready", sessions = b.Sessions.Count }));

app.MapFallback(async context =>
{
    if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/mqtt"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    var webRoot = app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");
    var index = new[]
        {
            Path.Combine(webRoot, "index.html"),
            Path.Combine(dashboardDist, "index.html"),
        }
        .FirstOrDefault(File.Exists);

    if (index is not null)
    {
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.SendFileAsync(index);
        return;
    }

    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.WriteAsync(
        """
        <!doctype html>
        <html lang="en">
        <head><meta charset="utf-8"><title>NextMQTT</title>
        <style>body{font-family:system-ui,sans-serif;background:#0b1020;color:#e6edf7;display:grid;place-items:center;height:100vh;margin:0}main{max-width:34rem;padding:2rem}a{color:#6ee7ff}</style>
        </head>
        <body><main>
        <h1>NextMQTT is running</h1>
        <p>The dashboard bundle is not built yet. Start the UI with:</p>
        <pre>cd web
        npm install
        npm run dev</pre>
        <p>API: <a href="/api/v1/stats">/api/v1/stats</a> · Metrics: <a href="/metrics">/metrics</a></p>
        </main></body></html>
        """);
});

/// <summary>Projects a stored account into the API response shape.</summary>
/// <remarks>刻意不包含密码哈希。</remarks>
/// <param name="account">Stored account.</param>
static UserInfo ToUserInfo(UserAccount account) => new(
    account.Username,
    account.Roles,
    account.IsSuperuser,
    account.Enabled,
    account.CreatedAt,
    account.UpdatedAt);

/// <summary>Projects ACL settings into the API response shape.</summary>
/// <remarks>枚举使用小写字符串，便于控制台直接绑定。</remarks>
/// <param name="settings">Current ACL snapshot.</param>
static AclInfo ToAclInfo(AclSettings settings) => new(
    settings.DefaultPolicy.ToString().ToLowerInvariant(),
    settings.Rules
        .Select(rule => new AclRuleInfo(
            rule.Effect.ToString().ToLowerInvariant(),
            rule.Action.ToString().ToLowerInvariant(),
            rule.Topic,
            rule.Username,
            rule.ClientId))
        .ToArray());

/// <summary>Parses and validates an ACL update request.</summary>
/// <remarks>字符串枚举不区分大小写；主题过滤器由存储层做最终 MQTT 校验。</remarks>
/// <param name="request">Request body, or null when no body was sent.</param>
/// <param name="settings">Parsed settings when validation succeeds.</param>
/// <param name="error">Human-readable reason when parsing fails.</param>
static bool TryParseAcl(AclUpdateRequest? request, out AclSettings settings, out string error)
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
static string? NormalizeGlob(string? value)
    => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

/// <summary>Trims, de-duplicates and bounds the role list from a request.</summary>
/// <param name="roles">Requested roles, or null.</param>
static string[] NormalizeRoles(string[]? roles) => roles is null
    ? []
    : roles
        .Where(role => !string.IsNullOrWhiteSpace(role))
        .Select(role => role.Trim())
        .Distinct(StringComparer.Ordinal)
        .Take(32)
        .ToArray();

/// <summary>Checks that a username can be used in a URL path segment.</summary>
/// <remarks>MQTT 用户名可以很宽，但斜杠会让后续的更新与删除路由无法匹配。</remarks>
/// <param name="username">Trimmed username.</param>
static bool IsValidUsername(string username)
    => username.Length is >= 1 and <= 128
       && username.All(character => !char.IsControl(character))
       && !username.Contains('/')
       && !username.Contains('\\');

app.Run();

static bool IsPublicApi(PathString path)
    => path.StartsWithSegments("/api/v1/health")
       || path.StartsWithSegments("/api/v1/ready")
       || path.StartsWithSegments("/api/v1/version")
       || path == "/api/v1/auth/login";

/// <summary>Entry point marker used by integration tests and tooling.</summary>
/// <remarks>测试用 WebApplicationFactory 找程序集入口，不要删。</remarks>
public partial class Program;

