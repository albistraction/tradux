using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Tradux.Api.IntegrationTests.Infrastructure;
using Tradux.Application.Snapshots;
using Tradux.Domain.Mapping;
using Tradux.Tests.Shared;

namespace Tradux.Api.IntegrationTests;

/// <summary>
/// Tabelas de referência pela API (ADR-0027), com MongoDB real: cadastrar a tabela, publicar um
/// template que lê uma coluna dela, converter, trocar a tabela, ver os dependentes desatualizados,
/// simular e republicar pelos gates, converter de novo — e os parâmetros da requisição
/// (<c>?param.nome=valor</c>) chegando ao operador <c>param</c>.
/// </summary>
[Collection(MongoCollection.Name)]
public sealed class ReferenceTableApiTests(MongoFixture mongo)
{
    private const string Name = "dps-tabela";
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;

    private static object Upload(IReadOnlyDictionary<string, byte[]> files, string entryPoint) =>
        new { files = files.Select(f => new { name = f.Key, contentBase64 = Convert.ToBase64String(f.Value) }), entryPoint };

    private static SnapshotContent WithDiscriminacao(RuleNode rule) => SnapshotFixtures.ErpToDps() with
    {
        Mapping = new MappingTemplate
        {
            Fields =
            [
                .. SnapshotFixtures.ErpToDps().Mapping.Fields.Where(f => f.DestinationElementName != "discriminacaoServico"),
                new FieldMapping("discriminacaoServico", rule),
            ],
        },
    };

    private static object Body(SnapshotContent content, object? scenarios = null) => new
    {
        schema = Upload(content.SchemaFiles, content.SchemaEntryPoint),
        sourceSchema = Upload(content.SourceSchema!.Files, content.SourceSchema.EntryPoint),
        mapping = content.Mapping,
        scenarios = scenarios ?? SnapshotFixtures.ErpScenarios(),
    };

    private static object Table(string description) => new
    {
        columns = new[] { "codigo", "descricao", "aliquota" },
        rows = new[] { new[] { "01.02.03", description, "2.00" }, new[] { "07.02.01", "Outro", "5.00" } },
    };

    private static Task<HttpResponseMessage> ConvertAsync(HttpClient client, string query = "") =>
        client.PostAsync($"/v1/templates/{Name}/convert{query}",
            new ByteArrayContent(Encoding.UTF8.GetBytes(SnapshotFixtures.ErpSourceXml())) { Headers = { ContentType = new("application/xml") } });

    private static async Task<string> DiscriminacaoAsync(HttpClient client, string query = "")
    {
        using var response = await ConvertAsync(client, query);
        var xml = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, xml);
        return XDocument.Parse(xml).Root!.Elements().Single(e => e.Name.LocalName == "discriminacaoServico").Value;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task Table_update_reaches_conversion_only_through_republication()
    {
        await using var factory = new ApiFactory(mongo);
        var admin = factory.CreateClient();
        var runtime = factory.CreateClient(ApiFactory.RuntimeA);

        var saved = await JsonAsync(await admin.PutAsJsonAsync("/v1/reference-tables/servicos", Table("Consultoria v1"), Web));
        Assert.True(saved.GetProperty("created").GetBoolean());
        Assert.Equal(1, saved.GetProperty("table").GetProperty("version").GetInt32());

        var template = WithDiscriminacao(OperatorNode.Of("lookupColumn", new FieldReferenceNode("Servico.Codigo"), new LiteralNode("servicos"), new LiteralNode("descricao")));
        var registered = await JsonAsync(await admin.PutAsJsonAsync($"/v1/templates/{Name}", Body(template), Web));
        Assert.Equal(1, registered.GetProperty("snapshotVersion").GetInt32());
        Assert.Equal("Consultoria v1", await DiscriminacaoAsync(runtime));

        var version = await JsonAsync(await admin.GetAsync($"/v1/templates/{Name}/versions/1"));
        Assert.Equal(1, version.GetProperty("referenceTables").GetProperty("servicos").GetProperty("version").GetInt32());

        // Nova versão da tabela: o template continua na v1 até republicar.
        await JsonAsync(await admin.PutAsJsonAsync("/v1/reference-tables/servicos", Table("Consultoria v2"), Web));
        Assert.Equal("Consultoria v1", await DiscriminacaoAsync(runtime));

        var table = await JsonAsync(await admin.GetAsync("/v1/reference-tables/servicos"));
        Assert.Equal(2, table.GetProperty("version").GetInt32());
        Assert.Equal(1, table.GetProperty("outdatedDependents").GetInt32());
        Assert.False(table.GetProperty("dependents")[0].GetProperty("upToDate").GetBoolean());

        var dryRun = await JsonAsync(await admin.PostAsync("/v1/reference-tables/servicos/republish?dryRun=true", null));
        Assert.Equal("would-republish", dryRun.GetProperty("templates")[0].GetProperty("outcome").GetString());
        Assert.Equal("Consultoria v1", await DiscriminacaoAsync(runtime));

        var republished = await JsonAsync(await admin.PostAsync("/v1/reference-tables/servicos/republish", null));
        var outcome = republished.GetProperty("templates")[0];
        Assert.Equal("republished", outcome.GetProperty("outcome").GetString());
        Assert.Equal(2, outcome.GetProperty("newVersion").GetInt32());
        Assert.Equal("Consultoria v2", await DiscriminacaoAsync(runtime));

        var versions = await JsonAsync(await admin.GetAsync("/v1/reference-tables/servicos/versions"));
        Assert.Equal(2, versions.GetArrayLength());
        Assert.Equal("Consultoria v1", (await JsonAsync(await admin.GetAsync("/v1/reference-tables/servicos?version=1"))).GetProperty("rows")[0][1].GetString());

        // Em uso: arquivar é recusado.
        await JsonAsync(await admin.DeleteAsync("/v1/reference-tables/servicos"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Import_isolation_permissions_and_archive()
    {
        await using var factory = new ApiFactory(mongo);
        var admin = factory.CreateClient();

        var csv = new StringContent("codigo;uf\n3550308;SP\n3304557;\"RJ\"\n", Encoding.UTF8, "text/csv");
        var imported = await JsonAsync(await admin.PostAsync("/v1/reference-tables/municipios/import", csv));
        Assert.Equal("csv", imported.GetProperty("table").GetProperty("source").GetString());
        Assert.Equal(2, imported.GetProperty("table").GetProperty("rowCount").GetInt32());

        var json = new StringContent("""{"columns":["codigo","uf"],"rows":[["3550308","SP"],["3304557","RJ"],["5300108","DF"]]}""", Encoding.UTF8, "application/json");
        Assert.Equal(2, (await JsonAsync(await admin.PostAsync("/v1/reference-tables/municipios/import", json))).GetProperty("table").GetProperty("version").GetInt32());

        var duplicate = new StringContent("codigo;uf\n1;SP\n1;RJ\n", Encoding.UTF8, "text/csv");
        await JsonAsync(await admin.PostAsync("/v1/reference-tables/municipios/import", duplicate), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsync("/v1/reference-tables/municipios/import?delimiter=x", new StringContent("a", Encoding.UTF8, "text/csv")), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsync("/v1/reference-tables/municipios/import", new StringContent("a", Encoding.UTF8, "application/xml")), HttpStatusCode.BadRequest);

        var list = await JsonAsync(await admin.GetAsync("/v1/reference-tables"));
        Assert.Equal("municipios", Assert.Single(list.EnumerateArray()).GetProperty("name").GetString());

        // Outra organização: 404 em tudo; credencial de runtime não lê nem escreve.
        var otherOrg = factory.CreateClient(ApiFactory.AdminB);
        Assert.Equal(HttpStatusCode.NotFound, (await otherOrg.GetAsync("/v1/reference-tables/municipios")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherOrg.GetAsync("/v1/reference-tables/municipios/versions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherOrg.DeleteAsync("/v1/reference-tables/municipios")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherOrg.PostAsync("/v1/reference-tables/municipios/republish", null)).StatusCode);
        var runtime = factory.CreateClient(ApiFactory.RuntimeA);
        Assert.Equal(HttpStatusCode.Forbidden, (await runtime.GetAsync("/v1/reference-tables")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await runtime.PutAsJsonAsync("/v1/reference-tables/x", Table("x"), Web)).StatusCode);
        var editor = factory.CreateClient(ApiFactory.EditorA);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync("/v1/reference-tables/municipios/republish", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await editor.DeleteAsync("/v1/reference-tables/municipios")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/v1/reference-tables/municipios")).StatusCode);
        Assert.Equal(0, (await JsonAsync(await admin.GetAsync("/v1/reference-tables"))).GetArrayLength());
    }

    [Fact]
    public async Task Convert_passes_query_parameters_to_the_param_operator()
    {
        await using var factory = new ApiFactory(mongo);
        var admin = factory.CreateClient();
        var runtime = factory.CreateClient(ApiFactory.RuntimeA);

        var template = WithDiscriminacao(OperatorNode.Of("param", new LiteralNode("cliente"), new LiteralNode("sem cliente")));
        await JsonAsync(await admin.PutAsJsonAsync($"/v1/templates/{Name}", Body(template), Web));

        Assert.Equal("sem cliente", await DiscriminacaoAsync(runtime));
        Assert.Equal("ACME", await DiscriminacaoAsync(runtime, "?param.cliente=ACME"));
        using var invalid = await ConvertAsync(runtime, "?param.nome-invalido=1");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var repeated = await ConvertAsync(runtime, "?param.cliente=a&param.cliente=b");
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
    }
}
