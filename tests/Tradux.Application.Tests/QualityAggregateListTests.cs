using Tradux.Application.Design;
using Tradux.Contracts.Design;
using Tradux.Domain.Mapping;
using Tradux.Tests.Shared;

namespace Tradux.Application.Tests;

/// <summary>
/// Suíte estrutural com agregações (ADR-0027): campo passado a um parâmetro "lista" vira lista
/// na entrada sintética, a sub-regra por item lê campos do item, e lista de valores simples
/// (<c>$value</c>) recebe itens texto. Antes, a suíte gerava valor simples e a agregação recusava
/// (AGGREGATE_SOURCE_NOT_LIST) uma entrada válida.
/// </summary>
public sealed class QualityAggregateListTests
{
    [Fact]
    public async Task Aggregates_over_lists_of_objects_and_of_values_pass_the_structural_suite()
    {
        var mapping = SnapshotFixtures.SimpleDps().Mapping;
        var fields = mapping.Fields
            .Where(f => f.DestinationElementName is not ("valorServico" or "discriminacaoServico"))
            .Append(new FieldMapping("valorServico", OperatorNode.Of("sum", new FieldReferenceNode("Itens"), new FieldReferenceNode("Valor"))))
            .Append(new FieldMapping("discriminacaoServico", OperatorNode.Of("joinItems",
                new FieldReferenceNode("Emails.email"), new FieldReferenceNode("$value"), new LiteralNode(";"))))
            .ToList();
        var service = new DraftDesignService(audit: new InMemoryAuditSink());

        var result = await service.QualityAsync(
            new DraftQualityRequest(SnapshotFixtures.UploadFile("exemplo-simples.xsd"), new MappingTemplate { Fields = fields })
            {
                LookupTables = SnapshotFixtures.SimpleDps().LookupTables,
            },
            new Security.AccessPrincipal(SnapshotFixtures.Organization, "ana", []));

        Assert.True(result.Passed, string.Join("; ", result.Report.Cases.Where(c => !c.Passed).Select(c => $"{c.Name}: {c.FailureCode}")));
    }
}
