using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using Tradux.Api.IntegrationTests.Infrastructure;
using Tradux.Application.Testing;
using Tradux.Domain.Mapping;
using Tradux.Tests.Shared;

namespace Tradux.Api.IntegrationTests;

/// <summary>
/// Coleção com item de reserva (ADR-0027) de ponta a ponta: cadastro pelos gates (estruturais —
/// a lista vazia é um caso válido — e cenários) e conversão pela API com MongoDB real.
/// </summary>
[Collection(MongoCollection.Name)]
public sealed class CollectionFallbackApiTests(MongoFixture mongo)
{
    private const string Name = "pedido-reserva";
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;

    private static MappingTemplate WithFallback()
    {
        var mapping = SnapshotFixtures.PedidoComItens().Mapping;
        var itens = mapping.Complex.Single();
        var item = itens.Content.Collections.Single();
        var withFallback = new CollectionMapping
        {
            DestinationElementName = item.DestinationElementName,
            SourceCollectionPath = item.SourceCollectionPath,
            Filter = item.Filter,
            ItemContent = item.ItemContent,
            WhenEmpty = new MappingTemplate
            {
                Fields =
                [
                    new FieldMapping("descricao", new LiteralNode("Pedido sem itens")),
                    FieldMapping.Direct("ValorTotal", "valorUnitario"),
                ],
            },
        };
        return new MappingTemplate
        {
            Fields = mapping.Fields,
            Complex = [new ComplexMapping { DestinationElementName = itens.DestinationElementName, Content = new MappingTemplate { Collections = [withFallback] } }],
        };
    }

    [Fact]
    public async Task Empty_list_converts_to_the_fallback_item_after_publishing_through_the_gates()
    {
        await using var factory = new ApiFactory(mongo);
        var admin = factory.CreateClient();
        var content = SnapshotFixtures.PedidoComItens();
        var emptyOrder = JsonDocument.Parse("""{ "Numero": "PED-002", "ValorTotal": 80, "Itens": [] }""").RootElement.Clone();

        using var register = await admin.PutAsJsonAsync($"/v1/templates/{Name}", new
        {
            schema = new
            {
                files = content.SchemaFiles.Select(f => new { name = f.Key, contentBase64 = Convert.ToBase64String(f.Value) }),
                entryPoint = content.SchemaEntryPoint,
            },
            mapping = WithFallback(),
            scenarios = new[]
            {
                new FunctionalScenario("Pedido com itens", SnapshotFixtures.PedidoJson(), Assertions: [new StructuralAssertion("/PedidoComItens/itens/item", AssertionKind.Count, "2")]),
                new FunctionalScenario("Pedido sem itens", emptyOrder, Assertions: [new StructuralAssertion("/PedidoComItens/itens/item", AssertionKind.Count, "1")]),
            },
        }, Web);
        var registered = await register.Content.ReadAsStringAsync();
        Assert.True(register.StatusCode == HttpStatusCode.OK, registered);

        using var converted = await admin.PostAsJsonAsync(
            ApiTestHelpers.XmlRoute(SnapshotFixtures.Organization, Name, "default"), new { data = emptyOrder }, Web);
        var result = await converted.Content.ReadFromJsonAsync<JsonElement>(Web);
        Assert.True(converted.StatusCode == HttpStatusCode.OK, result.ToString());

        var item = Assert.Single(XDocument.Parse(result.GetProperty("xml").GetString()!).Descendants(), e => e.Name.LocalName == "item");
        Assert.Equal("Pedido sem itens", item.Elements().Single(e => e.Name.LocalName == "descricao").Value);
        Assert.Equal("80.00", item.Elements().Single(e => e.Name.LocalName == "valorUnitario").Value);
    }
}
