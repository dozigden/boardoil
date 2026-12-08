using System.Net.Http.Json;
using System.Text.Json;
using BoardOil.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Xunit;

namespace BoardOil.Api.Tests;

public sealed class McpCardPreviewIntegrationTests : McpIntegrationTestBase
{
    private const string PreviewUri = "ui://boardoil/card-preview.html?v=1";
    private const string PreviewKey = "io.boardoil/cardPreview";
    private const string WidgetSessionKey = "openai/widgetSessionId";

    [Fact]
    public async Task CardPreview_WhenUserOptsOut_ShouldKeepCardGetAndTextResponse()
    {
        var directory = Directory.CreateTempSubdirectory("boardoil-mcp-test-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "mcp-card-preview.html"), "<html>Card preview</html>");
            using var files = new PhysicalFileProvider(directory.FullName);

            var client = CreateClient();
            Factory.Services.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider = files;
            await RegisterInitialAdminAsync(client);
            var token = await CreateMachinePatAsync(client);
            using var profile = JsonDocument.Parse(await client.GetStringAsync("/api/users/me"));
            Assert.True(profile.RootElement.GetProperty("data").GetProperty("mcpCardPreviewsEnabled").GetBoolean());

            var columnId = await CreateColumnAsync(client);
            var id = await CreateCardAsync(client, token, columnId, "Preview card");
            var args = new { name = "card_get", arguments = new { boardId = 1, id } };

            using var tools = await McpRequestAsync(client, token, "tools/list", new { });
            Assert.Equal(PreviewUri, CardGetDescriptor(tools).GetProperty("_meta").GetProperty("ui").GetProperty("resourceUri").GetString());
            using var list = await McpRequestAsync(client, token, "resources/list", new { });
            var listed = list.RootElement.GetProperty("result").GetProperty("resources").EnumerateArray();
            Assert.Contains(listed, resource => resource.GetProperty("uri").GetString() == PreviewUri);
            using var resource = await McpRequestAsync(client, token, "resources/read", new { uri = PreviewUri });
            var view = resource.RootElement.GetProperty("result").GetProperty("contents")[0];
            Assert.Equal(PreviewUri, view.GetProperty("uri").GetString());
            Assert.Equal("text/html;profile=mcp-app", view.GetProperty("mimeType").GetString());
            Assert.Equal("<html>Card preview</html>", view.GetProperty("text").GetString());
            Assert.Equal(0, view.GetProperty("_meta").GetProperty("openai/widgetMinFrameHeight").GetInt32());

            const string otherRevision = "ui://boardoil/card-preview.html?v=2";
            using var other = await McpRequestAsync(client, token, "resources/read", new { uri = otherRevision });
            var otherView = other.RootElement.GetProperty("result").GetProperty("contents")[0];
            Assert.Equal(otherRevision, otherView.GetProperty("uri").GetString());
            Assert.Equal(view.GetProperty("text").GetString(), otherView.GetProperty("text").GetString());

            using var enabled = await McpRequestAsync(client, token, "tools/call", args);
            var enabledResult = enabled.RootElement.GetProperty("result");
            var snapshot = enabledResult.GetProperty("structuredContent");
            Assert.Equal(1, snapshot.GetProperty("completedChecklistItemCount").GetInt32());
            Assert.Equal(2, snapshot.GetProperty("totalChecklistItemCount").GetInt32());
            var metadata = enabledResult.GetProperty("_meta").GetProperty(PreviewKey);
            Assert.EndsWith($"/boards/1/card/{id}", metadata.GetProperty("cardUrl").GetString(), StringComparison.Ordinal);
            Assert.True(metadata.TryGetProperty("cardTypeStyle", out _));

            var update = await client.PutAsJsonAsync("/api/users/me",
                new { displayName = "Admin", email = "admin@example.test", experimentalFeaturesEnabled = false, mcpCardPreviewsEnabled = false });
            update.EnsureSuccessStatusCode();

            // A profile client written before this option was added omits the flag.
            var legacyUpdate = await client.PutAsJsonAsync("/api/users/me",
                new { displayName = "Updated Admin", email = "admin@example.test", experimentalFeaturesEnabled = false });
            legacyUpdate.EnsureSuccessStatusCode();
            var saved = await legacyUpdate.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(saved.GetProperty("data").GetProperty("mcpCardPreviewsEnabled").GetBoolean());

            using var optedOutTools = await McpRequestAsync(client, token, "tools/list", new { });
            Assert.False(CardGetDescriptor(optedOutTools).TryGetProperty("_meta", out _));
            using var optedOutResource = await McpRequestAsync(client, token, "resources/read", new { uri = PreviewUri });
            Assert.True(optedOutResource.RootElement.TryGetProperty("error", out _));

            using var disabled = await McpRequestAsync(client, token, "tools/call", args);
            var disabledResult = disabled.RootElement.GetProperty("result");
            var disabledMeta = disabledResult.GetProperty("_meta");
            Assert.False(disabledMeta.GetProperty(PreviewKey).GetProperty("enabled").GetBoolean());
            Assert.False(disabledMeta.TryGetProperty(WidgetSessionKey, out _));
            Assert.Equal(enabledResult.GetProperty("content").GetRawText(), disabledResult.GetProperty("content").GetRawText());
            Assert.Equal(enabledResult.GetProperty("structuredContent").GetRawText(), disabledResult.GetProperty("structuredContent").GetRawText());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CardGet_ShouldReturnAnIndependentWidgetSessionForEachPreview()
    {
        var directory = Directory.CreateTempSubdirectory("boardoil-mcp-test-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "mcp-card-preview.html"), "<html>Card preview</html>");
            using var files = new PhysicalFileProvider(directory.FullName);

            var client = CreateClient();
            Factory.Services.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider = files;
            await RegisterInitialAdminAsync(client);
            var token = await CreateMachinePatAsync(client);
            var columnId = await CreateColumnAsync(client);
            var firstId = await CreateCardAsync(client, token, columnId, "First preview card");
            var secondId = await CreateCardAsync(client, token, columnId, "Second preview card");
            var firstArgs = new { name = "card_get", arguments = new { boardId = 1, id = firstId } };
            var secondArgs = new { name = "card_get", arguments = new { boardId = 1, id = secondId } };

            using var first = await McpRequestAsync(client, token, "tools/call", firstArgs);
            using var second = await McpRequestAsync(client, token, "tools/call", secondArgs);
            using var repeated = await McpRequestAsync(client, token, "tools/call", firstArgs);

            var firstSession = GetWidgetSession(first);
            var secondSession = GetWidgetSession(second);
            var repeatedSession = GetWidgetSession(repeated);
            Assert.False(string.IsNullOrWhiteSpace(firstSession));
            Assert.False(string.IsNullOrWhiteSpace(secondSession));
            Assert.False(string.IsNullOrWhiteSpace(repeatedSession));
            Assert.Equal(3, new HashSet<string?> { firstSession, secondSession, repeatedSession }.Count);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string? GetWidgetSession(JsonDocument response) =>
        response.RootElement.GetProperty("result").GetProperty("_meta").GetProperty(WidgetSessionKey).GetString();

    private static async Task<int> CreateColumnAsync(HttpClient client)
    {
        using var column = await client.PostAsJsonAsync("/api/boards/1/columns", new { title = "Todo" });
        column.EnsureSuccessStatusCode();
        return (await column.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetInt32();
    }

    private static async Task<int> CreateCardAsync(HttpClient client, string token, int columnId, string title)
    {
        using var created = await McpRequestAsync(client, token, "tools/call",
            new { name = "card_create", arguments = new { boardId = 1, columnId, title, description = "- [x] Done\n- [ ] Open" } });
        return created.RootElement.GetProperty("result").GetProperty("structuredContent").GetProperty("id").GetInt32();
    }

    private static JsonElement CardGetDescriptor(JsonDocument response) =>
        response.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
            .Single(tool => tool.GetProperty("name").GetString() == "card_get");

    private static async Task<JsonDocument> McpRequestAsync(HttpClient client, string token, string method, object args)
    {
        using var response = await McpJsonRpcClient.SendRequestAsync(client, method, args, method, token);
        response.EnsureSuccessStatusCode();
        return await McpJsonRpcClient.ParseJsonAsync(response);
    }
}
