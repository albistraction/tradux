using System.Text;
using Tradux.Application.ReferenceData;

namespace Tradux.Application.Tests;

/// <summary>Importação de tabelas de referência (ADR-0027): CSV e JSON, com limites e mensagens com linha.</summary>
public sealed class ReferenceTableImportTests
{
    private static readonly ReferenceTableLimits Limits = new();

    private static ReferenceTableData Csv(string text, char? delimiter = null, ReferenceTableLimits? limits = null) =>
        ReferenceTableImport.ParseCsv(Encoding.UTF8.GetBytes(text), delimiter, limits ?? Limits);

    [Fact]
    public void Csv_with_semicolon_quotes_escaped_quotes_and_embedded_newlines()
    {
        var data = Csv("codigo;descricao;aliquota\r\n01.01;\"Análise; desenvolvimento\";2.00\r\n01.02;\"Linha 1\nLinha 2 com \"\"aspas\"\"\";5\r\n");

        Assert.Equal(["codigo", "descricao", "aliquota"], data.Columns);
        Assert.Equal(2, data.Rows.Count);
        Assert.Equal("Análise; desenvolvimento", data.Rows[0][1]);
        Assert.Equal("Linha 1\nLinha 2 com \"aspas\"", data.Rows[1][1]);
        Assert.Equal("5", data.Rows[1][2]);
    }

    [Fact]
    public void Comma_delimiter_is_detected_from_the_header_and_can_be_forced()
    {
        var detected = Csv("codigo,descricao\n1,\"um, dois\"\n");
        Assert.Equal("um, dois", detected.Rows[0][1]);

        // Separador explícito: a vírgula vira parte do valor.
        var forced = Csv("codigo;descricao\n1;a,b\n", ';');
        Assert.Equal("a,b", forced.Rows[0][1]);
    }

    [Fact]
    public void Bom_blank_lines_and_missing_trailing_newline_are_tolerated()
    {
        var data = Csv("﻿codigo;nome\n\n1;a\n\n2;b");

        Assert.Equal("codigo", data.Columns[0]);
        Assert.Equal(["1", "2"], data.Rows.Select(r => r[0]));
    }

    [Fact]
    public void Empty_unquoted_cell_is_null_and_quoted_empty_cell_is_empty_text()
    {
        var data = Csv("codigo;a;b\n1;;\"\"\n");

        Assert.Null(data.Rows[0][1]);
        Assert.Equal("", data.Rows[0][2]);
    }

    [Theory]
    [InlineData("codigo;nome\n1;a;extra\n", "linha 2: 3 valor(es) para 2 coluna(s)")]
    [InlineData("codigo;nome\n1;\"aberto\n", "aspas abertas")]
    [InlineData("codigo;nome\n1;\"a\"b\n", "depois das aspas")]
    [InlineData("codigo;;nome\n1;2;3\n", "coluna 2 não tem nome")]
    [InlineData("", "CSV vazio")]
    public void Malformed_csv_is_rejected_with_the_line(string csv, string expected)
    {
        var error = Assert.Throws<ArgumentException>(() => Csv(csv));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Csv_limits_are_enforced()
    {
        var limits = new ReferenceTableLimits { MaxRows = 2, MaxColumns = 2, MaxCellLength = 5, MaxBytes = 64 };

        Assert.Contains("mais de 2 linhas", Assert.Throws<ArgumentException>(() => Csv("k\n1\n2\n3\n", limits: limits)).Message);
        Assert.Contains("3 colunas", Assert.Throws<ArgumentException>(() => Csv("a;b;c\n1;2;3\n", limits: limits)).Message);
        Assert.Contains("5 caracteres", Assert.Throws<ArgumentException>(() => Csv("k\n123456\n", limits: limits)).Message);
        Assert.Contains("64 bytes", Assert.Throws<ArgumentException>(() => Csv("k\n" + new string('1', 80), limits: limits)).Message);
    }

    [Fact]
    public void Csv_must_be_utf8()
    {
        var latin1 = new byte[] { (byte)'k', (byte)'\n', 0xE9, (byte)'\n' }; // 'é' em Latin-1
        Assert.Contains("UTF-8", Assert.Throws<ArgumentException>(() => ReferenceTableImport.ParseCsv(latin1, null, Limits)).Message);
    }

    [Fact]
    public void Json_keeps_number_text_exactly_and_accepts_nulls()
    {
        var data = ReferenceTableImport.ParseJson(Encoding.UTF8.GetBytes("""{"columns":["codigo","aliquota","obs"],"rows":[["01",1.50,null],["02",true,"x"]]}"""), Limits);

        Assert.Equal("1.50", data.Rows[0][1]);
        Assert.Null(data.Rows[0][2]);
        Assert.Equal("true", data.Rows[1][1]);
    }

    [Theory]
    [InlineData("""[1,2]""", "objeto com 'columns'")]
    [InlineData("""{"columns":["a"],"rows":[{"a":1}]}""", "linha 1")]
    [InlineData("""{"columns":["a"],"rows":[[{"x":1}]]}""", "texto, número, booleano ou nulo")]
    [InlineData("""{"columns":[1],"rows":[]}""", "'columns'[0]")]
    [InlineData("""{"columns":""", "JSON inválido")]
    public void Malformed_json_is_rejected(string json, string expected)
    {
        var error = Assert.Throws<ArgumentException>(() => ReferenceTableImport.ParseJson(Encoding.UTF8.GetBytes(json), Limits));
        Assert.Contains(expected, error.Message);
    }
}
