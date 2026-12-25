using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Tradux.Api.IntegrationTests.Infrastructure;
using Tradux.Tests.Shared;

namespace Tradux.Api.IntegrationTests;

/// <summary>
/// Rota do assistente (ADR-0028) sem chegar à rede: permissão própria (assistant.use —
/// credencial de runtime não usa), chave obrigatória no cabeçalho, pedido validado e o
/// cabeçalho da chave liberado no CORS do editor.
/// </summary>
[Collection(MongoCollection.Name)]
public sealed class AssistantApiTests(MongoFixture mongo)
{
    private static object Schema(string file) => new
    {
        files = new[] { new { name = file, contentBase64 = Convert.ToBase64String(File.ReadAllBytes(SnapshotFixtures.SchemaPath(file))) } },
        entryPoint = file,
    };

    private static object Body() => new
    {
        schema = Schema("exemplo-simples.xsd"),
        sourceSchema = Schema("origem-exemplo.xsd"),
        mapping = new { fields = Array.Empty<object>() },
        mode = "pending",
    };

    [Fact]
    public async Task Status_and_run_require_assistant_use_and_the_users_key()
    {
        await using var factory = new ApiFactory(mongo);

        var status = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/v1/design/assistant", JsonSerializerOptions.Web);
        Assert.True(status.GetProperty("available").GetBoolean());

        using var runtime = await factory.CreateClient(ApiFactory.RuntimeA).PostAsJsonAsync("/v1/design/assistant", Body(), JsonSerializerOptions.Web);
        Assert.Equal(HttpStatusCode.Forbidden, runtime.StatusCode);

        using var noKey = await factory.CreateClient(ApiFactory.EditorA).PostAsJsonAsync("/v1/design/assistant", Body(), JsonSerializerOptions.Web);
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        Assert.Contains("chave da API da Anthropic", await noKey.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/design/assistant") { Content = JsonContent.Create(new { schema = Schema("exemplo-simples.xsd"), mapping = new { fields = Array.Empty<object>() } }, options: JsonSerializerOptions.Web) };
        request.Headers.Add("X-Anthropic-Api-Key", "sk-ant-nao-usada");
        using var incomplete = await factory.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
        Assert.DoesNotContain("sk-ant-nao-usada", await incomplete.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
