using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoardOil.Api.Tests.Infrastructure;
using BoardOil.Mcp.Contracts;
using Xunit;

namespace BoardOil.Api.Tests;

public sealed class McpNoAuthConfigurationIntegrationTests : McpIntegrationTestBase
{
    [Fact]
    public async Task Diagnostics_WhenAuthModeNone_ShouldRemainHiddenAndRefuseCalls()
    {
        var client = CreateClient();
        await RegisterInitialAdminAsync(client);
        using var discoveryResponse = await McpJsonRpcClient.SendRequestAsync(client, "tools/list", new { }, "anonymous-diagnostic-list");
        using var discovery = await McpJsonRpcClient.ParseJsonAsync(discoveryResponse);
        using var callResponse = await McpJsonRpcClient.SendRequestAsync(client, "tools/call",
            new { name = "error_log_list", arguments = new { } }, "anonymous-diagnostic-call");
        using var call = await McpJsonRpcClient.ParseJsonAsync(callResponse);

        Assert.DoesNotContain(discovery.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray(),
            tool => tool.GetProperty("name").GetString() == "error_log_list");
        var error = McpJsonRpcClient.GetStructuredContent(call);
        Assert.True(call.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal("forbidden", error.GetProperty("code").GetString());
    }

    [Fact]
    public async Task DownloadTicket_WhenAuthModeNone_ShouldRefuseIssuance()
    {
        var client = CreateClient();
        await RegisterInitialAdminAsync(client);

        using var response = await McpJsonRpcClient.SendRequestAsync(client, "tools/call",
            new { name = "card_attachment_download", arguments = new { boardId = 1, id = 1 } }, "anonymous-ticket");
        using var payload = await McpJsonRpcClient.ParseJsonAsync(response);

        Assert.True(payload.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        var error = McpJsonRpcClient.GetStructuredContent(payload);
        Assert.Equal("unauthorised", error.GetProperty("code").GetString());
        Assert.Equal(401, error.GetProperty("statusCode").GetInt32());
    }

    [Fact]
    public async Task UploadTicket_WhenAuthModeNone_ShouldRefuseIssuance()
    {
        var client = CreateClient();
        await RegisterInitialAdminAsync(client);

        using var response = await McpJsonRpcClient.SendRequestAsync(client, "tools/call",
            new { name = "card_attachment_upload", arguments = new { boardId = 1, cardId = 1, fileName = "file.bin", byteLength = 1 } },
            "anonymous-upload-ticket");
        using var payload = await McpJsonRpcClient.ParseJsonAsync(response);

        var error = McpJsonRpcClient.GetStructuredContent(payload);
        Assert.True(payload.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal("unauthorised", error.GetProperty("code").GetString());
        Assert.Equal(401, error.GetProperty("statusCode").GetInt32());
    }

    [Fact]
    public async Task ToolsList_WithoutBearerToken_WhenAuthModeNone_ShouldOmitBoardPackageTransfers()
    {
        var client = CreateClient();

        var response = await McpJsonRpcClient.SendRequestAsync(client, "tools/list", new { }, "missing-token-no-auth");
        using var payload = await McpJsonRpcClient.ParseJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(payload.RootElement.TryGetProperty("result", out var result));
        Assert.True(result.TryGetProperty("tools", out var tools));
        Assert.Equal(34, tools.GetArrayLength());
        Assert.DoesNotContain(tools.EnumerateArray(), tool => tool.GetProperty("name").GetString() == ToolNames.BoardExport);
        var boardCreate = McpJsonRpcClient.GetToolByName(payload, ToolNames.BoardCreate);
        var modes = boardCreate.GetProperty("inputSchema").GetProperty("properties").GetProperty("mode").GetProperty("enum");
        Assert.Equal(["normal", "clone"], modes.EnumerateArray().Select(mode => mode.GetString()));
    }

    [Fact]
    public async Task IdentityGet_WithoutBearerToken_WhenAuthModeNone_ShouldReturnConfiguredActor()
    {
        // Arrange
        var client = CreateClient();
        await RegisterInitialAdminAsync(client);

        // Act
        var response = await McpJsonRpcClient.SendRequestAsync(
            client,
            "tools/call",
            new { name = "identity_get", arguments = new { } },
            "identity-get-no-auth");
        using var payload = await McpJsonRpcClient.ParseJsonAsync(response);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var identity = McpJsonRpcClient.GetStructuredContent(payload);
        Assert.Equal("admin", identity.GetProperty("user").GetProperty("userName").GetString());
        Assert.Equal("None", identity.GetProperty("authentication").GetProperty("type").GetString());
        Assert.Empty(identity.GetProperty("authentication").GetProperty("scopes").EnumerateArray());
    }

    [Fact]
    public async Task SystemInfo_WithoutBearerToken_WhenAuthModeNone_ShouldUseConfiguredActor()
    {
        var client = CreateClient();
        await RegisterInitialAdminAsync(client);

        using var response = await McpJsonRpcClient.SendRequestAsync(client, "tools/call",
            new { name = "system_info_get", arguments = new { } }, "system-info-no-auth");
        using var payload = await McpJsonRpcClient.ParseJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(payload.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        var info = McpJsonRpcClient.GetStructuredContent(payload);
        Assert.NotEmpty(info.GetProperty("application").GetProperty("version").GetString()!);
        Assert.Equal("SQLite", info.GetProperty("database").GetProperty("provider").GetString());
    }

    [Fact]
    public async Task LegacyRequests_WhenAuthModeNone_ShouldRemainSessionless()
    {
        // Arrange
        var client = CreateClient();

        // Act
        var initializeResponse = await McpJsonRpcClient.SendLegacyInitializeAsync(
            client,
            "legacy-no-auth-initialize");
        var toolsResponse = await McpJsonRpcClient.SendLegacyRequestAsync(
            client,
            "tools/list",
            new { },
            "legacy-no-auth-tools");

        // Assert
        Assert.Equal(HttpStatusCode.OK, initializeResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, toolsResponse.StatusCode);
        Assert.False(initializeResponse.Headers.Contains("Mcp-Session-Id"));
        Assert.False(toolsResponse.Headers.Contains("Mcp-Session-Id"));
    }

    [Fact]
    public async Task WellKnownMcp_WhenAuthModeNone_ShouldAdvertiseNoAuth()
    {
        var client = CreateClient();

        var response = await client.GetAsync("/.well-known/mcp");
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("None", payload.RootElement.GetProperty("auth").GetProperty("scheme").GetString());
        Assert.Equal("none", payload.RootElement.GetProperty("setup").GetProperty("preferredAuth").GetString());
        Assert.False(payload.RootElement.GetProperty("examples").GetProperty("genericMcpConfig").TryGetProperty("headers", out _));
    }

    protected override BoardOilApiFactory CreateFactory(string databasePath) =>
        new(
            databasePath,
            configurationOverrides: new Dictionary<string, string?>
            {
                ["BoardOilMcp:AuthMode"] = "none"
            });
}

public sealed class McpLegacySseConfigurationIntegrationTests : McpIntegrationTestBase
{
    [Fact]
    public async Task SsePath_WhenLegacySseEnabled_ShouldReturnAuthErrorInsteadOfUnsupportedPath()
    {
        var client = CreateClient();

        var response = await client.GetAsync("/mcp/sse");
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(401, payload.RootElement.GetProperty("statusCode").GetInt32());
        Assert.Contains(
            "Missing bearer token",
            payload.RootElement.GetProperty("message").GetString(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MessagePath_WhenLegacySseEnabled_ShouldReturnAuthErrorInsteadOfUnsupportedPath()
    {
        // Arrange
        var client = CreateClient();

        // Act
        var response = await client.PostAsync("/mcp/message", JsonContent.Create(new { }));
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(401, payload.RootElement.GetProperty("statusCode").GetInt32());
        Assert.Contains(
            "Missing bearer token",
            payload.RootElement.GetProperty("message").GetString(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SsePath_WithPatWhenLegacySseEnabled_ShouldCompleteToolsListRoundTrip()
    {
        // Arrange
        var client = CreateClient();
        await RegisterInitialAdminAsync(client);
        var patToken = await CreateMachinePatAsync(client);
        using var cancellationSource = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var sseClient = await LegacySseTestClient.ConnectAsync(
            client,
            "/mcp/sse",
            patToken,
            cancellationSource.Token);

        // Act
        const string initializeId = "legacy-sse-initialize";
        using var initializePostResponse = await sseClient.SendMessageAsync(
            new
            {
                jsonrpc = "2.0",
                id = initializeId,
                method = "initialize",
                @params = new
                {
                    protocolVersion = McpJsonRpcClient.LegacyProtocolVersion,
                    capabilities = new { },
                    clientInfo = new
                    {
                        name = "BoardOil legacy SSE integration tests",
                        version = "1.0.0"
                    }
                }
            },
            cancellationSource.Token);
        using var initializePayload = await sseClient.ReadResponseAsync(
            initializeId,
            cancellationSource.Token);
        using var initializedPostResponse = await sseClient.SendMessageAsync(
            new
            {
                jsonrpc = "2.0",
                method = "notifications/initialized",
                @params = new { }
            },
            cancellationSource.Token);
        const string toolsListId = "legacy-sse-tools";
        using var toolsListPostResponse = await sseClient.SendMessageAsync(
            new
            {
                jsonrpc = "2.0",
                id = toolsListId,
                method = "tools/list",
                @params = new { }
            },
            cancellationSource.Token);
        using var toolsListPayload = await sseClient.ReadResponseAsync(
            toolsListId,
            cancellationSource.Token);

        // Assert
        Assert.Equal("text/event-stream", sseClient.MediaType);
        Assert.Equal("/mcp/message", sseClient.MessageEndpoint.AbsolutePath);
        Assert.Equal(HttpStatusCode.Accepted, initializePostResponse.StatusCode);
        Assert.Equal(
            McpJsonRpcClient.LegacyProtocolVersion,
            initializePayload.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.Equal(HttpStatusCode.Accepted, initializedPostResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, toolsListPostResponse.StatusCode);
        var tagCreate = McpJsonRpcClient.GetToolByName(toolsListPayload, BoardOil.Mcp.Contracts.ToolNames.TagCreate);
        var presetStyle = tagCreate.GetProperty("inputSchema").GetProperty("properties").GetProperty("style")
            .GetProperty("oneOf").EnumerateArray().Single(style => style.GetProperty("properties").TryGetProperty("presetIndex", out _));
        Assert.Contains(new Uri(client.BaseAddress!, "/style-presets.json").AbsoluteUri,
            presetStyle.GetProperty("properties").GetProperty("presetIndex").GetProperty("description").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LegacyInitialize_WhenLegacySseEnabled_ShouldCreateStatefulSession()
    {
        // Arrange
        var client = CreateClient();
        await RegisterInitialAdminAsync(client);
        var patToken = await CreateMachinePatAsync(client);

        // Act
        var initializeResponse = await McpJsonRpcClient.SendLegacyInitializeAsync(
            client,
            "hybrid-legacy-initialize",
            patToken);
        var sessionId = initializeResponse.Headers.GetValues("Mcp-Session-Id").Single();
        var toolsResponse = await McpJsonRpcClient.SendLegacyRequestAsync(
            client,
            "tools/list",
            new { },
            "hybrid-legacy-tools",
            patToken,
            sessionId: sessionId);

        // Assert
        Assert.Equal(HttpStatusCode.OK, initializeResponse.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(sessionId));
        Assert.Equal(HttpStatusCode.OK, toolsResponse.StatusCode);
        Assert.Equal(sessionId, toolsResponse.Headers.GetValues("Mcp-Session-Id").Single());
    }

    [Fact]
    public async Task ServerDiscover_WhenLegacySseEnabled_ShouldRemainSessionless()
    {
        // Arrange
        var client = CreateClient();
        await RegisterInitialAdminAsync(client);
        var patToken = await CreateMachinePatAsync(client);

        // Act
        var response = await McpJsonRpcClient.SendRequestAsync(
            client,
            "server/discover",
            new { },
            "hybrid-modern-discover",
            patToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Mcp-Session-Id"));
    }

    protected override BoardOilApiFactory CreateFactory(string databasePath) =>
        new(
            databasePath,
            configurationOverrides: new Dictionary<string, string?>
            {
                ["BoardOilMcp:TransportMode"] = "both"
            });
}
