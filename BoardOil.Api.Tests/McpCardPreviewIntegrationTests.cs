using System.Net.Http.Json;
using System.Text.Json;
using BoardOil.Api.Tests.Infrastructure;
using BoardOil.Contracts.Board;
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
    public async Task CardGet_ShouldAdvertisePreviewAndReturnCardDataEvenWithLegacyOptOut()
    {
        var directory = Directory.CreateTempSubdirectory("boardoil-mcp-test-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "mcp-card-preview.html"), "<html>Card preview</html>");
            using var files = new PhysicalFileProvider(directory.FullName);

            var client = CreateClient();
            Factory.Services.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider = files;
            await RegisterInitialAdminAsync(client);

            using var update = await client.PutAsJsonAsync("/api/users/me",
                new { displayName = "Updated Admin", email = "admin@example.test", experimentalFeaturesEnabled = false, mcpCardPreviewsEnabled = false });
            update.EnsureSuccessStatusCode();
            var savedProfile = (await update.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            Assert.Equal("Updated Admin", savedProfile.GetProperty("displayName").GetString());
            Assert.False(savedProfile.TryGetProperty("mcpCardPreviewsEnabled", out _));

            var token = await CreateMachinePatAsync(client);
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

            using var read = await McpRequestAsync(client, token, "tools/call", args);
            var result = read.RootElement.GetProperty("result");
            var snapshot = result.GetProperty("structuredContent");
            Assert.Equal("Preview card", snapshot.GetProperty("title").GetString());
            var text = result.GetProperty("content")[0];
            Assert.Equal("text", text.GetProperty("type").GetString());
            Assert.Equal(snapshot.GetRawText(), text.GetProperty("text").GetString());
            Assert.Equal(1, snapshot.GetProperty("completedChecklistItemCount").GetInt32());
            Assert.Equal(2, snapshot.GetProperty("totalChecklistItemCount").GetInt32());
            var metadata = result.GetProperty("_meta").GetProperty(PreviewKey);
            Assert.EndsWith($"/boards/1/card/{id}", metadata.GetProperty("cardUrl").GetString(), StringComparison.Ordinal);
            Assert.True(metadata.TryGetProperty("cardTypeStyle", out _));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CardGet_ShouldReuseWidgetSessionOnlyForTheSameBoardAndCard()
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
            using var otherBoard = await client.PostAsJsonAsync("/api/boards", new CreateBoardRequest("Other board"));
            otherBoard.EnsureSuccessStatusCode();
            var otherBoardId = (await otherBoard.Content.ReadFromJsonAsync<ApiEnvelope<BoardDto>>())!.Data!.Id;
            var otherColumnId = await CreateColumnAsync(client, otherBoardId);
            var otherId = await CreateCardAsync(client, token, otherColumnId, "Other board card", otherBoardId);
            var firstArgs = new { name = "card_get", arguments = new { boardId = 1, id = firstId } };
            var secondArgs = new { name = "card_get", arguments = new { boardId = 1, id = secondId } };
            var repeatedArgs = new { name = "card_get", arguments = new { boardId = "1", id = firstId } };
            var otherArgs = new { name = "card_get", arguments = new { boardId = otherBoardId, id = otherId } };

            using var first = await McpRequestAsync(client, token, "tools/call", firstArgs);
            using var second = await McpRequestAsync(client, token, "tools/call", secondArgs);
            using var repeated = await McpRequestAsync(client, token, "tools/call", repeatedArgs);
            using var other = await McpRequestAsync(client, token, "tools/call", otherArgs);

            var firstSession = GetWidgetSession(first);
            var secondSession = GetWidgetSession(second);
            var otherSession = GetWidgetSession(other);
            Assert.Equal(firstId, otherId);
            Assert.False(string.IsNullOrWhiteSpace(firstSession));
            Assert.False(string.IsNullOrWhiteSpace(secondSession));
            Assert.False(string.IsNullOrWhiteSpace(otherSession));
            Assert.Equal(firstSession, GetWidgetSession(repeated));
            Assert.NotEqual(firstSession, secondSession);
            Assert.NotEqual(firstSession, otherSession);
            var repeatedPreview = repeated.RootElement.GetProperty("result").GetProperty("_meta").GetProperty(PreviewKey);
            Assert.EndsWith($"/boards/1/card/{firstId}", repeatedPreview.GetProperty("cardUrl").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string? GetWidgetSession(JsonDocument response) =>
        response.RootElement.GetProperty("result").GetProperty("_meta").GetProperty(WidgetSessionKey).GetString();

    private static async Task<int> CreateColumnAsync(HttpClient client, int boardId = 1)
    {
        using var column = await client.PostAsJsonAsync($"/api/boards/{boardId}/columns", new { title = "Todo" });
        column.EnsureSuccessStatusCode();
        return (await column.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetInt32();
    }

    private static async Task<int> CreateCardAsync(HttpClient client, string token, int columnId, string title, int boardId = 1)
    {
        using var created = await McpRequestAsync(client, token, "tools/call",
            new { name = "card_create", arguments = new { boardId, columnId, title, description = "- [x] Done\n- [ ] Open" } });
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
