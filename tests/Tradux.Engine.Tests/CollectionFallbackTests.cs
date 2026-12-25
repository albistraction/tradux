using System.Xml.Linq;
using Tradux.Domain.Mapping;
using Tradux.Engine.Compilation;
using Tradux.Xsd;

namespace Tradux.Engine.Tests;

/// <summary>Coleção vazia com conteúdo de reserva (<see cref="CollectionMapping.WhenEmpty"/>, ADR-0027).</summary>
public class CollectionFallbackTests
{
    private static readonly XNamespace Ns = "http://exemplo.ilustrativo.tradux/pedido-colecao/v1";

    private static CompiledTemplate Compile() => TemplateCompiler.Compile(new MappingTemplate
    {
        Fields = [FieldMapping.Direct("Numero", "numero"), FieldMapping.Direct("ValorTotal", "valorTotal")],
        Complex =
        [
            new ComplexMapping
            {
                DestinationElementName = "itens",
                Content = new MappingTemplate
                {
                    Collections =
                    [
                        new CollectionMapping
                        {
                            DestinationElementName = "item",
                            SourceCollectionPath = "Itens",
                            ItemContent = new MappingTemplate
                            {
                                Fields = [FieldMapping.Direct("Descricao", "descricao"), FieldMapping.Direct("ValorUnitario", "valorUnitario")],
                            },
                            WhenEmpty = new MappingTemplate
                            {
                                Fields =
                                [
                                    new FieldMapping("descricao", new LiteralNode("Serviço único")),
                                    FieldMapping.Direct("ValorTotal", "valorUnitario"),
                                ],
                            },
                        },
                    ],
                },
            },
        ],
    }, XsdFiles.Import(RepositoryPaths.Combine("docs", "schemas", "exemplo-colecao.xsd")));

    [Fact]
    public void Empty_collection_emits_one_item_from_the_enclosing_scope()
    {
        var outcome = EngineHarness.Generate(new { Numero = "P1", ValorTotal = 42.5m, Itens = Array.Empty<object>() }, Compile());

        Assert.True(outcome.Success, string.Join("; ", outcome.Diagnostics.Select(d => d.Message)));
        var item = Assert.Single(XDocument.Parse(outcome.Xml!).Descendants(Ns + "item"));
        Assert.Equal("Serviço único", item.Element(Ns + "descricao")!.Value);
        Assert.Equal("42.50", item.Element(Ns + "valorUnitario")!.Value);
    }

    [Fact]
    public void Non_empty_collection_ignores_the_fallback()
    {
        var outcome = EngineHarness.Generate(
            new { Numero = "P1", ValorTotal = 3m, Itens = new[] { new { Descricao = "a", ValorUnitario = 1m }, new { Descricao = "b", ValorUnitario = 2m } } },
            Compile());

        Assert.True(outcome.Success, string.Join("; ", outcome.Diagnostics.Select(d => d.Message)));
        Assert.Equal(["a", "b"], XDocument.Parse(outcome.Xml!).Descendants(Ns + "descricao").Select(e => e.Value));
    }
}
