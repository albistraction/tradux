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
/// Gate da Fase 24 (ADR-0030): versões de layout de um template, por HTTP com MongoDB real. O autor
/// cadastra as duas versões (2.1 principal, 2.0 alternativa) com as condições de identificação; o
/// integrador só envia o XML, e o serviço identifica a versão, converte e informa nos cabeçalhos
/// qual layout de origem usou e qual de destino produziu.
/// </summary>
[Collection(MongoCollection.Name)]
public sealed class Phase24GateTests(MongoFixture mongo)
{
    private const string Name = "nota-erp-layouts";
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;

    private static object Upload(IReadOnlyDictionary<string, byte[]> files, string entryPoint) =>
        new { files = files.Select(f => new { name = f.Key, contentBase64 = Convert.ToBase64String(f.Value) }), entryPoint };

    private static byte[] SourceXsd(bool v20)
    {
        var xsd = File.ReadAllText(RepositoryPaths.Combine("docs", "schemas", "origem-exemplo.xsd"))
            .Replace("name=\"versao\" type=\"xs:string\" use=\"required\"", "name=\"versao\" type=\"xs:string\" use=\"optional\"");
        return Encoding.UTF8.GetBytes(v20 ? xsd.Replace("name=\"Numero\" type=\"xs:string\"", "name=\"NumeroNota\" type=\"xs:string\"") : xsd);
    }

    private static string Xml(string? versao, bool v20 = false)
    {
        var xml = SnapshotFixtures.ErpSourceXml().Replace("versao=\"2.1\" ", versao is null ? "" : $"versao=\"{versao}\" ");
        return v20 ? xml.Replace("<Numero>000123</Numero>", "<NumeroNota>000123</NumeroNota>") : xml;
    }

    private static object Layout(string label, string target) =>
        new { sourceLayout = label, targetLayout = target, conditions = new[] { new { path = "/*/@versao", values = new[] { label } } } };

    private static object Scenario(string name, string xml, string? layout) => new
    {
        name,
        sourceXml = xml,
        layout,
        assertions = new[] { new { path = "/DPS/numero", kind = "Equals", expected = "000123" } },
    };

    private static object Body(bool requireIdentification = false)
    {
        var content = SnapshotFixtures.ErpToDps();
        var mapping20 = new MappingTemplate
        {
            Fields = content.Mapping.Fields
                .Select(f => f.DestinationElementName == "numero" ? FieldMapping.Direct("Identificacao.NumeroNota", "numero") : f).ToList(),
        };
        return new
        {
            schema = Upload(content.SchemaFiles, content.SchemaEntryPoint),
            sourceSchema = Upload(new Dictionary<string, byte[]> { ["origem.xsd"] = SourceXsd(false) }, "origem.xsd"),
            mapping = content.Mapping,
            layout = Layout("2.1", "1.01"),
            alternateLayouts = new[]
            {
                new
                {
                    schema = Upload(content.SchemaFiles, content.SchemaEntryPoint),
                    sourceSchema = Upload(new Dictionary<string, byte[]> { ["origem.xsd"] = SourceXsd(true) }, "origem.xsd"),
                    mapping = mapping20,
                    layout = Layout("2.0", "1.00"),
                },
            },
            requireLayoutIdentification = requireIdentification,
            scenarios = new[] { Scenario("Nota 2.1", Xml("2.1"), null), Scenario("Nota 2.0", Xml("2.0", v20: true), "2.0") },
        };
    }

    private static Task<HttpResponseMessage> ConvertAsync(HttpClient client, string xml, string query = "") =>
        client.PostAsync($"/v1/templates/{Name}/convert{query}",
            new ByteArrayContent(Encoding.UTF8.GetBytes(xml)) { Headers = { ContentType = new("application/xml") } });

    private static string Header(HttpResponseMessage response, string name) => response.Headers.GetValues(name).Single();

    [Fact]
    public async Task Service_identifies_the_layout_version_converts_and_reports_it()
    {
        await using var factory = new ApiFactory(mongo);
        var admin = factory.CreateClient();
        var runtime = factory.CreateClient(ApiFactory.RuntimeA);

        using var registered = await admin.PutAsJsonAsync($"/v1/templates/{Name}", Body(), Web);
        Assert.True(registered.StatusCode == HttpStatusCode.OK, await registered.Content.ReadAsStringAsync());

        using var v20 = await ConvertAsync(runtime, Xml("2.0", v20: true));
        Assert.True(v20.StatusCode == HttpStatusCode.OK, await v20.Content.ReadAsStringAsync());
        Assert.Equal("000123", XDocument.Parse(await v20.Content.ReadAsStringAsync()).Root!.Elements().Single(e => e.Name.LocalName == "numero").Value);
        Assert.Equal("2.0", Header(v20, "X-Source-Layout"));
        Assert.Equal("1.00", Header(v20, "X-Target-Layout"));
        Assert.Equal("identified", Header(v20, "X-Layout-Identification"));

        using var inferred = await ConvertAsync(runtime, Xml(null, v20: true), "?format=json");
        var json = await inferred.Content.ReadFromJsonAsync<JsonElement>(Web);
        Assert.True(json.GetProperty("success").GetBoolean(), json.ToString());
        Assert.Equal("inferred", json.GetProperty("layoutIdentification").GetString());
        Assert.Equal(2, json.GetProperty("versionsAttempted").GetArrayLength());

        using var unknown = await ConvertAsync(runtime, Xml("2.5"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Contains("LAYOUT_UNKNOWN", await unknown.Content.ReadAsStringAsync());

        using var requested = await ConvertAsync(runtime, Xml(null), "?layout=2.1");
        Assert.Equal("requested", Header(requested, "X-Layout-Identification"));

        // O editor reabre a versão com as duas versões de layout.
        var version = await admin.GetFromJsonAsync<JsonElement>($"/v1/templates/{Name}/versions/1", Web);
        Assert.Equal("2.1", version.GetProperty("layout").GetProperty("sourceLayout").GetString());
        Assert.Equal("2.0", version.GetProperty("alternateLayouts")[0].GetProperty("layout").GetProperty("sourceLayout").GetString());
        Assert.Equal("2.0", version.GetProperty("scenarios")[1].GetProperty("layout").GetString());
    }

    [Fact]
    public async Task Layouts_survive_mongodb_and_a_cold_instance()
    {
        var database = mongo.NewOptions();
        await using (var first = new ApiFactory(mongo, sharedDatabase: database))
        {
            using var registered = await first.CreateClient().PutAsJsonAsync($"/v1/templates/{Name}-frio", Body(requireIdentification: true), Web);
            Assert.True(registered.StatusCode == HttpStatusCode.OK, await registered.Content.ReadAsStringAsync());
        }

        await using var second = new ApiFactory(mongo, sharedDatabase: database);
        var runtime = second.CreateClient(ApiFactory.RuntimeA);
        using var converted = await runtime.PostAsync($"/v1/templates/{Name}-frio/convert",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Xml("2.0", v20: true))) { Headers = { ContentType = new("application/xml") } });
        Assert.True(converted.StatusCode == HttpStatusCode.OK, await converted.Content.ReadAsStringAsync());
        Assert.Equal("2.0", Header(converted, "X-Source-Layout"));

        using var undeclared = await runtime.PostAsync($"/v1/templates/{Name}-frio/convert",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Xml(null))) { Headers = { ContentType = new("application/xml") } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, undeclared.StatusCode);
        Assert.Contains("LAYOUT_NOT_IDENTIFIED", await undeclared.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Invalid_layout_configuration_is_a_422_and_nothing_is_published()
    {
        await using var factory = new ApiFactory(mongo);
        var admin = factory.CreateClient();
        var body = JsonSerializer.SerializeToNode(Body(), Web)!;
        body["alternateLayouts"]![0]!["layout"]!["sourceLayout"] = "2.1"; // rótulo repetido

        using var response = await admin.PutAsJsonAsync($"/v1/templates/{Name}-invalido", body, Web);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("LAYOUT_CONFIGURATION_INVALID", await response.Content.ReadAsStringAsync());
        using var convert = await factory.CreateClient(ApiFactory.RuntimeA).PostAsync($"/v1/templates/{Name}-invalido/convert",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Xml("2.1"))) { Headers = { ContentType = new("application/xml") } });
        Assert.Equal(HttpStatusCode.NotFound, convert.StatusCode);
    }

    // Revisão independente da Fase 24 (B1, B2): entrada incompleta é 400/422, nunca 500.
    [Theory]
    [InlineData("principal sem conditions")]
    [InlineData("alternativa sem conditions")]
    [InlineData("alternativa sem schema")]
    [InlineData("alternativa sem mapping")]
    public async Task Incomplete_layout_input_is_a_client_error_not_a_500(string what)
    {
        await using var factory = new ApiFactory(mongo);
        var body = JsonSerializer.SerializeToNode(Body(), Web)!;
        switch (what)
        {
            case "principal sem conditions": body["layout"]!.AsObject().Remove("conditions"); break;
            case "alternativa sem conditions": body["alternateLayouts"]![0]!["layout"]!["conditions"] = null; break;
            case "alternativa sem schema": body["alternateLayouts"]![0]!["schema"] = null; break;
            default: body["alternateLayouts"]![0]!.AsObject().Remove("mapping"); break;
        }

        using var response = await factory.CreateClient().PutAsJsonAsync($"/v1/templates/{Name}-incompleto", body, Web);

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity,
            $"{what}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }
}
