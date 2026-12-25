using System.Text;
using Tradux.Application.Generation;
using Tradux.Tests.Shared;

namespace Tradux.Application.Tests;

/// <summary>
/// Validação do XSD de origem como parâmetro da conversão: sistemas que já validam o XML antes de
/// enviar pedem <c>validateSource=false</c>; o motor não valida de novo a entrada, mas o XML gerado
/// continua validado pelo XSD de destino e o XML de entrada continua precisando ser bem formado.
/// </summary>
public sealed class SourceValidationOptOutTests
{
    private static readonly TemplateKey Key = new(SnapshotFixtures.Organization, "erp-validacao", SnapshotFixtures.Operation);

    private static async Task<TestServices> PublishedAsync()
    {
        var services = new TestServices();
        await services.PublishAsync(Key, SnapshotFixtures.ErpToDps(), SnapshotFixtures.ErpScenarios());
        return services;
    }

    private static Task<Contracts.GenerationResult> ConvertAsync(TestServices services, string xml, bool validateSource) =>
        services.Generation.TransformAsync(Key, Encoding.UTF8.GetBytes(xml), null, null, null, null, validateSource: validateSource);

    [Fact]
    public async Task Valid_xml_converts_the_same_with_or_without_source_validation()
    {
        var services = await PublishedAsync();
        var validated = await ConvertAsync(services, SnapshotFixtures.ErpSourceXml(), validateSource: true);
        var trusted = await ConvertAsync(services, SnapshotFixtures.ErpSourceXml(), validateSource: false);

        Assert.True(validated.Success, string.Join(", ", validated.Diagnostics.Select(d => d.Code)));
        Assert.True(trusted.Success, string.Join(", ", trusted.Diagnostics.Select(d => d.Code)));
        Assert.Equal(validated.Xml, trusted.Xml);
    }

    [Fact]
    public async Task Without_source_validation_extra_input_is_not_checked_but_the_output_still_is()
    {
        var services = await PublishedAsync();
        // Elemento que o XSD de origem não declara: só a validação de origem reprova.
        var extra = SnapshotFixtures.ErpSourceXml().Replace("</Serie>", "</Serie><NaoDeclarado>x</NaoDeclarado>", StringComparison.Ordinal);
        Assert.NotEqual(SnapshotFixtures.ErpSourceXml(), extra);

        var validated = await ConvertAsync(services, extra, validateSource: true);
        Assert.Contains(validated.Diagnostics, d => d.Code == XmlGenerationService.SourceXmlInvalidCode);

        var trusted = await ConvertAsync(services, extra, validateSource: false);
        Assert.True(trusted.Success, string.Join(", ", trusted.Diagnostics.Select(d => $"{d.Code}: {d.Message}")));

        // CNPJ fora do padrão: com validação, reprova na entrada; sem, o XSD de destino reprova a saída.
        var badCnpj = SnapshotFixtures.ErpSourceXml().Replace("12345678000199", "123", StringComparison.Ordinal);
        Assert.Contains((await ConvertAsync(services, badCnpj, validateSource: true)).Diagnostics, d => d.Code == XmlGenerationService.SourceXmlInvalidCode);
        var output = await ConvertAsync(services, badCnpj, validateSource: false);
        Assert.False(output.Success);
        Assert.Null(output.Xml);
        Assert.DoesNotContain(output.Diagnostics, d => d.Code == XmlGenerationService.SourceXmlInvalidCode);

        // Malformado continua recusado.
        var malformed = await ConvertAsync(services, "<NotaErp><aberto>", validateSource: false);
        Assert.Contains(malformed.Diagnostics, d => d.Code == XmlGenerationService.SourceXmlInvalidCode);
    }
}
