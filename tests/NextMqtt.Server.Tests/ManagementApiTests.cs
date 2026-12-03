using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NextMqtt.Broker.Security;
using NextMqtt.Server.Api;

namespace NextMqtt.Server.Tests;

/// <summary>Covers management API authentication, ACL and user endpoints end to end.</summary>
public sealed class ManagementApiTests : IDisposable
{
    /// <summary>Password configured for the in-memory dashboard admin.</summary>
    private const string Password = "management-api-password";

    /// <summary>In-process application with MQTT listeners and persistent stores disabled.</summary>
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Starts the application with deterministic test settings.</summary>
    public ManagementApiTests()
    {
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Server:Tcp:Enabled", "false");
                builder.UseSetting("Server:Tls:Enabled", "false");
                builder.UseSetting("Server:WebSocket:Enabled", "false");
                builder.UseSetting("Server:Http:Port", "0");
                builder.UseSetting("Server:Http:WebSocketPort", "0");
                builder.UseSetting("Storage:Users:Mode", "Memory");
                builder.UseSetting("Storage:Acl:Mode", "Memory");
                builder.UseSetting("Cluster:Enabled", "false");
                builder.UseSetting("Authentication:AllowAnonymous", "true");
                builder.UseSetting("Admin:PasswordHash", PasswordHasher.Hash(Password, 10_000));
                builder.UseSetting("Admin:TokenSecret", "management-test-token-secret-0123456789");
            });
    }

    /// <summary>ACL documents can be replaced and invalid filters are rejected.</summary>
    [Fact]
    public async Task Acl_roundtrips_and_rejects_invalid_rules()
    {
        using var client = await AuthenticatedClientAsync();

        var initial = await client.GetFromJsonAsync<AclInfo>("/api/v1/acl");
        Assert.NotNull(initial);

        var document = new AclUpdateRequest(
            "deny",
            [
                new AclRuleInfo("allow", "both", "devices/${clientid}/#", "device-*"),
                new AclRuleInfo("deny", "publish", " audit/# "),
            ]);

        var response = await client.PutAsJsonAsync("/api/v1/acl", document);
        response.EnsureSuccessStatusCode();

        var saved = await response.Content.ReadFromJsonAsync<AclInfo>();
        Assert.NotNull(saved);
        Assert.Equal("deny", saved.DefaultPolicy);
        Assert.Equal(2, saved.Rules.Length);
        Assert.Equal("audit/#", saved.Rules[1].Topic);

        var reloaded = await client.GetFromJsonAsync<AclInfo>("/api/v1/acl");
        Assert.NotNull(reloaded);
        Assert.Equal("devices/${clientid}/#", reloaded.Rules[0].Topic);

        var invalid = await client.PutAsJsonAsync(
            "/api/v1/acl",
            new AclUpdateRequest("deny", [new AclRuleInfo("allow", "both", "a/#/b")]));

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    /// <summary>Users can be created, updated and deleted through the admin API.</summary>
    [Fact]
    public async Task Users_are_managed_through_the_admin_api()
    {
        using var client = await AuthenticatedClientAsync();

        var create = await client.PostAsJsonAsync(
            "/api/v1/users",
            new CreateUserRequest("device-api", "device-password", ["devices"]));

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<UserInfo>();
        Assert.NotNull(created);
        Assert.Equal("device-api", created.Username);

        var duplicate = await client.PostAsJsonAsync(
            "/api/v1/users",
            new CreateUserRequest("device-api", "device-password"));

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var update = await client.PutAsJsonAsync(
            "/api/v1/users/device-api",
            new UpdateUserRequest("new-device-password", ["operators"], IsSuperuser: true, Enabled: false));

        update.EnsureSuccessStatusCode();
        var updated = await update.Content.ReadFromJsonAsync<UserInfo>();
        Assert.NotNull(updated);
        Assert.Equal(["operators"], updated.Roles);
        Assert.True(updated.IsSuperuser);
        Assert.False(updated.Enabled);

        var list = await client.GetFromJsonAsync<UserInfo[]>("/api/v1/users");
        Assert.NotNull(list);
        Assert.Single(list);

        var delete = await client.DeleteAsync("/api/v1/users/device-api");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var after = await client.GetFromJsonAsync<UserInfo[]>("/api/v1/users");
        Assert.NotNull(after);
        Assert.Empty(after);
    }

    /// <summary>Management endpoints reject requests without a bearer token.</summary>
    [Fact]
    public async Task Management_endpoints_require_authentication()
    {
        using var client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/acl")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/config")).StatusCode);
    }

    /// <summary>Logs in and returns a client with the bearer token attached.</summary>
    private async Task<HttpClient> AuthenticatedClientAsync()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("admin", Password));

        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(login);

        client.DefaultRequestHeaders.Authorization = new("Bearer", login.Token);
        return client;
    }

    /// <summary>Disposes the in-process application.</summary>
    public void Dispose() => _factory.Dispose();
}
