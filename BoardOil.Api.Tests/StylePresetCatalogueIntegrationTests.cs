using System.Net;
using System.Text.Json;
using BoardOil.Api.Tests.Infrastructure;
using BoardOil.Services.Style;
using Xunit;

namespace BoardOil.Api.Tests;

public sealed class StylePresetCatalogueIntegrationTests : ApiFactoryIntegrationTestBase
{
    [Fact]
    public async Task AnonymousGet_ReturnsCatalogueForAllSupportedPresetIndices()
    {
        using var client = CreateClient();
        using var response = await client.GetAsync("/style-presets.json", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var catalogue = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var indices = catalogue.RootElement.GetProperty("presets").EnumerateArray()
            .Select(preset => preset.GetProperty("presetIndex").GetInt32());
        Assert.Equal(Enumerable.Range(0, StyleDefinitionCodec.PresetCount), indices);
    }
}
