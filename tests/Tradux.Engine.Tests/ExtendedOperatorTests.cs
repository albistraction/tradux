using Tradux.Domain.Mapping;
using Tradux.Domain.ReferenceData;
using Tradux.Domain.SourceData;
using Tradux.Engine.Compilation;
using Tradux.Engine.Operators;

namespace Tradux.Engine.Tests;

/// <summary>Operadores estendidos e tabelas de referência (ADR-0027), avaliados pela mesma compilação dos campos.</summary>
public class ExtendedOperatorTests
{
    private static readonly object Nota = new
    {
        Cnpj = "12.345.678/0001-90",
        Descricao = "Serviço de manutenção",
        CodigoServico = "1401",
        Municipio = "4205407",
        Emissao = "2026-01-31",
        EmissaoHora = "2026-01-31T23:30:00Z",
        Branco = "   ",
        Itens = new object[]
        {
            new { Valor = 100.10m, Aliquota = 0.05m, Tipo = "S" },
            new { Valor = 50m, Aliquota = 0.02m, Tipo = "P" },
            new { Valor = 25.5m, Aliquota = 0.05m, Tipo = "S" },
        },
    };

    private static readonly IReadOnlyDictionary<string, ReferenceTable> Tables = new Dictionary<string, ReferenceTable>
    {
        ["municipios"] = new("municipios", ["ibge", "nome", "uf"], [["4205407", "Florianópolis", "SC"], ["3550308", "São Paulo", "SP"]]),
        ["servicosValidos"] = new("servicosValidos", ["codigo"], [["1401"], ["1402"]]),
    };

    private static object? Eval(RuleNode rule, object? source = null) =>
        TemplateCompiler.CompileRule(rule, referenceTables: Tables)(EngineHarness.Source(source ?? Nota));

    private static RuleNode F(string path) => new FieldReferenceNode(path);

    private static RuleNode L(object? value) => new LiteralNode(value);

    private static RuleNode Op(string name, params RuleNode[] args) => OperatorNode.Of(name, args);

    private static string Code(Action act) => Assert.Throws<RuleOperatorException>(act).Code;

    [Fact]
    public void Arithmetic_is_decimal_and_null_propagates()
    {
        Assert.Equal(6m, Eval(Op("add", L(1m), L(2m), L(3m))));
        Assert.Equal(0.3m, Eval(Op("add", L(0.1m), L(0.2m)))); // decimal, nunca 0.30000000000000004
        Assert.Equal(7.5m, Eval(Op("subtract", L(10m), L(2.5m))));
        Assert.Equal(5.005m, Eval(Op("multiply", L(100.10m), L(0.05m))));
        Assert.Null(Eval(Op("add", L(1m), F("NaoExiste"))));
        Assert.Equal(1m, Eval(Op("add", L(1m), Op("coalesce", F("NaoExiste"), L(0m)))));
        Assert.Equal("DIVISION_BY_ZERO", Code(() => Eval(Op("divide", L(1m), L(0m)))));
        Assert.Equal(2m, Eval(Op("max", L(1m), L("2"), F("NaoExiste"))));
    }

    [Theory]
    [InlineData(null, "2.35")]
    [InlineData("halfUp", "2.35")]
    [InlineData("halfEven", "2.34")]
    [InlineData("truncate", "2.34")]
    [InlineData("ceiling", "2.35")]
    public void Round_supports_explicit_modes(string? mode, string expected)
    {
        var rule = mode is null ? Op("round", L(2.345m), L(2m)) : Op("round", L(2.345m), L(2m), L(mode));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Eval(rule));
    }

    [Fact]
    public void Text_operators_sanitize_values()
    {
        Assert.Equal("12345678000190", Eval(Op("digitsOnly", F("Cnpj"))));
        Assert.Equal("SERVICO DE MANUTENCAO", Eval(Op("upper", Op("removeAccents", F("Descricao")))));
        Assert.Null(Eval(Op("blankToNull", F("Branco"))));
        Assert.Equal("padrão", Eval(Op("setDefault", Op("blankToNull", F("Branco")), L("padrão"))));
        Assert.Equal(21m, Eval(Op("length", F("Descricao"))));
        Assert.Equal("0190", Eval(Op("right", Op("digitsOnly", F("Cnpj")), L(4m))));
        Assert.Equal("0001-90", Eval(Op("split", F("Cnpj"), L("/"), L(1m))));
        Assert.Null(Eval(Op("split", F("Cnpj"), L("/"), L(5m))));
        Assert.Equal(true, Eval(Op("startsWith", F("CodigoServico"), L("14"))));
        Assert.Equal(true, Eval(Op("matches", F("Municipio"), L(@"^\d{7}$"))));
        Assert.Equal("12345678000190", Eval(Op("regexReplace", F("Cnpj"), L(@"[^0-9]"), L(""))));
    }

    [Fact]
    public void Regex_pattern_must_be_a_valid_literal()
    {
        Assert.Throws<NotSupportedException>(() => TemplateCompiler.CompileRule(Op("matches", F("Cnpj"), F("Descricao"))));
        Assert.Throws<NotSupportedException>(() => TemplateCompiler.CompileRule(Op("matches", F("Cnpj"), L("(unclosed"))));
    }

    [Fact]
    public void Membership_and_ranges()
    {
        Assert.Equal(true, Eval(Op("in", F("CodigoServico"), L("1401"), L("1402"))));
        Assert.Equal(true, Eval(Op("in", L(1401m), L("1401")))); // número × texto pelo valor, como equals
        Assert.Equal(false, Eval(Op("notIn", F("CodigoServico"), L("1401"))));
        Assert.Equal(true, Eval(Op("between", L(5m), L(1m), L(5m))));
        Assert.Equal(true, Eval(Op("greaterOrEqual", F("Emissao"), L("2026-01-31"))));
    }

    [Fact]
    public void Switch_picks_first_match_evaluates_only_that_branch_and_requires_default_or_match()
    {
        // O ramo não escolhido divide por zero: não pode ser avaliado.
        var rule = Op("switch", F("CodigoServico"),
            L("9999"), Op("divide", L(1m), L(0m)),
            L("1401"), L("manutenção"),
            L("outro"));
        Assert.Equal("manutenção", Eval(rule));
        Assert.Equal("outro", Eval(Op("switch", L("x"), L("1401"), L("a"), L("outro"))));
        Assert.Equal("SWITCH_NO_MATCH", Code(() => Eval(Op("switch", L("x"), L("1401"), L("a")))));
    }

    [Fact]
    public void Dates_shift_keep_their_form_and_convert_time_zones()
    {
        Assert.Equal("2026-02-28", Eval(Op("addMonths", F("Emissao"), L(1m))));
        Assert.Equal("2026-02-01", Eval(Op("addDays", F("Emissao"), L(1m))));
        // Mantém a forma recebida (revisão da Fase 23): fração, "Z", fuso e mês.
        Assert.Equal("2024-02-01T10:00:00.5", Eval(Op("addDays", L("2024-01-31T10:00:00.5"), L(1m))));
        Assert.Equal("2024-02-01T10:00:00Z", Eval(Op("addDays", L("2024-01-31T10:00:00Z"), L(1m))));
        Assert.Equal("2024-02-01T10:00:00-03:00", Eval(Op("addDays", L("2024-01-31T10:00:00-03:00"), L(1m))));
        Assert.Equal("2024-02-01-03:00", Eval(Op("addDays", L("2024-01-31-03:00"), L(1m))));
        Assert.Equal("2024-06", Eval(Op("addMonths", L("2024-05"), L(1m))));
        Assert.Equal(31m, Eval(Op("daysBetween", L("2026-01-01"), L("2026-02-01"))));
        Assert.Equal("2026-01-31T20:30:00-03:00", Eval(Op("toTimeZone", F("EmissaoHora"), L("-03:00"))));
        Assert.Equal("TIMEZONE_INVALID", Code(() => Eval(Op("toTimeZone", F("EmissaoHora"), L("BRT")))));
    }

    [Fact]
    public void Aggregates_evaluate_a_sub_rule_per_item_with_root_scope_available()
    {
        var itemTax = Op("multiply", F("Valor"), F("Aliquota"));
        Assert.Equal(175.6m, Eval(Op("sum", F("Itens"), F("Valor"))));
        Assert.Equal(7.28m, Eval(Op("round", Op("sum", F("Itens"), itemTax), L(2m))));
        Assert.Equal(2m, Eval(Op("count", F("Itens"), Op("equals", F("Tipo"), L("S")))));
        Assert.Equal(3m, Eval(Op("count", F("Itens"))));
        Assert.Equal(true, Eval(Op("any", F("Itens"), Op("equals", F("Tipo"), L("P")))));
        Assert.Equal(false, Eval(Op("all", F("Itens"), Op("equals", F("Tipo"), L("S")))));
        Assert.Equal(25.5m, Eval(Op("minOf", F("Itens"), F("Valor"))));
        Assert.Equal(50m, Eval(Op("firstOf", F("Itens"), F("Valor"), Op("equals", F("Tipo"), L("P")))));
        Assert.Equal("S;P;S", Eval(Op("joinItems", F("Itens"), F("Tipo"), L(";"))));
        // Dentro da sub-regra, o escopo raiz continua sendo a entrada inteira.
        Assert.Equal("1401|1401|1401", Eval(Op("joinItems", F("Itens"), new FieldReferenceNode("CodigoServico", FieldScope.Root), L("|"))));
        Assert.Equal(0m, Eval(Op("sum", F("NaoExiste"), F("Valor"))));
        Assert.Equal("AGGREGATE_SOURCE_NOT_LIST", Code(() => Eval(Op("sum", F("Descricao"), F("Valor")))));
    }

    [Fact]
    public void Reference_tables_lookup_columns_and_membership()
    {
        Assert.Equal("Florianópolis", Eval(Op("lookup", F("Municipio"), L("municipios"))));
        Assert.Equal("SC", Eval(Op("lookupColumn", F("Municipio"), L("municipios"), L("uf"))));
        Assert.Equal("??", Eval(Op("lookupColumn", L("0000000"), L("municipios"), L("uf"), L("??"))));
        Assert.Equal("LOOKUP_KEY_NOT_FOUND", Code(() => Eval(Op("lookupColumn", L("0000000"), L("municipios"), L("uf")))));
        Assert.Equal(true, Eval(Op("inTable", F("CodigoServico"), L("servicosValidos"))));
        Assert.Equal(false, Eval(Op("inTable", L("9999"), L("servicosValidos"))));
    }

    [Fact]
    public void Missing_reference_table_or_column_fails_at_compile_time()
    {
        Assert.Throws<InvalidOperationException>(() =>
            TemplateCompiler.CompileRule(Op("lookup", F("Municipio"), L("naoExiste")), referenceTables: Tables));
        Assert.Throws<InvalidOperationException>(() =>
            TemplateCompiler.CompileRule(Op("lookupColumn", F("Municipio"), L("municipios"), L("pais")), referenceTables: Tables));
        Assert.Throws<InvalidOperationException>(() =>
            TemplateCompiler.CompileRule(Op("lookup", F("CodigoServico"), L("servicosValidos")), referenceTables: Tables));
    }

    [Fact]
    public void Inline_template_table_wins_over_reference_table_with_the_same_name()
    {
        var inline = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["municipios"] = new Dictionary<string, string> { ["4205407"] = "local" },
        };
        var rule = TemplateCompiler.CompileRule(Op("lookup", F("Municipio"), L("municipios")), lookupTables: inline, referenceTables: Tables);
        Assert.Equal("local", rule(EngineHarness.Source(Nota)));
    }

    [Fact]
    public void Reference_table_rejects_duplicate_keys_and_ragged_rows()
    {
        Assert.Throws<ArgumentException>(() => new ReferenceTable("t", ["k", "v"], [["1", "a"], ["1", "b"]]));
        Assert.Throws<ArgumentException>(() => new ReferenceTable("t", ["k", "v"], [["1"]]));
        Assert.Throws<ArgumentException>(() => new ReferenceTable("t", ["k", "k"], []));
    }
}

/// <summary>Contexto da requisição, cond, posição em listas, datas em formato livre e documentos (ADR-0027).</summary>
public class ContextOperatorTests
{
    private static readonly Dictionary<string, object?> Entrada = new()
    {
        ["$params"] = new Dictionary<string, object?> { ["ambiente"] = "2" },
        ["$now"] = "2026-11-26T13:05:00Z",
        ["Tipo"] = "4",
        ["Valor"] = 10m,
        ["Data"] = "26/11/2026 08:30",
        ["Texto"] = "ABCDEFGHIJ",
        ["Eventos"] = new object[]
        {
            new Dictionary<string, object?> { ["Data"] = "2026-01-01", ["Tipo"] = "A", ["Id"] = "1" },
            new Dictionary<string, object?> { ["Data"] = "2026-03-01", ["Tipo"] = "B", ["Id"] = "2" },
            new Dictionary<string, object?> { ["Data"] = "2026-02-01", ["Tipo"] = "A", ["Id"] = "3" },
        },
    };

    private static object? Eval(RuleNode rule) => TemplateCompiler.CompileRule(rule)(EngineHarness.Source(Entrada));

    private static RuleNode F(string path) => new FieldReferenceNode(path);

    private static RuleNode L(object? value) => new LiteralNode(value);

    private static RuleNode Op(string name, params RuleNode[] args) => OperatorNode.Of(name, args);

    private static string Code(Action act) => Assert.Throws<RuleOperatorException>(act).Code;

    [Fact]
    public void Cond_returns_first_true_branch_lazily()
    {
        var rule = Op("cond",
            Op("equals", F("Tipo"), L("1")), Op("divide", L(1m), L(0m)),
            Op("and", Op("in", F("Tipo"), L("3"), L("4")), Op("greaterThan", F("Valor"), L(0m))), L("tributável"),
            L("isento"));
        Assert.Equal("tributável", Eval(rule));
        Assert.Equal("COND_NO_MATCH", Code(() => Eval(Op("cond", Op("equals", F("Tipo"), L("9")), L("x")))));
    }

    [Fact]
    public void Param_and_now_come_from_the_request_context()
    {
        Assert.Equal("2", Eval(Op("param", L("ambiente"))));
        Assert.Equal("1", Eval(Op("param", L("naoEnviado"), L("1"))));
        Assert.Equal("PARAM_MISSING", Code(() => Eval(Op("param", L("naoEnviado")))));
        Assert.Throws<NotSupportedException>(() => TemplateCompiler.CompileRule(Op("param", F("Tipo"))));
        Assert.Equal("2026-11-26T10:05:00-03:00", Eval(Op("now", L("-03:00"))));
        Assert.Equal("2026-11-26T13:05:00+00:00", Eval(Op("now")));
    }

    [Fact]
    public void Dates_in_free_format_and_parts()
    {
        Assert.Equal("2026-11-26T08:30:00", Eval(Op("parseDate", F("Data"), L("dd/MM/yyyy HH:mm"))));
        Assert.Equal("2026-11-01", Eval(Op("parseDate", L("202611"), L("yyyyMM"))));
        Assert.Equal("PARSE_DATE_FAILED", Code(() => Eval(Op("parseDate", F("Data"), L("yyyyMMdd")))));
        Assert.Equal(11m, Eval(Op("datePart", L("2026-11-26"), L("month"))));
        Assert.Equal(-3m, Eval(Op("datePart", L("2026-11-26T10:00:00-03:00"), L("offsetHours"))));
    }

    [Fact]
    public void Position_in_lists()
    {
        Assert.Equal("1", Eval(Op("itemAt", F("Eventos"), L(0m), F("Id"))));
        Assert.Equal("3", Eval(Op("itemAt", F("Eventos"), L(-1m), F("Id"))));
        Assert.Null(Eval(Op("itemAt", F("Eventos"), L(9m), F("Id"))));
        Assert.Equal("3", Eval(Op("lastOf", F("Eventos"), F("Id"), Op("equals", F("Tipo"), L("A")))));
        Assert.Equal("2", Eval(Op("topOf", F("Eventos"), F("Id"), F("Data"), L("desc"))));
        Assert.Equal("3", Eval(Op("topOf", F("Eventos"), F("Id"), F("Data"), L("desc"), Op("equals", F("Tipo"), L("A")))));
        Assert.Equal("1", Eval(Op("topOf", F("Eventos"), F("Id"), F("Data"), L("asc"))));
    }

    [Fact]
    public void Text_utilities_and_validation()
    {
        Assert.Equal("ABCD|EFGH|IJ", Eval(Op("wrap", F("Texto"), L(4m), L("|"))));
        Assert.Equal("ABCD|EFGH", Eval(Op("wrap", F("Texto"), L(4m), L("|"), L(2m))));
        Assert.Equal("aç", Eval(Op("truncateBytes", L("açúcar"), L(4m)))); // ç = 2 bytes, ú não cabe
        Assert.Equal("dGVzdGU=", Eval(Op("base64", L("teste"))));
        Assert.Equal("1234,50", Eval(Op("formatNumber", L(1234.5m), L("0.00"), L(","))));
        Assert.Equal("1.234,50", Eval(Op("formatNumber", L(1234.5m), L("#,##0.00"), L(","))));
        Assert.Equal("1234.50", Eval(Op("formatNumber", L(1234.5m), L("0.00"))));
        Assert.Equal("RULE_FAILED", Code(() => Eval(Op("ifElse", Op("equals", F("Tipo"), L("4")), Op("fail", L("tipo 4 não aceito")), L("ok")))));
    }

    [Fact]
    public void Brazilian_document_checks()
    {
        Assert.Equal("9", Eval(Op("mod11", L("1234567"))));
        Assert.Equal(true, Eval(Op("isCpf", L("529.982.247-25"))));
        Assert.Equal(false, Eval(Op("isCpf", L("529.982.247-24"))));
        Assert.Equal(false, Eval(Op("isCpf", L("111.111.111-11"))));
        Assert.Equal(true, Eval(Op("isCnpj", L("11.222.333/0001-81"))));
        Assert.Equal(false, Eval(Op("isCnpj", L("11.222.333/0001-80"))));
        Assert.Equal(true, Eval(Op("isCnpj", L("12.ABC.345/01DE-35")))); // CNPJ alfanumérico (2026)
        Assert.Equal(false, Eval(Op("isCnpj", L("529.982.247-25"))));
    }
}
