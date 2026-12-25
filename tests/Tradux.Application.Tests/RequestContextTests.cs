using System.Text.Json;
using System.Xml.Linq;
using Tradux.Application.Generation;
using Tradux.Application.Snapshots;
using Tradux.Application.Testing;
using Tradux.Contracts;
using Tradux.Domain.Mapping;
using Tradux.Domain.SourceData;
using Tradux.Tests.Shared;

namespace Tradux.Application.Tests;

/// <summary>
/// Contexto da requisição (operadores <c>param</c>/<c>now</c>): parâmetros de quem chama e o
/// instante da geração vão na raiz em <c>$params</c>/<c>$now</c>, sempre da requisição — nunca da
/// entrada; cenários fixam parâmetros e instante para o XML esperado continuar determinístico.
/// </summary>
public sealed class RequestContextTests
{
    private static readonly TemplateKey Key = new("org-a", "dps-contexto", "default");
    private static readonly DateTimeOffset Fixed = new(2026, 11, 26, 13, 5, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>DPS por JSON com a discriminação = param("cliente") | now().</summary>
    private static SnapshotContent WithContext() => SnapshotFixtures.SimpleDps() with
    {
        Mapping = new MappingTemplate
        {
            Fields =
            [
                .. SnapshotFixtures.SimpleDps().Mapping.Fields.Where(f => f.DestinationElementName != "discriminacaoServico"),
                new FieldMapping("discriminacaoServico", OperatorNode.Of("concat", OperatorNode.Of("param", new LiteralNode("cliente")), new LiteralNode("|"), OperatorNode.Of("now"))),
            ],
        },
    };

    private static string Discriminacao(string xml) =>
        XDocument.Parse(xml).Root!.Elements().Single(e => e.Name.LocalName == "discriminacaoServico").Value;

    private static string ExpectedNow(DateTimeOffset instant)
    {
        // Mesma regra, árvore com o contexto: o formato do "now" é do motor, não do teste.
        var tree = SourceInputs.Json(SnapshotFixtures.DpsJson(), GenerationLimits.Default, RequestContext.Of(new Dictionary<string, string> { ["cliente"] = "x" }, instant));
        return (string)Engine.Operators.ContextOperatorMethods.Now(tree, null)!;
    }

    [Fact]
    public void Reserved_keys_always_come_from_the_request_never_from_the_input()
    {
        var json = SnapshotFixtures.Json("""{"Numero":"1","$params":{"cliente":"INJETADO"},"$now":"1999-01-01T00:00:00Z","a.b":"ponto"}""");
        var tree = SourceInputs.Json(json, GenerationLimits.Default, RequestContext.Of(new Dictionary<string, string> { ["cliente"] = "REAL" }, Fixed));

        Assert.True(tree.TryGetValue(RequestContext.ParamsKey, out var parameters));
        Assert.Equal("REAL", ((IReadOnlyDictionary<string, object?>)parameters!)["cliente"]);
        Assert.True(tree.TryGetValue(RequestContext.NowKey, out var now));
        Assert.Equal("2026-11-26T13:05:00Z", now);
        Assert.True(tree.TryGetValue("a.b", out var dotted));
        Assert.Equal("ponto", dotted);
        Assert.True(tree.TryGetValue("Numero", out var numero));
        Assert.Equal("1", numero);

        var values = RequestContext.Of(null, Fixed).Apply(new Dictionary<string, object?> { ["$now"] = "x", ["$params"] = "y", ["$value"] = "texto" });
        Assert.Equal("2026-11-26T13:05:00Z", values["$now"]);
        Assert.Empty((IReadOnlyDictionary<string, object?>)values["$params"]!);
        Assert.Equal("texto", values["$value"]);
    }

    [Fact]
    public async Task Generation_uses_request_parameters_and_the_injected_clock()
    {
        var services = new TestServices(time: new FixedClock(Fixed));
        var scenarioNow = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var expected = $"ACME|{ExpectedNow(scenarioNow)}";
        IReadOnlyList<FunctionalScenario> scenarios =
        [
            new FunctionalScenario("DPS com contexto", SnapshotFixtures.DpsJson(),
                Assertions: [new StructuralAssertion("/DPS/discriminacaoServico", AssertionKind.Equals, expected)])
            {
                Parameters = new Dictionary<string, string> { ["cliente"] = "ACME" },
                Now = scenarioNow,
            },
        ];
        await services.PublishAsync(Key, WithContext(), scenarios);

        var result = await services.Generation.GenerateAsync(new GenerateXmlRequest(Key.OrganizationId, Key.TemplateId, Key.Operation, SnapshotFixtures.DpsJson())
        {
            Parameters = new Dictionary<string, string> { ["cliente"] = "Cliente_7" },
        });

        Assert.True(result.Success, string.Join(", ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal($"Cliente_7|{ExpectedNow(Fixed)}", Discriminacao(result.Xml!));

        // Os cenários vão no snapshot com parâmetros e instante (pacote/regressão continuam determinísticos).
        var stored = (await services.Repository.GetActiveAsync(Key))!.Scenarios.Single();
        Assert.Equal("ACME", stored.Parameters!["cliente"]);
        Assert.Equal(scenarioNow, stored.Now);
    }

    [Fact]
    public async Task Missing_parameter_without_default_fails_generation_and_the_publication_gate()
    {
        var services = new TestServices(time: new FixedClock(Fixed));
        var rejected = await services.Publication.PublishAsync(Key, WithContext(), SnapshotFixtures.DpsScenarios(), "autor");
        Assert.False(rejected.Success);

        var scenarios = SnapshotFixtures.DpsScenarios().Select(s => s with { Parameters = new Dictionary<string, string> { ["cliente"] = "ACME" } }).ToList();
        await services.PublishAsync(Key, WithContext(), scenarios);

        // Sem o parâmetro obrigatório, a conversão é recusada antes de gerar, com um diagnóstico explícito.
        var result = await services.Generation.GenerateAsync(new GenerateXmlRequest(Key.OrganizationId, Key.TemplateId, Key.Operation, SnapshotFixtures.DpsJson()));
        Assert.False(result.Success);
        var missing = Assert.Single(result.Diagnostics);
        Assert.Equal(RequestParameters.RequiredMissingCode, missing.Code);
        Assert.Contains("'cliente'", missing.Message);
        Assert.Contains("\"chave\": \"cliente\"", missing.Suggestion);
    }

    [Fact]
    public async Task Parameter_with_default_is_not_required()
    {
        var services = new TestServices(time: new FixedClock(Fixed));
        var content = WithContext() with
        {
            Mapping = new MappingTemplate
            {
                Fields =
                [
                    .. SnapshotFixtures.SimpleDps().Mapping.Fields.Where(f => f.DestinationElementName != "discriminacaoServico"),
                    new FieldMapping("discriminacaoServico", OperatorNode.Of("param", new LiteralNode("cliente"), new LiteralNode("PADRAO"))),
                ],
            },
        };
        Assert.Empty(Engine.Operators.RequestParameterUsage.Required(content.Mapping));
        Assert.Equal(["cliente"], Engine.Operators.RequestParameterUsage.Required(WithContext().Mapping));

        await services.PublishAsync(Key, content, SnapshotFixtures.ScenariosFor(content));
        var result = await services.Generation.GenerateAsync(new GenerateXmlRequest(Key.OrganizationId, Key.TemplateId, Key.Operation, SnapshotFixtures.DpsJson()));
        Assert.True(result.Success, string.Join(", ", result.Diagnostics.Select(d => d.Code)));
        Assert.Equal("PADRAO", Discriminacao(result.Xml!));
    }

    [Fact]
    public void Body_parameter_list_becomes_a_dictionary_with_coded_errors()
    {
        var parameters = RequestParameters.FromList([new RequestParameter("ChaveSeguranca", "abc"), new RequestParameter("Vazio", "")]);
        Assert.Equal("abc", parameters!["ChaveSeguranca"]);
        Assert.Equal("", parameters["Vazio"]);
        Assert.Null(RequestParameters.FromList(null));

        Assert.Equal(RequestParameters.DuplicatedCode, Assert.Throws<Application.CodedArgumentException>(() =>
            RequestParameters.FromList([new RequestParameter("a", "1"), new RequestParameter("a", "2")])).Code);
        Assert.Equal(RequestParameters.NameInvalidCode, Assert.Throws<Application.CodedArgumentException>(() =>
            RequestParameters.FromList([new RequestParameter("com-hifen", "1")])).Code);
        Assert.Equal(RequestParameters.ValueMissingCode, Assert.Throws<Application.CodedArgumentException>(() =>
            RequestParameters.FromList([new RequestParameter("a", null)])).Code);
    }

    [Theory]
    [InlineData("nome-invalido", "x", "Nome de parâmetro")]
    [InlineData("", "x", "Nome de parâmetro")]
    [InlineData("ok", null, "sem valor")]
    public void Invalid_parameters_are_rejected(string name, string? value, string expected)
    {
        var error = Assert.ThrowsAny<ArgumentException>(() =>
            RequestParameters.Validate(new Dictionary<string, string> { [name] = value! }, GenerationLimits.Default));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Parameter_count_and_length_are_limited()
    {
        var limits = new GenerationLimits { MaxParameters = 1, MaxParameterLength = 3 };
        Assert.ThrowsAny<ArgumentException>(() => RequestParameters.Validate(new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" }, limits));
        Assert.Contains("3 caracteres", Assert.ThrowsAny<ArgumentException>(() =>
            RequestParameters.Validate(new Dictionary<string, string> { ["a"] = "1234" }, limits)).Message);
    }

    [Fact]
    public async Task Invalid_parameter_in_generation_is_an_argument_error()
    {
        var services = new TestServices();
        await Assert.ThrowsAnyAsync<ArgumentException>(() => services.Generation.GenerateAsync(
            new GenerateXmlRequest(Key.OrganizationId, Key.TemplateId, Key.Operation, SnapshotFixtures.DpsJson())
            {
                Parameters = new Dictionary<string, string> { ["$params"] = "x" },
            }));
    }

    [Fact]
    public void Draft_test_uses_body_parameters_and_fixed_now()
    {
        var content = WithContext();
        var design = new Design.DraftDesignService(time: new FixedClock(Fixed));
        var request = new Contracts.Design.DraftTestRequest(
            SchemaUploads.Encode(content.SchemaFiles, content.SchemaEntryPoint, content.RootElementName), content.Mapping, SnapshotFixtures.DpsJson())
        {
            LookupTables = content.LookupTables,
            Parameters = new Dictionary<string, string> { ["cliente"] = "Rascunho" },
        };

        var clock = design.Test(request);
        Assert.Equal($"Rascunho|{ExpectedNow(Fixed)}", Discriminacao(clock.Generation!.Xml!));

        var pinnedNow = new DateTimeOffset(2025, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var fixedNow = design.Test(request with { Now = pinnedNow });
        Assert.Equal($"Rascunho|{ExpectedNow(pinnedNow)}", Discriminacao(fixedNow.Generation!.Xml!));
        Assert.NotEqual(Discriminacao(clock.Generation!.Xml!), Discriminacao(fixedNow.Generation!.Xml!));
    }
}
