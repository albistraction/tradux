using System.Text;
using System.Xml.Linq;
using Tradux.Domain.Mapping;
using Tradux.Engine.Compilation;
using Tradux.Xsd;

namespace Tradux.Engine.Tests;

/// <summary>
/// Atributos no XSD de destino (ADR-0029): viram campos "@nome" do elemento dono, recebem
/// regra como qualquer campo, saem como atributo, valor fixo sai sozinho, obrigatório sem
/// regra é erro de compilação e atributo sozinho não faz um bloco opcional aparecer.
/// </summary>
public class DestinationAttributeTests
{
    private static readonly XNamespace Ns = "urn:exemplo:atributos";

    private const string Xsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:exemplo:atributos"
                   xmlns="urn:exemplo:atributos" elementFormDefault="qualified">
          <xs:element name="Doc">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="inf">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="numero" type="xs:string"/>
                      <xs:element name="extra" minOccurs="0">
                        <xs:complexType>
                          <xs:sequence><xs:element name="texto" type="xs:string"/></xs:sequence>
                          <xs:attribute name="tipo" type="xs:string" use="optional"/>
                        </xs:complexType>
                      </xs:element>
                      <xs:element name="marca" minOccurs="0">
                        <xs:complexType>
                          <xs:attribute name="cor" type="xs:string" use="required"/>
                        </xs:complexType>
                      </xs:element>
                    </xs:sequence>
                    <xs:attribute name="Id" use="required">
                      <xs:simpleType>
                        <xs:restriction base="xs:string"><xs:pattern value="ID[0-9]{3}"/></xs:restriction>
                      </xs:simpleType>
                    </xs:attribute>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
              <xs:attribute name="versao" type="xs:string" use="required" fixed="1.01"/>
              <xs:attribute name="origem" type="xs:string" use="optional"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private static ImportedXsd Import() =>
        XsdSchemaImporter.ImportInMemory(new Dictionary<string, byte[]> { ["doc.xsd"] = Encoding.UTF8.GetBytes(Xsd) }, "doc.xsd");

    private static MappingTemplate Mapping(bool withId = true, MappingTemplate? extra = null, MappingTemplate? marca = null)
    {
        var inf = new List<FieldMapping> { FieldMapping.Direct("Numero", "numero") };
        if (withId)
        {
            inf.Add(new FieldMapping("@Id", OperatorNode.Of("concat", new LiteralNode("ID"), new FieldReferenceNode("Numero"))));
        }

        var complex = new List<ComplexMapping>();
        if (extra is not null)
        {
            complex.Add(new ComplexMapping { DestinationElementName = "extra", Content = extra });
        }

        if (marca is not null)
        {
            complex.Add(new ComplexMapping { DestinationElementName = "marca", Content = marca });
        }

        return new MappingTemplate
        {
            Fields = [FieldMapping.Direct("Origem", "@origem")],
            Complex = [new ComplexMapping { DestinationElementName = "inf", Content = new MappingTemplate { Fields = inf, Complex = complex } }],
        };
    }

    [Fact]
    public void Attributes_are_mapped_written_as_attributes_and_validated()
    {
        var template = TemplateCompiler.Compile(Mapping(), Import());

        var outcome = EngineHarness.Generate(new { Numero = "123", Origem = "erp" }, template);

        Assert.True(outcome.Success, string.Join("; ", outcome.Diagnostics.Select(d => d.Message)));
        var doc = XDocument.Parse(outcome.Xml!);
        Assert.Equal("1.01", doc.Root!.Attribute("versao")!.Value); // fixo: sai sem regra
        Assert.Equal("erp", doc.Root.Attribute("origem")!.Value);
        var inf = doc.Root.Element(Ns + "inf")!;
        Assert.Equal("ID123", inf.Attribute("Id")!.Value);
        Assert.Equal("123", inf.Element(Ns + "numero")!.Value);
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName.StartsWith('@'));
    }

    [Fact]
    public void Optional_attribute_without_value_is_omitted()
    {
        var outcome = EngineHarness.Generate(new { Numero = "123" }, TemplateCompiler.Compile(Mapping(), Import()));

        Assert.True(outcome.Success, string.Join("; ", outcome.Diagnostics.Select(d => d.Message)));
        Assert.Null(XDocument.Parse(outcome.Xml!).Root!.Attribute("origem"));
    }

    [Fact]
    public void Required_attribute_without_mapping_is_a_compile_error_with_its_path()
    {
        var template = TemplateCompiler.Compile(Mapping(withId: false), Import());

        var missing = Assert.Single(template.CompileTimeDiagnostics, d => d.Code == "MAPPING_MISSING_REQUIRED");
        Assert.Equal("/Doc/inf/@Id", missing.DestinationXPath);
    }

    [Fact]
    public void Attribute_value_breaking_the_pattern_fails_xsd_validation()
    {
        var mapping = Mapping(withId: false);
        var inf = mapping.Complex.Single().Content;
        var broken = new MappingTemplate
        {
            Fields = mapping.Fields,
            Complex = [new ComplexMapping { DestinationElementName = "inf", Content = new MappingTemplate { Fields = [.. inf.Fields, new FieldMapping("@Id", new LiteralNode("XX"))] } }],
        };

        var outcome = EngineHarness.Generate(new { Numero = "1" }, TemplateCompiler.Compile(broken, Import()));

        Assert.False(outcome.Success);
        Assert.Contains(outcome.Diagnostics, d => d.Code == "XSD_VALIDATION" && d.Message.Contains("Id", StringComparison.Ordinal));
    }

    [Fact]
    public void Attribute_alone_does_not_make_an_optional_block_appear()
    {
        var extra = new MappingTemplate { Fields = [new FieldMapping("@tipo", new LiteralNode("A")), FieldMapping.Direct("Texto", "texto")] };
        var template = TemplateCompiler.Compile(Mapping(extra: extra), Import());

        var without = EngineHarness.Generate(new { Numero = "123" }, template);
        var with = EngineHarness.Generate(new { Numero = "123", Texto = "oi" }, template);

        Assert.True(without.Success, string.Join("; ", without.Diagnostics.Select(d => d.Message)));
        Assert.Null(XDocument.Parse(without.Xml!).Descendants(Ns + "extra").SingleOrDefault());
        var block = XDocument.Parse(with.Xml!).Descendants(Ns + "extra").Single();
        Assert.Equal("A", block.Attribute("tipo")!.Value);
        Assert.Equal("oi", block.Element(Ns + "texto")!.Value);
    }

    [Fact]
    public void Element_with_only_attributes_is_mappable()
    {
        var marca = new MappingTemplate { Fields = [FieldMapping.Direct("Cor", "@cor")] };
        var template = TemplateCompiler.Compile(Mapping(marca: marca), Import());

        var outcome = EngineHarness.Generate(new { Numero = "123", Cor = "azul" }, template);

        Assert.True(outcome.Success, string.Join("; ", outcome.Diagnostics.Select(d => d.Message)));
        Assert.Equal("azul", XDocument.Parse(outcome.Xml!).Descendants(Ns + "marca").Single().Attribute("cor")!.Value);
    }
}
