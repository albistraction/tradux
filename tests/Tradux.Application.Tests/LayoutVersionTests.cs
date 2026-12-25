using System.Text;
using System.Xml.Linq;
using Tradux.Application.Generation;
using Tradux.Application.Publishing;
using Tradux.Application.Snapshots;
using Tradux.Application.Testing;
using Tradux.Contracts;
using Tradux.Domain.Layouts;
using Tradux.Domain.Mapping;
using Tradux.Tests.Shared;

namespace Tradux.Application.Tests;

/// <summary>
/// Versões de layout de um mesmo template (ADR-0030): o XML de origem declara a versão (2.0 ou
/// 2.1 do layout ilustrativo do ERP), o serviço identifica a variante pelas condições do autor,
/// usa só ela, e informa as versões de origem e destino. Sem versão declarada, tenta as variantes
/// na ordem (<c>inferred</c>); versão desconhecida é reprovada sem cair para outra.
/// </summary>
public class LayoutVersionTests
{
    private static readonly TemplateKey Key = new("org-a", "nota-erp", "emissao");
    private static readonly XNamespace Dps = "http://exemplo.ilustrativo.tradux/dps/v1";

    /// <summary>XSD de origem com <c>versao</c> opcional; a 2.0 chama o número de <c>NumeroNota</c>.</summary>
    private static SourceSchemaContent SourceSchema(bool v20)
    {
        var xsd = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "docs", "schemas", "origem-exemplo.xsd"))
            .Replace("name=\"versao\" type=\"xs:string\" use=\"required\"", "name=\"versao\" type=\"xs:string\" use=\"optional\"");
        if (v20)
        {
            xsd = xsd.Replace("name=\"Numero\" type=\"xs:string\"", "name=\"NumeroNota\" type=\"xs:string\"");
        }

        return new SourceSchemaContent(new Dictionary<string, byte[]> { ["origem.xsd"] = Encoding.UTF8.GetBytes(xsd) }, "origem.xsd");
    }

    private static string Xml(string? versao, bool v20 = false)
    {
        var xml = SnapshotFixtures.ErpSourceXml().Replace("versao=\"2.1\" ", versao is null ? "" : $"versao=\"{versao}\" ");
        return v20 ? xml.Replace("<Numero>000123</Numero>", "<NumeroNota>000123</NumeroNota>") : xml;
    }

    private static LayoutDefinition Layout(string label, string target) => new(label, target, [new LayoutCondition("/*/@versao", [label])]);

    private static SnapshotContent Variant20() => SnapshotFixtures.ErpToDps() with
    {
        SourceSchema = SourceSchema(v20: true),
        Mapping = new MappingTemplate
        {
            Fields = SnapshotFixtures.ErpToDps().Mapping.Fields
                .Select(f => f.DestinationElementName == "numero" ? FieldMapping.Direct("Identificacao.NumeroNota", "numero") : f).ToList(),
        },
        Layout = Layout("2.0", "1.00"),
    };

    private static SnapshotContent TwoLayouts(bool requireIdentification = false) => SnapshotFixtures.ErpToDps() with
    {
        SourceSchema = SourceSchema(v20: false),
        Layout = Layout("2.1", "1.01"),
        AlternateLayouts = [Variant20()],
        RequireLayoutIdentification = requireIdentification,
    };

    private static FunctionalScenario Scenario(string name, string xml, string? layout) =>
        new FunctionalScenario(name, default, Assertions: [new StructuralAssertion("/DPS/numero", AssertionKind.Equals, "000123")], SourceXml: xml) { Layout = layout };

    private static IReadOnlyList<FunctionalScenario> Scenarios() =>
        [Scenario("Nota 2.1", Xml("2.1"), null), Scenario("Nota 2.0", Xml("2.0", v20: true), "2.0")];

    private static async Task<TestServices> PublishedAsync(bool requireIdentification = false)
    {
        var services = new TestServices();
        await services.PublishAsync(Key, TwoLayouts(requireIdentification), Scenarios());
        return services;
    }

    private static Task<GenerationResult> ConvertAsync(TestServices services, string xml, string? layout = null) =>
        services.Generation.TransformAsync(Key, Encoding.UTF8.GetBytes(xml), null, null, null, null, layout: layout);

    private static string Why(GenerationResult result) => string.Join("; ", result.Diagnostics.Select(d => $"{d.Code}: {d.Message}"));

    [Theory]
    [InlineData("2.1", false, "1.01")]
    [InlineData("2.0", true, "1.00")]
    public async Task Declared_version_picks_only_that_layout_and_reports_source_and_target(string versao, bool v20, string target)
    {
        var services = await PublishedAsync();

        var result = await ConvertAsync(services, Xml(versao, v20));

        Assert.True(result.Success, Why(result));
        Assert.Equal("000123", XDocument.Parse(result.Xml!).Root!.Element(Dps + "numero")!.Value);
        Assert.Equal(versao, result.SourceLayout);
        Assert.Equal(target, result.TargetLayout);
        Assert.Equal(LayoutIdentifications.Identified, result.LayoutIdentification);
        var attempt = Assert.Single(result.VersionsAttempted);
        Assert.Equal(versao, attempt.SourceLayout);
    }

    [Fact]
    public async Task Declared_version_whose_structure_is_another_layout_is_rejected_not_corrected()
    {
        var services = await PublishedAsync();

        // Diz 2.1, mas tem a estrutura da 2.0: só a 2.1 é tentada e o XSD dela reprova.
        var result = await ConvertAsync(services, Xml("2.1", v20: true));

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == XmlGenerationService.SourceXmlInvalidCode);
        Assert.Equal("2.1", Assert.Single(result.VersionsAttempted).SourceLayout);
    }

    [Fact]
    public async Task Unknown_declared_version_is_rejected_without_trying_other_layouts()
    {
        var services = await PublishedAsync();

        var result = await ConvertAsync(services, Xml("2.5"));

        Assert.False(result.Success);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(XmlGenerationService.LayoutUnknownCode, diagnostic.Code);
        Assert.Contains("2.5", diagnostic.Message);
        Assert.Contains("2.1, 2.0", diagnostic.Suggestion);
        Assert.Null(Assert.Single(result.VersionsAttempted).SourceLayout); // nenhuma variante foi tentada
    }

    [Fact]
    public async Task Undeclared_version_tries_layouts_in_order_and_reports_inferred()
    {
        var services = await PublishedAsync();

        var result = await ConvertAsync(services, Xml(null, v20: true));

        Assert.True(result.Success, Why(result));
        Assert.Equal("2.0", result.SourceLayout);
        Assert.Equal(LayoutIdentifications.Inferred, result.LayoutIdentification);
        Assert.Equal(["2.1", "2.0"], result.VersionsAttempted.Select(a => a.SourceLayout));
        Assert.False(result.VersionsAttempted[0].Success);
    }

    [Fact]
    public async Task Undeclared_version_that_fits_no_layout_fails_with_errors_grouped_per_layout()
    {
        var services = await PublishedAsync();

        var result = await ConvertAsync(services, Xml(null).Replace("<Cnpj>12345678000199</Cnpj>", "<Cnpj>1</Cnpj>"));

        Assert.False(result.Success);
        Assert.Equal(["2.1", "2.0"], result.VersionsAttempted.Select(a => a.SourceLayout));
        Assert.All(result.VersionsAttempted, a => Assert.Contains(a.Diagnostics, d => d.Code == XmlGenerationService.SourceXmlInvalidCode));
    }

    [Fact]
    public async Task Required_identification_rejects_xml_without_declared_version()
    {
        var services = await PublishedAsync(requireIdentification: true);

        var undeclared = await ConvertAsync(services, Xml(null));
        var declared = await ConvertAsync(services, Xml("2.1"));

        Assert.Equal(XmlGenerationService.LayoutNotIdentifiedCode, Assert.Single(undeclared.Diagnostics).Code);
        Assert.True(declared.Success, Why(declared));
    }

    [Fact]
    public async Task Requested_layout_overrides_identification_and_unknown_request_fails()
    {
        var services = await PublishedAsync();

        var requested = await ConvertAsync(services, Xml(null, v20: true), layout: "2.0");
        var missing = await ConvertAsync(services, Xml("2.1"), layout: "9.9");

        Assert.True(requested.Success, Why(requested));
        Assert.Equal(LayoutIdentifications.Requested, requested.LayoutIdentification);
        Assert.Single(requested.VersionsAttempted);
        Assert.Equal(XmlGenerationService.LayoutNotFoundCode, Assert.Single(missing.Diagnostics).Code);
    }

    [Fact]
    public async Task Json_input_uses_the_principal_layout_unless_one_is_requested()
    {
        var services = await PublishedAsync();
        var json = System.Text.Json.JsonSerializer.SerializeToElement(Xsd.SourceXmlReader.Read(
            Xsd.XsdSchemaImporter.ImportSourceInMemory(SourceSchema(v20: true).Files, "origem.xsd"), Xml("2.0", v20: true), GenerationLimits.Default.SourceXml));

        var principal = await services.Generation.GenerateAsync(new GenerateXmlRequest(Key.OrganizationId, Key.TemplateId, Key.Operation, json));
        var v20 = await services.Generation.GenerateAsync(new GenerateXmlRequest(Key.OrganizationId, Key.TemplateId, Key.Operation, json) { Layout = "2.0" });

        Assert.Equal("2.1", principal.VersionsAttempted.Single().SourceLayout); // NumeroNota não existe na 2.1
        Assert.True(v20.Success, Why(v20));
        Assert.Equal("2.0", v20.SourceLayout);
    }

    [Fact]
    public async Task Template_without_layouts_keeps_the_previous_response_and_hash()
    {
        var services = new TestServices();
        var published = await services.PublishAsync(Key, SnapshotFixtures.ErpToDps(), SnapshotFixtures.ErpScenarios());
        var before = (await services.Repository.GetActiveAsync(Key))!.ContentHash;

        var result = await ConvertAsync(services, SnapshotFixtures.ErpSourceXml());
        var json = System.Text.Json.JsonSerializer.Serialize(result);

        Assert.True(result.Success);
        Assert.Null(result.SourceLayout);
        Assert.Null(result.LayoutIdentification);
        Assert.DoesNotContain("Layout", json, StringComparison.OrdinalIgnoreCase);
        var candidate = services.Publication.Prepare(SnapshotFixtures.ErpToDps(), out _)!;
        Assert.Equal(before, candidate.SnapshotHash(null));
        Assert.Equal(1, published.SnapshotVersion);
    }

    [Fact]
    public async Task Layouts_take_part_in_the_snapshot_hash_and_survive_a_cache_miss()
    {
        var services = await PublishedAsync();
        var active = (await services.Repository.GetActiveAsync(Key))!;

        var single = services.Publication.Prepare(SnapshotFixtures.ErpToDps() with { SourceSchema = SourceSchema(false), Layout = Layout("2.1", "1.01") }, out _)!;
        Assert.NotEqual(single.SnapshotHash(null), active.ContentHash);
        Assert.Equal(["2.1", "2.0"], LayoutRules.Labels(active.Content));

        // Cache frio sobre o mesmo repositório: recompila as duas variantes.
        var cold = new TestServices(services.Repository);
        var result = await ConvertAsync(cold, Xml("2.0", v20: true));
        Assert.True(result.Success, Why(result));
        Assert.Equal("2.0", result.SourceLayout);

        // Republicar o mesmo conteúdo não cria versão.
        var again = await services.Publication.PublishAsync(Key, TwoLayouts(), Scenarios(), "autor");
        Assert.Equal(1, again.SnapshotVersion);
    }

    [Fact]
    public async Task Scenario_whose_xml_identifies_as_another_layout_blocks_publication()
    {
        var services = new TestServices();
        IReadOnlyList<FunctionalScenario> scenarios = [Scenario("Nota 2.1", Xml("2.1"), null), Scenario("Nota trocada", Xml("2.1"), "2.0")];

        var result = await services.Publication.PublishAsync(Key, TwoLayouts(), scenarios, "autor");

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == PublicationGates.LayoutScenarioMismatchCode && d.Message.Contains("Nota trocada"));
        Assert.Null(await services.Repository.GetActiveAsync(Key));
    }

    [Fact]
    public async Task Every_layout_needs_its_own_functional_scenario()
    {
        var services = new TestServices();

        var result = await services.Publication.PublishAsync(Key, TwoLayouts(), [Scenario("Nota 2.1", Xml("2.1"), null)], "autor");

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == FunctionalScenarioGate.ScenarioRequiredCode && d.Message.StartsWith("Versão de layout '2.0'"));
    }

    public static TheoryData<string, SnapshotContent> InvalidConfigurations() => new()
    {
        { "alternativa sem principal", SnapshotFixtures.ErpToDps() with { AlternateLayouts = [Variant20()] } },
        { "rótulo repetido", TwoLayouts() with { AlternateLayouts = [Variant20() with { Layout = Layout("2.1", "x") with { Conditions = [new LayoutCondition("/*/@versao", ["2.0"])] } }] } },
        { "variante sem condição", TwoLayouts() with { AlternateLayouts = [Variant20() with { Layout = new LayoutDefinition("2.0", null, []) }] } },
        { "caminho inválido", TwoLayouts() with { Layout = new LayoutDefinition("2.1", null, [new LayoutCondition("//versao", ["2.1"])]) } },
        { "exigir sem condição", SnapshotFixtures.ErpToDps() with { Layout = new LayoutDefinition("2.1", null, []), RequireLayoutIdentification = true } },
    };

    [Theory]
    [MemberData(nameof(InvalidConfigurations))]
    public async Task Invalid_layout_configuration_is_rejected_before_the_gates(string _, SnapshotContent content)
    {
        var services = new TestServices();

        var result = await services.Publication.PublishAsync(Key, content, Scenarios(), "autor");

        Assert.False(result.Success);
        Assert.Equal(LayoutRules.InvalidCode, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public async Task Snapshot_fallback_still_works_across_template_versions_with_layouts()
    {
        var services = new TestServices();
        await services.PublishAsync(Key, SnapshotFixtures.ErpToDps(), SnapshotFixtures.ErpScenarios()); // v1 sem layouts
        await services.PublishAsync(Key, TwoLayouts(), Scenarios());                                     // v2 com layouts

        // 2.5 é desconhecida na v2; a v1 (sem layouts, versao livre) aceita.
        var result = await services.Generation.TransformAsync(Key, Encoding.UTF8.GetBytes(Xml("2.5")), null, [2, 1], null, null);

        Assert.True(result.Success, Why(result));
        Assert.Equal("1", result.VersionUsed);
        Assert.Equal(XmlGenerationService.LayoutUnknownCode, result.VersionsAttempted[0].Diagnostics.Single().Code);
    }

    [Fact]
    public async Task Package_round_trip_keeps_every_layout_and_the_hash()
    {
        var a = await PublishedAsync();
        var package = (await a.Packages.ExportAsync(Key, null, "a"))!;
        var b = new TestServices();

        var imported = await b.Packages.ImportAsync(package, Key, "b");

        Assert.True(imported.Success, string.Join("; ", imported.Diagnostics.Select(d => d.Message)));
        Assert.Equal((await a.Repository.GetActiveAsync(Key))!.ContentHash, imported.SnapshotContentHash);
        var result = await ConvertAsync(b, Xml("2.0", v20: true));
        Assert.True(result.Success, Why(result));
        Assert.Equal("2.0", result.SourceLayout);
    }

    [Fact]
    public async Task Layered_publication_never_drops_the_layouts_of_the_active_version()
    {
        var services = new TestServices();
        var key = new TemplateKey(SnapshotFixtures.Organization, "dps", SnapshotFixtures.Operation);
        await services.PublishAsync(key, TwoLayouts(), Scenarios());
        var baseLayer = (await services.Layered.CreateLayerVersionAsync(LayeredTemplateServiceTests.BaseLayer(), "fornecedor-admin")).Layer.Ref;

        var result = await services.Layered.BindAndPublishAsync(key, baseLayer, Layers.UpdatePolicy.Manual, SnapshotFixtures.DpsScenarios(), "admin");

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == Layers.LayeredTemplateService.LayoutsUnsupportedCode);
        Assert.Equal(1, (await services.Repository.GetActiveAsync(key))!.Version);
    }

    // ---- versões que aceitam o mesmo valor declarado (ex.: NT007 e NT009 com versao="1.01")

    [Fact]
    public async Task Versions_accepting_the_same_declared_value_are_tried_in_the_template_order()
    {
        var services = new TestServices();
        var shared = TwoLayouts() with
        {
            AlternateLayouts = [Variant20() with { Layout = new LayoutDefinition("2.0", "1.00", [new LayoutCondition("/*/@versao", ["2.0", "2.1"])]) }],
        };
        var published = await services.Publication.PublishAsync(Key, shared, Scenarios(), "autor");
        Assert.True(published.Success, string.Join("; ", published.Diagnostics.Select(d => d.Message)));

        var first = await ConvertAsync(services, Xml("2.1"));                  // as duas aceitam 2.1: a 2.1 vem primeiro e valida
        var second = await ConvertAsync(services, Xml("2.1", v20: true));      // diz 2.1 com estrutura da 2.0: a 2.1 reprova, a 2.0 valida
        var only = await ConvertAsync(services, Xml("2.0", v20: true));        // só a 2.0 aceita 2.0

        Assert.True(first.Success, Why(first));
        Assert.Equal(("2.1", LayoutIdentifications.Inferred), (first.SourceLayout, first.LayoutIdentification));
        Assert.True(second.Success, Why(second));
        Assert.Equal("2.0", second.SourceLayout);
        Assert.Equal(["2.1", "2.0"], second.VersionsAttempted.Select(a => a.SourceLayout));
        Assert.Equal(("2.0", LayoutIdentifications.Identified), (only.SourceLayout, only.LayoutIdentification));
    }

    // ---- versão identificada pela tag que existe (sem valor), ex.: grupo que só a NT nova tem

    [Fact]
    public async Task Version_identified_by_a_tag_that_exists_without_comparing_a_value()
    {
        static LayoutCondition Exists(string path) => new(path, []) { Match = LayoutConditionMatch.Present };
        var services = new TestServices();
        var byTag = TwoLayouts() with
        {
            Layout = new LayoutDefinition("2.1", "1.01", [Exists("/*/Identificacao/Numero")]),
            AlternateLayouts = [Variant20() with { Layout = new LayoutDefinition("2.0", "1.00", [Exists("/*/Identificacao/NumeroNota")]) }],
        };
        var published = await services.Publication.PublishAsync(Key, byTag, Scenarios(), "autor");
        Assert.True(published.Success, string.Join("; ", published.Diagnostics.Select(d => d.Message)));

        var v21 = await ConvertAsync(services, Xml(null));
        var v20 = await ConvertAsync(services, Xml(null, v20: true));

        Assert.Equal(("2.1", LayoutIdentifications.Identified), (v21.SourceLayout, v21.LayoutIdentification));
        Assert.Equal(("2.0", LayoutIdentifications.Identified), (v20.SourceLayout, v20.LayoutIdentification));
        Assert.Single(v20.VersionsAttempted);
    }

    [Fact]
    public void Existence_condition_survives_the_stored_json_and_old_json_means_compare_by_value()
    {
        var layout = new LayoutDefinition("NT009", null, [new LayoutCondition("/DPS/@versao", ["1.01"]), new LayoutCondition("/DPS/infDPS/gNovo", []) { Match = LayoutConditionMatch.Present }]);

        var back = System.Text.Json.JsonSerializer.Deserialize<LayoutDefinition>(System.Text.Json.JsonSerializer.Serialize(layout, SnapshotJson.Options), SnapshotJson.Options)!;
        var old = System.Text.Json.JsonSerializer.Deserialize<LayoutDefinition>("""{"SourceLayout":"1.01","Conditions":[{"Path":"/*/@versao","Values":["1.01"]}]}""", SnapshotJson.Options)!;
        var fromEditor = System.Text.Json.JsonSerializer.Deserialize<LayoutCondition>("""{"path":"/DPS/x","values":[],"match":"present"}""", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

        Assert.Equal([LayoutConditionMatch.Value, LayoutConditionMatch.Present], back.Conditions.Select(c => c.Match));
        Assert.Equal(LayoutConditionMatch.Value, Assert.Single(old.Conditions).Match);
        Assert.Equal(LayoutConditionMatch.Present, fromEditor.Match);
        Assert.DoesNotContain("Match", System.Text.Json.JsonSerializer.Serialize(old, SnapshotJson.Options)); // hash de quem só compara valor não muda
    }

    // ---- revisão independente da Fase 24

    [Fact]
    public async Task Overlong_declared_version_is_unknown_and_never_falls_back()
    {
        var services = await PublishedAsync();

        var result = await ConvertAsync(services, Xml("2.1").Replace("versao=\"2.1\"", $"versao=\"{new string('2', 300)}\""));

        Assert.False(result.Success);
        Assert.Equal(XmlGenerationService.LayoutUnknownCode, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public async Task Blank_requested_layout_means_not_requested()
    {
        var services = await PublishedAsync();

        var result = await ConvertAsync(services, Xml("2.0", v20: true), layout: " ");

        Assert.True(result.Success, Why(result));
        Assert.Equal(LayoutIdentifications.Identified, result.LayoutIdentification);
        Assert.Equal("2.0", result.SourceLayout);
    }

    [Fact]
    public async Task Scenario_marked_with_a_layout_is_rejected_when_the_template_has_none()
    {
        var services = new TestServices();
        IReadOnlyList<FunctionalScenario> scenarios = [.. SnapshotFixtures.ErpScenarios().Select(s => s with { Layout = "9.9" })];

        var result = await services.Publication.PublishAsync(Key, SnapshotFixtures.ErpToDps(), scenarios, "autor");

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == PublicationGates.LayoutScenarioUnknownCode);
    }
}
