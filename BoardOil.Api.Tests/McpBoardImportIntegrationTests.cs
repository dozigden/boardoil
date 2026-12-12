using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BoardOil.Abstractions.DataAccess;
using BoardOil.Api.Endpoints;
using BoardOil.Api.Tests.Infrastructure;
using BoardOil.Contracts.Auth;
using BoardOil.Contracts.Board;
using BoardOil.Contracts.Card;
using BoardOil.Data.Abstractions.Entities;
using BoardOil.Ef;
using BoardOil.Mcp.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace BoardOil.Api.Tests;

public sealed class McpBoardImportIntegrationTests : McpIntegrationTestBase
{
    private readonly ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
    private long? hostUploadLimit;

    protected override BoardOilApiFactory CreateFactory(string databasePath) => new(databasePath,
        allowInsecureCookies: false,
        configureTestServices: services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<IStartupFilter>(new UploadLimitStartupFilter(() => hostUploadLimit));
        });

    [Theory]
    [InlineData(null)]
    [InlineData("  Imported roadmap  ")]
    public async Task Upload_ShouldImportTheZipAndReturnTheCreatedBoardId(string? name)
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var original = (await api.GetFromJsonAsync<ApiEnvelope<BoardDto>>("/api/boards/1"))!.Data!;
        var token = await CreateMachinePatAsync(api, [MachinePatScopes.McpWrite]);
        var file = new byte[] { 0, 255, 13, 10, 42 };
        await AddArchivedAttachmentAsync(api, file);
        var zip = await ExportAsync(api, token);

        using var payload = await IssueAsync(api, token, zip.Length, name);
        using var upload = CreateUploadRequest(payload, zip);
        await using var db = Factory.Services.GetRequiredService<IDbContextFactory>().CreateDbContext<BoardOilDbContext>();
        Assert.Equal(1, await db.Boards.CountAsync());

        using var response = await CreateHttpsClient().SendAsync(upload);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var receipt = (await response.Content.ReadFromJsonAsync<BoardMutationReceipt>())!;
        Assert.Equal("created", receipt.Outcome);
        Assert.NotEqual(original.Id, receipt.Id);
        var board = (await api.GetFromJsonAsync<ApiEnvelope<BoardDto>>($"/api/boards/{receipt.Id}"))!.Data!;
        Assert.Equal(name?.Trim() ?? original.Name, board.Name);
        var owner = await db.BoardMembers.SingleAsync(member => member.BoardId == receipt.Id);
        Assert.Equal(BoardMemberRole.Owner, owner.Role);
        Assert.Equal(1, owner.UserId);
        var attachment = await db.CardAttachments.SingleAsync(item => item.ArchivedCard != null && item.ArchivedCard.BoardId == receipt.Id);
        Assert.Equal("archived.bin", attachment.OriginalFileName);
        using var download = await api.GetAsync($"/api/boards/{receipt.Id}/attachments/{attachment.Id}/download");
        download.EnsureSuccessStatusCode();
        Assert.Equal(file, await download.Content.ReadAsByteArrayAsync());
        Assert.Empty(await db.TemporaryBoardPackages.ToListAsync());
    }

    [Fact]
    public async Task Upload_WithTwoRequestsForOneTicket_ShouldCreateOnlyOneBoard()
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var token = await CreateMachinePatAsync(api);
        var zip = await ExportAsync(api, token);
        using var payload = await IssueAsync(api, token, zip.Length);
        using var first = CreateUploadRequest(payload, zip);
        using var second = CreateUploadRequest(payload, zip);

        var replies = await Task.WhenAll(CreateHttpsClient().SendAsync(first), CreateHttpsClient().SendAsync(second));

        using var firstResponse = replies[0];
        using var secondResponse = replies[1];
        Assert.Contains(replies, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Contains(replies, response => response.StatusCode == HttpStatusCode.Unauthorized);
        Assert.Equal(2, await BoardCountAsync());
    }

    [Fact]
    public async Task Upload_WithFreshTicketsForTheSamePackage_ShouldCreateTwoBoards()
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var token = await CreateMachinePatAsync(api);
        var zip = await ExportAsync(api, token);
        using var firstTicket = await IssueAsync(api, token, zip.Length);
        using var secondTicket = await IssueAsync(api, token, zip.Length);
        using var first = CreateUploadRequest(firstTicket, zip);
        using var second = CreateUploadRequest(secondTicket, zip);
        var http = CreateHttpsClient();

        using var firstResponse = await http.SendAsync(first);
        using var secondResponse = await http.SendAsync(second);

        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, secondResponse.StatusCode);
        Assert.Equal(3, await BoardCountAsync());
    }

    [Fact]
    public async Task Upload_WithInvalidZip_ShouldReturnFileValidationAndConsumeTicket()
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var token = await CreateMachinePatAsync(api);
        var invalid = new byte[] { 1, 2, 3 };
        using var payload = await IssueAsync(api, token, invalid.Length);
        using var upload = CreateUploadRequest(payload, invalid);
        var http = CreateHttpsClient();

        using var response = await http.SendAsync(upload);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(error.RootElement.GetProperty("validationErrors").TryGetProperty("file", out _));
        Assert.Equal(1, await BoardCountAsync());

        using var retry = CreateUploadRequest(payload, invalid);
        using var retryResponse = await http.SendAsync(retry);
        Assert.Equal(HttpStatusCode.Unauthorized, retryResponse.StatusCode);
    }

    [Fact]
    public async Task Upload_WithMismatchedContentLength_ShouldRejectBeforeClaimingTicket()
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var token = await CreateMachinePatAsync(api);
        var zip = await ExportAsync(api, token);
        using var payload = await IssueAsync(api, token, zip.Length);
        using var wrong = CreateUploadRequest(payload, [1, 2, 3]);
        var http = CreateHttpsClient();

        using var response = await http.SendAsync(wrong);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(error.RootElement.GetProperty("validationErrors").TryGetProperty("content", out _));

        using var correct = CreateUploadRequest(payload, zip);
        using var later = await http.SendAsync(correct);
        Assert.Equal(HttpStatusCode.Created, later.StatusCode);
    }

    [Fact]
    public async Task Upload_AboveHostLimit_ShouldRejectBeforeClaimingTicket()
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var token = await CreateMachinePatAsync(api);
        var zip = await ExportAsync(api, token);
        using var payload = await IssueAsync(api, token, zip.Length);
        using var first = CreateUploadRequest(payload, zip);
        var http = CreateHttpsClient();
        hostUploadLimit = zip.Length - 1;

        using var response = await http.SendAsync(first);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(1, await BoardCountAsync());

        hostUploadLimit = zip.Length;
        using var retry = CreateUploadRequest(payload, zip);
        using var retryResponse = await http.SendAsync(retry);
        Assert.Equal(HttpStatusCode.Created, retryResponse.StatusCode);
    }

    [Fact]
    public async Task Issue_WithOverlongName_ShouldReturnFieldValidation()
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var token = await CreateMachinePatAsync(api);

        using var payload = await IssueAsync(api, token, 5, new string('x', 121));

        Assert.True(payload.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        var error = McpJsonRpcClient.GetStructuredContent(payload);
        Assert.Equal("validation_failed", error.GetProperty("code").GetString());
        Assert.True(error.GetProperty("validationErrors").TryGetProperty("name", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upload_WithExpiredOrRevokedCredentials_ShouldRejectBeforeImport(bool revoke)
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var token = await CreateMachinePatAsync(api);
        var zip = await ExportAsync(api, token);
        using var payload = await IssueAsync(api, token, zip.Length);
        using var upload = CreateUploadRequest(payload, zip);
        if (revoke)
        {
            using var revoked = await api.DeleteAsync("/api/auth/access-tokens/1");
            revoked.EnsureSuccessStatusCode();
        }
        else
        {
            clock.Advance(TimeSpan.FromMinutes(2));
        }

        using var response = await CreateHttpsClient().SendAsync(upload);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, await BoardCountAsync());
    }

    [Fact]
    public async Task Issue_WithReadScope_ShouldReturnForbidden()
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var token = await CreateMachinePatAsync(api, [MachinePatScopes.McpRead]);

        using var payload = await IssueAsync(api, token, 5);

        Assert.True(payload.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal("forbidden", McpJsonRpcClient.GetStructuredContent(payload).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Upload_OverHttp_ShouldRejectTheRequest()
    {
        using var response = await CreateClient().PutAsync(BoardPackageTransferEndpoints.UploadPath, new ByteArrayContent([1]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("HTTPS", await response.Content.ReadAsStringAsync());
    }

    private sealed class UploadLimitStartupFilter(Func<long?> getLimit) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Path == BoardPackageTransferEndpoints.UploadPath && getLimit() is { } limit)
                {
                    context.Features.Set<IHttpMaxRequestBodySizeFeature>(new UploadLimitFeature { MaxRequestBodySize = limit });
                }
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private sealed class UploadLimitFeature : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;
        public long? MaxRequestBodySize { get; set; }
    }

    private HttpClient CreateHttpsClient() => TrackClient(Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost")
    }));

    private async Task<int> BoardCountAsync()
    {
        await using var db = Factory.Services.GetRequiredService<IDbContextFactory>().CreateDbContext<BoardOilDbContext>();
        return await db.Boards.CountAsync();
    }

    private async Task<byte[]> ExportAsync(HttpClient api, string token)
    {
        using var response = await McpJsonRpcClient.SendRequestAsync(api, "tools/call",
            new { name = ToolNames.BoardExport, arguments = new { boardId = 1 } }, "export-for-import", token);
        using var payload = await McpJsonRpcClient.ParseJsonAsync(response);
        var ticket = ReadSuccessfulTicket(payload);
        using var request = new HttpRequestMessage(HttpMethod.Get, ticket.GetProperty("url").GetString());
        request.Headers.Authorization = ReadAuthorization(ticket);
        using var download = await CreateHttpsClient().SendAsync(request);
        download.EnsureSuccessStatusCode();
        return await download.Content.ReadAsByteArrayAsync();
    }

    private static async Task<JsonDocument> IssueAsync(HttpClient client, string token, int byteLength, string? name = null)
    {
        var arguments = new Dictionary<string, object> { ["mode"] = "import", ["byteLength"] = byteLength };
        if (name is not null) { arguments["name"] = name; }
        using var response = await McpJsonRpcClient.SendRequestAsync(client, "tools/call",
            new { name = ToolNames.BoardCreate, arguments }, "board-import-ticket", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await McpJsonRpcClient.ParseJsonAsync(response);
    }

    private static HttpRequestMessage CreateUploadRequest(JsonDocument payload, byte[] bytes)
    {
        var ticket = ReadSuccessfulTicket(payload);
        var request = new HttpRequestMessage(new HttpMethod(ticket.GetProperty("method").GetString()!), ticket.GetProperty("url").GetString())
        {
            Content = new ByteArrayContent(bytes)
        };
        request.Headers.Authorization = ReadAuthorization(ticket);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(ticket.GetProperty("headers").GetProperty("Content-Type").GetString()!);
        return request;
    }

    private static AuthenticationHeaderValue ReadAuthorization(JsonElement ticket) =>
        AuthenticationHeaderValue.Parse(ticket.GetProperty("headers").GetProperty("Authorization").GetString()!);

    private static JsonElement ReadSuccessfulTicket(JsonDocument payload)
    {
        Assert.False(payload.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        return McpJsonRpcClient.GetStructuredContent(payload);
    }

    private static async Task AddArchivedAttachmentAsync(HttpClient client, byte[] bytes)
    {
        using var cardResponse = await client.PostAsJsonAsync("/api/boards/1/cards", new CreateCardRequest(null, "Archived card", "", []));
        cardResponse.EnsureSuccessStatusCode();
        var card = (await cardResponse.Content.ReadFromJsonAsync<ApiEnvelope<CardDto>>())!.Data!;
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", "archived.bin");
        using var attachmentResponse = await client.PostAsync($"/api/boards/1/cards/{card.Id}/attachments", form);
        attachmentResponse.EnsureSuccessStatusCode();
        using var archive = await client.PostAsync($"/api/boards/1/cards/{card.Id}/archive", null);
        archive.EnsureSuccessStatusCode();
    }
}
