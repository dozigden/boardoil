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
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace BoardOil.Api.Tests;

public sealed class McpBoardExportIntegrationTests : McpIntegrationTestBase
{
    private readonly ManualTimeProvider clock = new(DateTimeOffset.UtcNow);

    protected override BoardOilApiFactory CreateFactory(string databasePath) => new(databasePath,
        allowInsecureCookies: false,
        configureTestServices: services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        });

    [Fact]
    public async Task Download_ShouldReturnAWebImportCompatibleZipWithArchivedAttachment()
    {
        var api = CreateHttpsClient();
        await RegisterInitialAdminAsync(api);
        var token = await CreateMachinePatAsync(api, [MachinePatScopes.McpRead]);

        using var ticket = await IssueAsync(api, token, 1);
        using var download = CreateDownloadRequest(ticket);
        var bytes = new byte[] { 0, 255, 13, 10, 42 };
        // Changes made after issuance are included when the package is generated.
        await AddArchivedAttachmentAsync(api, bytes);

        using var response = await CreateHttpsClient().SendAsync(download);
        response.EnsureSuccessStatusCode();
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));

        using var importForm = new MultipartFormDataContent();
        importForm.Add(new StreamContent(await response.Content.ReadAsStreamAsync()), "file", "export.boardoil.zip");
        using var import = await api.PostAsync("/api/boards/import", importForm);
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        var board = (await import.Content.ReadFromJsonAsync<ApiEnvelope<BoardDto>>())!.Data!;

        using var scope = Factory.Services.CreateScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IDbContextFactory>().CreateDbContext<BoardOilDbContext>();
        var attachment = await db.CardAttachments.SingleAsync(x => x.ArchivedCard != null && x.ArchivedCard.BoardId == board.Id);
        Assert.Equal("archived.bin", attachment.OriginalFileName);
        using var imported = await api.GetAsync($"/api/boards/{board.Id}/attachments/{attachment.Id}/download");
        imported.EnsureSuccessStatusCode();
        Assert.Equal(bytes, await imported.Content.ReadAsByteArrayAsync());
        Assert.Empty(await db.TemporaryBoardPackages.ToListAsync());
    }

    [Fact]
    public async Task Issue_WhenCallerCannotManageBoardSettings_ShouldReturnForbidden()
    {
        var client = CreateHttpsClient();
        await RegisterInitialAdminAsync(client);
        var token = await CreateMachinePatAsync(client);
        await DemoteBoardOwnerAsync();

        using var payload = await IssueAsync(client, token, 1);

        Assert.True(payload.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal("forbidden", McpJsonRpcClient.GetStructuredContent(payload).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Download_AfterLosingBoardSettingsPermission_ShouldReturnForbidden()
    {
        var client = CreateHttpsClient();
        await RegisterInitialAdminAsync(client);
        var token = await CreateMachinePatAsync(client);
        using var ticket = await IssueAsync(client, token, 1);
        using var request = CreateDownloadRequest(ticket);
        await DemoteBoardOwnerAsync();

        using var response = await CreateHttpsClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Download_AfterPatRevocation_ShouldReturnUnauthorised()
    {
        var client = CreateHttpsClient();
        await RegisterInitialAdminAsync(client);
        var token = await CreateMachinePatAsync(client);
        using var ticket = await IssueAsync(client, token, 1);
        using var request = CreateDownloadRequest(ticket);
        using var revoke = await client.DeleteAsync("/api/auth/access-tokens/1");
        revoke.EnsureSuccessStatusCode();

        using var response = await CreateHttpsClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Download_AfterTicketExpiry_ShouldReturnUnauthorised()
    {
        var client = CreateHttpsClient();
        await RegisterInitialAdminAsync(client);
        var token = await CreateMachinePatAsync(client);
        using var ticket = await IssueAsync(client, token, 1);
        using var request = CreateDownloadRequest(ticket);
        clock.Advance(TimeSpan.FromMinutes(2));

        using var response = await CreateHttpsClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithTamperedTicket_ShouldReturnUnauthorised()
    {
        var client = CreateHttpsClient();
        await RegisterInitialAdminAsync(client);
        var token = await CreateMachinePatAsync(client);
        using var ticket = await IssueAsync(client, token, 1);
        using var request = CreateDownloadRequest(ticket);
        var secret = request.Headers.Authorization!.Parameter!;
        var middle = secret.Length / 2;
        var replacement = secret[middle] == 'a' ? 'b' : 'a';
        request.Headers.Authorization = new(BoardPackageTransferEndpoints.AuthorisationScheme,
            secret[..middle] + replacement + secret[(middle + 1)..]);

        using var response = await CreateHttpsClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Download_OverHttp_ShouldRejectTheRequest()
    {
        using var response = await CreateClient().GetAsync(BoardPackageTransferEndpoints.DownloadPath);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("HTTPS", await response.Content.ReadAsStringAsync());
    }

    private HttpClient CreateHttpsClient() => TrackClient(Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost")
    }));

    private static async Task<JsonDocument> IssueAsync(HttpClient client, string token, int boardId)
    {
        using var response = await McpJsonRpcClient.SendRequestAsync(client, "tools/call",
            new { name = ToolNames.BoardExport, arguments = new { boardId } }, "board-export", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await McpJsonRpcClient.ParseJsonAsync(response);
    }

    private static HttpRequestMessage CreateDownloadRequest(JsonDocument ticket)
    {
        Assert.False(ticket.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        var output = McpJsonRpcClient.GetStructuredContent(ticket);
        var request = new HttpRequestMessage(new HttpMethod(output.GetProperty("method").GetString()!), output.GetProperty("url").GetString());
        request.Headers.Authorization = AuthenticationHeaderValue.Parse(
            output.GetProperty("headers").GetProperty("Authorization").GetString()!);
        return request;
    }

    private static async Task AddArchivedAttachmentAsync(HttpClient client, byte[] bytes)
    {
        using var cardResponse = await client.PostAsJsonAsync("/api/boards/1/cards", new CreateCardRequest(null, "Exported card", "", []));
        cardResponse.EnsureSuccessStatusCode();
        var card = (await cardResponse.Content.ReadFromJsonAsync<ApiEnvelope<CardDto>>())!.Data!;
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", "archived.bin");
        using var attachmentResponse = await client.PostAsync($"/api/boards/1/cards/{card.Id}/attachments", form);
        attachmentResponse.EnsureSuccessStatusCode();
        using var archive = await client.PostAsync($"/api/boards/1/cards/{card.Id}/archive", null);
        archive.EnsureSuccessStatusCode();
    }

    private async Task DemoteBoardOwnerAsync()
    {
        using var scope = Factory.Services.CreateScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IDbContextFactory>().CreateDbContext<BoardOilDbContext>();
        var membership = await db.BoardMembers.SingleAsync(x => x.BoardId == 1 && x.UserId == 1);
        membership.Role = BoardMemberRole.Contributor;
        await db.SaveChangesAsync();
    }
}
