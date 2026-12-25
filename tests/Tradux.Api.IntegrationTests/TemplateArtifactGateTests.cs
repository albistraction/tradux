using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Tradux.Api.IntegrationTests.Infrastructure;
using Tradux.Tests.Shared;

namespace Tradux.Api.IntegrationTests;

/// <summary>
/// ADR-0031, por HTTP com MongoDB real: o autor publica e exporta o pacote no ambiente de autoria;
/// a produção sobe em modo Runtime com o manifesto de deploy, carrega o pacote pelos gates, converte,
/// não expõe rota que mude template, e o template carregado não muda de versão pela API.
/// </summary>
[Collection(MongoCollection.Name)]
public sealed class TemplateArtifactGateTests(MongoFixture mongo) : IDisposable
{
    private const string Name = "nota-erp-seed";
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;
    private readonly string _deploy = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tradux-seed-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_deploy, recursive: true);

    private static object Upload(IReadOnlyDictionary<string, byte[]> files, string entryPoint) =>
        new { files = files.Select(f => new { name = f.Key, contentBase64 = Convert.ToBase64String(f.Value) }), entryPoint };

    private static object Body()
    {
        var content = SnapshotFixtures.ErpToDps();
        return new
        {
            schema = Upload(content.SchemaFiles, content.SchemaEntryPoint),
            sourceSchema = Upload(content.SourceSchema!.Files, content.SourceSchema.EntryPoint),
            mapping = content.Mapping,
            scenarios = new[]
            {
                new { name = "Nota do ERP", sourceXml = SnapshotFixtures.ErpSourceXml(), assertions = new[] { new { path = "/DPS/numero", kind = "Equals", expected = "000123" } } },
            },
        };
    }

    /// <summary>Ambiente de autoria: publica a v1 e exporta o pacote para a pasta de deploy, com o manifesto.</summary>
    private async Task<string> AuthorAndExportAsync()
    {
        await using var authoring = new ApiFactory(mongo);
        var admin = authoring.CreateClient();
        using var registered = await admin.PutAsJsonAsync($"/v1/templates/{Name}", Body(), Web);
        Assert.True(registered.StatusCode == HttpStatusCode.OK, await registered.Content.ReadAsStringAsync());

        using var package = await admin.GetAsync($"/v1/templates/{Name}/versions/1/package");
        Assert.Equal(HttpStatusCode.OK, package.StatusCode);
        await File.WriteAllBytesAsync(Path.Combine(_deploy, $"{Name}.traduxpkg"), await package.Content.ReadAsByteArrayAsync());

        var manifest = Path.Combine(_deploy, "templates.json");
        await File.WriteAllTextAsync(manifest, $$"""{ "templates": [ { "pacote": "{{Name}}.traduxpkg", "organizacao": "org-a" } ] }""");
        return manifest;
    }

    private static Dictionary<string, string> Runtime(string manifest) => new()
    {
        ["Tradux:Mode"] = "Runtime",
        ["Tradux:Seed:Manifest"] = manifest,
    };

    private static Task<HttpResponseMessage> ReadyAsync(ApiFactory factory) =>
        Eventually.PollAsync(() => factory.CreateClient(null).GetAsync("/health/ready"), r => r.StatusCode == HttpStatusCode.OK);

    [Fact]
    public async Task Runtime_loads_the_manifest_converts_and_exposes_no_route_that_changes_templates()
    {
        var manifest = await AuthorAndExportAsync();

        await using var runtime = new ApiFactory(mongo, settings: Runtime(manifest));
        using (var ready = await ReadyAsync(runtime))
        {
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        }

        using var converted = await runtime.CreateClient(ApiFactory.RuntimeA).PostAsync($"/v1/templates/{Name}/convert",
            new ByteArrayContent(Encoding.UTF8.GetBytes(SnapshotFixtures.ErpSourceXml())) { Headers = { ContentType = new("application/xml") } });
        Assert.True(converted.StatusCode == HttpStatusCode.OK, await converted.Content.ReadAsStringAsync());
        Assert.Equal("000123", XDocument.Parse(await converted.Content.ReadAsStringAsync()).Root!.Elements().Single(e => e.Name.LocalName == "numero").Value);

        // Runtime: nenhuma rota de desenho, cadastro, rollback, pacote ou camadas.
        var admin = runtime.CreateClient();
        using var register = await admin.PutAsJsonAsync($"/v1/templates/{Name}", Body(), Web);
        using var rollback = await admin.PostAsJsonAsync($"/v1/templates/{Name}/rollback", new { version = 1 }, Web);
        using var design = await admin.GetAsync("/v1/design/operators");
        using var export = await admin.GetAsync($"/v1/templates/{Name}/versions/1/package");
        Assert.All(new[] { register, rollback, design, export }, r => Assert.True(r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"{r.RequestMessage!.RequestUri}: {r.StatusCode}"));

        // Leitura de versões continua (o editor e a infra conferem o que está no ar), com o dono.
        var version = await admin.GetFromJsonAsync<JsonElement>($"/v1/templates/{Name}/versions/1", Web);
        Assert.Equal("seed", version.GetProperty("owner").GetString());

        // Outra réplica no mesmo banco: pronta sem publicar de novo.
        await using var replica = new ApiFactory(mongo, sharedDatabase: runtime.MongoOptions, settings: Runtime(manifest));
        using (var ready = await ReadyAsync(replica))
        {
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        }

        var versions = await replica.CreateClient().GetFromJsonAsync<JsonElement>($"/v1/templates/{Name}/versions", Web);
        Assert.Equal(1, versions.GetArrayLength());

        // Um editor (Authoring) apontado para o mesmo banco não muda a versão do template do manifesto.
        await using var editor = new ApiFactory(mongo, sharedDatabase: runtime.MongoOptions);
        using var published = await editor.CreateClient().PutAsJsonAsync($"/v1/templates/{Name}", Body(), Web);
        Assert.Equal(HttpStatusCode.Conflict, published.StatusCode);
        Assert.Contains("TEMPLATE_MANAGED_BY_SEED", await published.Content.ReadAsStringAsync());
        using var refused = await editor.CreateClient().PostAsJsonAsync($"/v1/templates/{Name}/rollback", new { version = 1 }, Web);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("TEMPLATE_MANAGED_BY_SEED", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Convert_can_skip_source_validation_when_the_caller_already_validates()
    {
        await using var api = new ApiFactory(mongo);
        using var registered = await api.CreateClient().PutAsJsonAsync($"/v1/templates/{Name}", Body(), Web);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        // Elemento fora do XSD de origem: recusado por padrão; aceito com validateSource=false.
        var extra = SnapshotFixtures.ErpSourceXml().Replace("</Serie>", "</Serie><NaoDeclarado>x</NaoDeclarado>", StringComparison.Ordinal);
        HttpContent Xml() => new ByteArrayContent(Encoding.UTF8.GetBytes(extra)) { Headers = { ContentType = new("application/xml") } };
        var client = api.CreateClient(ApiFactory.RuntimeA);

        using var validated = await client.PostAsync($"/v1/templates/{Name}/convert", Xml());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, validated.StatusCode);
        Assert.Contains("SOURCE_XML_INVALID", await validated.Content.ReadAsStringAsync());

        using var trusted = await client.PostAsync($"/v1/templates/{Name}/convert?validateSource=false", Xml());
        Assert.True(trusted.StatusCode == HttpStatusCode.OK, await trusted.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Missing_package_keeps_the_instance_not_ready()
    {
        var manifest = Path.Combine(_deploy, "templates.json");
        await File.WriteAllTextAsync(manifest, """{ "templates": [ { "pacote": "nao-existe.traduxpkg", "organizacao": "org-a" } ] }""");

        await using var runtime = new ApiFactory(mongo, settings: Runtime(manifest));
        var client = runtime.CreateClient(null);
        var ready = await Eventually.PollAsync(() => client.GetAsync("/health/ready"), r => r.StatusCode == HttpStatusCode.OK, TimeSpan.FromSeconds(3));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }
}
