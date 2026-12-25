using System.Text;
using Tradux.Domain.Layouts;
using Tradux.Engine.Layouts;

namespace Tradux.Engine.Tests;

/// <summary>Identificação da versão de layout por condições sobre uma ou várias tags (ADR-0030).</summary>
public class LayoutIdentifierTests
{
    private const string Ns101 = "http://exemplo.ilustrativo.tradux/dps/v101";
    private const string Ns104 = "http://exemplo.ilustrativo.tradux/dps/v104";

    private static LayoutDefinition Layout(string label, params (string Path, string[] Values)[] conditions) =>
        new(label, "d" + label, conditions.Select(c => new LayoutCondition(c.Path, c.Values)).ToList());

    private static LayoutMatch Identify(LayoutIdentifier identifier, string xml) => identifier.Identify(Encoding.UTF8.GetBytes(xml));

    [Fact]
    public void Root_attribute_identifies_the_variant()
    {
        var identifier = LayoutIdentifier.Create([Layout("1.04", ("/*/@versao", ["1.04"])), Layout("1.01", ("/*/@versao", ["1.01"]))])!;

        Assert.Equal(1, Identify(identifier, "<DPS versao=\"1.01\"><a/></DPS>").VariantIndex);
        Assert.Equal(0, Identify(identifier, "<DPS versao=\" 1.04 \"/>").VariantIndex); // espaços nas pontas não contam
    }

    [Fact]
    public void Nested_attribute_with_wildcard_and_prefixed_names_match_by_local_name()
    {
        var identifier = LayoutIdentifier.Create([Layout("1.01", ("/*/infDPS/@versao", ["1.01"]))])!;
        var xml = $"<n:DPS xmlns:n=\"{Ns101}\"><n:infDPS versao=\"1.01\" Id=\"x\"/></n:DPS>";

        var match = Identify(identifier, xml);

        Assert.Equal(LayoutMatchKind.Identified, match.Kind);
        Assert.Equal("1.01", match.Observed["/*/infDPS/@versao"]);
    }

    [Fact]
    public void Several_tags_must_all_hold_and_namespace_distinguishes_layouts()
    {
        // Mesmo @versao nas duas; o namespace da raiz é quem separa (condições em E).
        var identifier = LayoutIdentifier.Create(
        [
            Layout("A", ("/*/@versao", ["1.00"]), ("/*/#namespace", [Ns101])),
            Layout("B", ("/*/@versao", ["1.00"]), ("/*/#namespace", [Ns104])),
        ])!;

        Assert.Equal(1, Identify(identifier, $"<DPS xmlns=\"{Ns104}\" versao=\"1.00\"/>").VariantIndex);
        Assert.Equal(0, Identify(identifier, $"<DPS xmlns=\"{Ns101}\" versao=\"1.00\"/>").VariantIndex);
        Assert.Equal(LayoutMatchKind.Unknown, Identify(identifier, $"<DPS xmlns=\"{Ns104}\" versao=\"2.00\"/>").Kind);
    }

    [Fact]
    public void Element_text_and_accepted_value_lists_are_supported()
    {
        var identifier = LayoutIdentifier.Create([Layout("v2", ("/Lote/Cabecalho/Versao", ["2", "2.0"]))])!;

        Assert.Equal(LayoutMatchKind.Identified, Identify(identifier, "<Lote><Cabecalho><Versao> 2.0 </Versao></Cabecalho></Lote>").Kind);
        // Elemento com filhos não é texto simples: não conta como declarado.
        Assert.Equal(LayoutMatchKind.Undeclared, Identify(identifier, "<Lote><Cabecalho><Versao>2<x/></Versao></Cabecalho></Lote>").Kind);
    }

    [Fact]
    public void Declared_value_outside_every_variant_is_unknown_and_missing_or_empty_is_undeclared()
    {
        var identifier = LayoutIdentifier.Create([Layout("1.04", ("/*/@versao", ["1.04"])), Layout("1.01", ("/*/@versao", ["1.01"]))])!;

        var unknown = Identify(identifier, "<DPS versao=\"1.05\"/>");
        Assert.Equal(LayoutMatchKind.Unknown, unknown.Kind);
        Assert.Equal("1.05", unknown.Observed["/*/@versao"]);
        Assert.Equal(LayoutMatchKind.Undeclared, Identify(identifier, "<DPS/>").Kind);
        Assert.Equal(LayoutMatchKind.Undeclared, Identify(identifier, "<DPS versao=\"\"/>").Kind);
    }

    [Fact]
    public void Wildcard_skips_siblings_without_the_value_and_first_occurrence_wins()
    {
        var identifier = LayoutIdentifier.Create([Layout("x", ("/*/*/@versao", ["3"]))])!;

        Assert.Equal(LayoutMatchKind.Identified, Identify(identifier, "<R><a/><b versao=\"3\"/><c versao=\"4\"/></R>").Kind);
    }

    [Fact]
    public void Dtd_and_malformed_xml_never_identify_anything()
    {
        var identifier = LayoutIdentifier.Create([Layout("1", ("/*/@versao", ["1"]))])!;

        Assert.Equal(LayoutMatchKind.Undeclared, Identify(identifier, "<!DOCTYPE r [<!ENTITY v \"1\">]><r versao=\"&v;\"/>").Kind);
        Assert.Equal(LayoutMatchKind.Undeclared, Identify(identifier, "isto não é XML").Kind);
    }

    [Theory]
    [InlineData("versao")]
    [InlineData("/")]
    [InlineData("//DPS/@versao")]
    [InlineData("/*/@versao/x")]
    [InlineData("/@versao")]
    [InlineData("/*/n:infDPS")]
    [InlineData("/*/infDPS[1]")]
    [InlineData("/a/b/c/d/e/f/g/h/i")]
    public void Paths_outside_the_restricted_syntax_are_rejected(string path)
    {
        Assert.False(LayoutPath.TryParse(path, out _, out var error));
        Assert.NotEmpty(error);
        Assert.NotEmpty(Layout("x", (path, ["1"])).Problems());
        Assert.Throws<ArgumentException>(() => LayoutIdentifier.Create([Layout("x", (path, ["1"]))]));
    }

    [Fact]
    public void Definition_problems_cover_labels_values_and_repeated_paths()
    {
        Assert.NotEmpty(new LayoutDefinition("1 01", null, []).Problems());
        Assert.NotEmpty(Layout("1", ("/*/@versao", [])).Problems());
        Assert.NotEmpty(Layout("1", ("/*/@versao", ["1"]), ("/*/@versao", ["2"])).Problems());
        Assert.Empty(Layout("1.04", ("/*/infDPS/@versao", ["1.04"]), ("/*/#namespace", [Ns104])).Problems());
        Assert.Null(LayoutIdentifier.Create([new LayoutDefinition("1", null, [])]));
    }

    // ---- revisão independente da Fase 24

    [Fact]
    public void Definition_without_conditions_from_json_is_an_empty_list_not_a_crash()
    {
        var layout = new LayoutDefinition("1.0", null, null!);

        Assert.Empty(layout.Conditions);
        Assert.Null(LayoutIdentifier.Create([layout]));
        Assert.NotEmpty(new LayoutCondition("/*/@versao", null!).Problems());
    }

    [Fact]
    public void Two_text_probes_on_the_same_element_both_read_it()
    {
        var identifier = LayoutIdentifier.Create([Layout("A", ("/r/v", ["1"])), Layout("B", ("/*/v", ["2"]))])!;

        var match = Identify(identifier, "<r><v>2</v></r>");

        Assert.Equal(LayoutMatchKind.Identified, match.Kind);
        Assert.Equal(1, match.VariantIndex);
    }

    [Fact]
    public void Declared_value_longer_than_any_accepted_value_is_unknown_not_undeclared()
    {
        var identifier = LayoutIdentifier.Create([Layout("1", ("/*/@versao", ["1"]))])!;

        var match = Identify(identifier, $"<r versao=\"{new string('9', 300)}\"/>");

        Assert.Equal(LayoutMatchKind.Unknown, match.Kind);
        Assert.Equal(LayoutCondition.MaxValueLength + 1, match.Observed["/*/@versao"].Length);
    }

    [Fact]
    public void Reading_stopped_by_the_node_limit_is_never_treated_as_undeclared()
    {
        var identifier = LayoutIdentifier.Create([Layout("1", ("/*/v", ["1"]))])!;
        var xml = new StringBuilder("<r>");
        for (var i = 0; i < LayoutIdentifier.MaxNodes; i++)
        {
            xml.Append("<x/>");
        }

        xml.Append("<v>1</v></r>");

        Assert.Equal(LayoutMatchKind.LimitReached, Identify(identifier, xml.ToString()).Kind);
    }

    [Fact]
    public void Namespace_alone_is_not_a_declaration_when_other_probes_exist()
    {
        var identifier = LayoutIdentifier.Create([Layout("1.04", ("/*/@versao", ["1.04"]), ("/*/#namespace", [Ns104]))])!;
        var namespaceOnly = LayoutIdentifier.Create([Layout("1.04", ("/*/#namespace", [Ns104]))])!;

        Assert.Equal(LayoutMatchKind.Undeclared, Identify(identifier, $"<DPS xmlns=\"{Ns101}\"/>").Kind);
        Assert.Equal(LayoutMatchKind.Unknown, Identify(namespaceOnly, $"<DPS xmlns=\"{Ns101}\"/>").Kind);
    }

    [Fact]
    public void Text_of_an_element_with_children_is_not_read()
    {
        var identifier = LayoutIdentifier.Create([Layout("1", ("/*/v", ["1"]))])!;

        Assert.Equal(LayoutMatchKind.Undeclared, Identify(identifier, "<r><v>1<w/></v></r>").Kind);
    }

    [Fact]
    public void Three_versions_compare_the_declared_value_as_exact_text_not_as_a_number()
    {
        var identifier = LayoutIdentifier.Create([
            Layout("1.04", ("/*/@versao", ["1.04"])), Layout("1.02", ("/*/@versao", ["1.02"])), Layout("1.01", ("/*/@versao", ["1.01"]))])!;

        Assert.Equal(1, Identify(identifier, "<DPS versao=\"1.02\"/>").VariantIndex);
        Assert.Equal(2, Identify(identifier, "<DPS versao=\"1.01\"/>").VariantIndex);
        Assert.Equal(LayoutMatchKind.Unknown, Identify(identifier, "<DPS versao=\"1.010\"/>").Kind);
        Assert.Equal(LayoutMatchKind.Unknown, Identify(identifier, "<DPS versao=\"1.1\"/>").Kind);
    }

    [Fact]
    public void Several_versions_accepting_the_same_value_are_all_candidates_in_template_order()
    {
        var identifier = LayoutIdentifier.Create([
            Layout("NT007", ("/*/@versao", ["1.01"])), Layout("NT009", ("/*/@versao", ["1.01"])), Layout("1.00", ("/*/@versao", ["1.00"]))])!;

        var match = Identify(identifier, "<DPS versao=\"1.01\"/>");

        Assert.Equal(LayoutMatchKind.Identified, match.Kind);
        Assert.Equal([0, 1], match.Candidates);
        Assert.Equal([2], Identify(identifier, "<DPS versao=\"1.00\"/>").Candidates);
    }

    private static LayoutCondition Exists(string path) => new(path, []) { Match = LayoutConditionMatch.Present };

    [Fact]
    public void A_tag_that_exists_identifies_the_version_whatever_its_content()
    {
        // NT009 tem um grupo que a NT007 não tem; o mesmo versao nas duas.
        var identifier = LayoutIdentifier.Create([
            new LayoutDefinition("NT009", null, [new LayoutCondition("/DPS/@versao", ["1.01"]), Exists("/DPS/infDPS/gNovo")]),
            new LayoutDefinition("NT007", null, [new LayoutCondition("/DPS/@versao", ["1.01"])]),
        ])!;

        Assert.Equal([0, 1], Identify(identifier, "<DPS versao=\"1.01\"><infDPS><gNovo><x>1</x></gNovo></infDPS></DPS>").Candidates);
        Assert.Equal([0, 1], Identify(identifier, "<DPS versao=\"1.01\"><infDPS><gNovo/></infDPS></DPS>").Candidates); // vazia também existe
        Assert.Equal([1], Identify(identifier, "<DPS versao=\"1.01\"><infDPS><outro/></infDPS></DPS>").Candidates);
    }

    [Fact]
    public void Only_existence_conditions_identify_by_the_tag_and_never_count_as_declared_value()
    {
        var identifier = LayoutIdentifier.Create([
            new LayoutDefinition("B", null, [Exists("/r/@novo")]),
            new LayoutDefinition("A", null, [Exists("/r/antigo")]),
        ])!;

        Assert.Equal([0], Identify(identifier, "<r novo=\"\"/>").Candidates); // atributo vazio existe
        Assert.Equal([1], Identify(identifier, "<r><antigo>texto</antigo></r>").Candidates);
        Assert.Equal(LayoutMatchKind.Undeclared, Identify(identifier, "<r><outro/></r>").Kind);
    }

    [Fact]
    public void Same_path_can_be_compared_by_value_in_one_version_and_by_existence_in_another()
    {
        var identifier = LayoutIdentifier.Create([
            new LayoutDefinition("2", null, [new LayoutCondition("/r/v", ["2"])]),
            new LayoutDefinition("qualquer", null, [Exists("/r/v")]),
        ])!;

        Assert.Equal([0, 1], Identify(identifier, "<r><v>2</v></r>").Candidates);
        Assert.Equal([1], Identify(identifier, "<r><v>3</v></r>").Candidates);
    }

    [Fact]
    public void Existence_condition_rejects_values_and_namespace()
    {
        Assert.NotEmpty(new LayoutCondition("/r/v", ["1"]) { Match = LayoutConditionMatch.Present }.Problems());
        Assert.NotEmpty(Exists("/r/#namespace").Problems());
        Assert.Empty(Exists("/r/v").Problems());
        Assert.NotEmpty(new LayoutCondition("/r/v", []).Problems()); // por valor exige valores
    }
}
