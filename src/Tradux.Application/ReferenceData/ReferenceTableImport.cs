using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Tradux.Application.ReferenceData;

/// <summary>
/// Limites das tabelas de referência (seção <c>Tradux:ReferenceTables</c>, ADR-0027). Valem para
/// gravação e importação; o snapshot embute a tabela inteira, então o tamanho também protege o
/// documento do snapshot e o cache.
/// </summary>
public sealed class ReferenceTableLimits
{
    public const string SectionName = "Tradux:ReferenceTables";

    /// <summary>Corpo máximo de gravação/importação (CSV ou JSON).</summary>
    public long MaxBytes { get; set; } = 4L * 1024 * 1024;

    public int MaxRows { get; set; } = 50_000;

    public int MaxColumns { get; set; } = 50;

    /// <summary>Tamanho máximo de um valor (nome de coluna ou célula), em caracteres.</summary>
    public int MaxCellLength { get; set; } = 4_000;

    public static ReferenceTableLimits Default { get; } = new();

    /// <exception cref="InvalidOperationException">Limite não positivo.</exception>
    public ReferenceTableLimits Validated() =>
        MaxBytes > 0 && MaxRows > 0 && MaxColumns > 0 && MaxCellLength > 0
            ? this
            : throw new InvalidOperationException($"'{SectionName}': todos os limites precisam ser positivos.");
}

/// <summary>Colunas e linhas lidas de uma importação (ainda não validadas pelo domínio).</summary>
public sealed record ReferenceTableData(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string?>> Rows);

/// <summary>
/// Leitura de tabelas de referência importadas (ADR-0027) — CSV (UTF-8, cabeçalho = colunas,
/// separador <c>;</c> ou <c>,</c>, campos entre aspas com <c>""</c> como aspas literal) e JSON
/// (<c>{"columns":[...],"rows":[[...]]}</c>). Erros viram <see cref="ArgumentException"/> com linha
/// e motivo — nunca o conteúdo da célula.
/// </summary>
public static class ReferenceTableImport
{
    /// <summary>
    /// Lê CSV. <paramref name="delimiter"/> nulo = detecta pelo cabeçalho (o mais frequente entre
    /// <c>;</c> e <c>,</c> fora de aspas; empate = <c>;</c>). Linha vazia é ignorada. Célula vazia
    /// sem aspas vira nulo (valor ausente); <c>""</c> vira texto vazio.
    /// </summary>
    /// <exception cref="ArgumentException">CSV malformado, codificação inválida ou acima dos limites.</exception>
    public static ReferenceTableData ParseCsv(byte[] content, char? delimiter, ReferenceTableLimits limits)
    {
        CheckSize(content, limits);
        if (delimiter is { } d && d is not (';' or ','))
        {
            throw new ArgumentException("Separador do CSV: ';' ou ','.", nameof(delimiter));
        }

        var text = Decode(content);
        var separator = delimiter ?? Detect(text);
        var records = new List<(int Line, List<string?> Cells)>();
        var cells = new List<string?>();
        var cell = new StringBuilder();
        var line = 1;
        var recordLine = 1;
        var quoted = false;      // dentro de um campo entre aspas
        var wasQuoted = false;   // o campo atual começou com aspas
        var afterQuote = false;  // aspas de fechamento já lidas: só separador ou fim de linha

        void EndCell()
        {
            if (cell.Length > limits.MaxCellLength)
            {
                throw new ArgumentException($"CSV, linha {recordLine}: valor acima de {limits.MaxCellLength} caracteres.");
            }

            cells.Add(cell.Length == 0 && !wasQuoted ? null : cell.ToString());
            cell.Clear();
            wasQuoted = false;
            afterQuote = false;
        }

        void EndRecord()
        {
            EndCell();
            var blank = cells.Count == 1 && cells[0] is null;
            if (!blank)
            {
                if (records.Count > limits.MaxRows) // cabeçalho + MaxRows linhas
                {
                    throw new ArgumentException($"CSV com mais de {limits.MaxRows} linhas de dados.");
                }

                records.Add((recordLine, cells));
            }

            cells = [];
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                        afterQuote = true;
                    }
                }
                else
                {
                    if (c == '\n')
                    {
                        line++;
                    }

                    cell.Append(c);
                }

                continue;
            }

            if (c == separator)
            {
                EndCell();
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                EndRecord();
                line++;
                recordLine = line;
            }
            else if (afterQuote)
            {
                throw new ArgumentException($"CSV, linha {line}: texto depois das aspas de fechamento (use \"\" para aspas dentro do valor).");
            }
            else if (c == '"' && cell.Length == 0 && !wasQuoted)
            {
                quoted = true;
                wasQuoted = true;
            }
            else
            {
                cell.Append(c);
            }
        }

        if (quoted)
        {
            throw new ArgumentException($"CSV, linha {recordLine}: aspas abertas e não fechadas até o fim do arquivo.");
        }

        if (cell.Length > 0 || wasQuoted || cells.Count > 0)
        {
            EndRecord();
        }

        if (records.Count == 0)
        {
            throw new ArgumentException("CSV vazio: a primeira linha precisa ser o cabeçalho com os nomes das colunas.");
        }

        var header = records[0].Cells;
        if (header.Count > limits.MaxColumns)
        {
            throw new ArgumentException($"CSV com {header.Count} colunas (limite {limits.MaxColumns}).");
        }

        var columns = header.Select((h, index) => h?.Trim() is { Length: > 0 } name
            ? name
            : throw new ArgumentException($"CSV, cabeçalho: a coluna {index + 1} não tem nome.")).ToList();

        var rows = new List<IReadOnlyList<string?>>(records.Count - 1);
        foreach (var (recordAt, values) in records.Skip(1))
        {
            if (values.Count != columns.Count)
            {
                throw new ArgumentException(
                    $"CSV, linha {recordAt}: {values.Count} valor(es) para {columns.Count} coluna(s) (separador '{separator}').");
            }

            rows.Add(values);
        }

        return new ReferenceTableData(columns, rows);
    }

    /// <summary>
    /// Lê JSON <c>{"columns":["codigo",...],"rows":[["01",...],...]}</c>. Células: texto ou nulo;
    /// número e booleano viram o texto exato do JSON (ex.: <c>1.50</c> continua <c>"1.50"</c>).
    /// </summary>
    /// <exception cref="ArgumentException">JSON malformado, forma errada ou acima dos limites.</exception>
    public static ReferenceTableData ParseJson(byte[] content, ReferenceTableLimits limits)
    {
        CheckSize(content, limits);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"JSON inválido (linha {ex.LineNumber + 1}).", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryProperty(root, "columns", out var columnsElement) || columnsElement.ValueKind != JsonValueKind.Array
                || !TryProperty(root, "rows", out var rowsElement) || rowsElement.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException("JSON da tabela: objeto com 'columns' (lista de nomes) e 'rows' (lista de linhas, cada uma uma lista de valores).");
            }

            if (columnsElement.GetArrayLength() > limits.MaxColumns)
            {
                throw new ArgumentException($"Tabela com {columnsElement.GetArrayLength()} colunas (limite {limits.MaxColumns}).");
            }

            if (rowsElement.GetArrayLength() > limits.MaxRows)
            {
                throw new ArgumentException($"Tabela com mais de {limits.MaxRows} linhas.");
            }

            var columns = columnsElement.EnumerateArray()
                .Select((c, i) => c.ValueKind == JsonValueKind.String ? c.GetString()! : throw new ArgumentException($"'columns'[{i}] precisa ser texto."))
                .ToList();
            var rows = new List<IReadOnlyList<string?>>(rowsElement.GetArrayLength());
            var rowIndex = 0;
            foreach (var row in rowsElement.EnumerateArray())
            {
                rowIndex++;
                if (row.ValueKind != JsonValueKind.Array)
                {
                    throw new ArgumentException($"'rows', linha {rowIndex}: precisa ser uma lista de valores.");
                }

                rows.Add(row.EnumerateArray().Select(value => Scalar(value, rowIndex)).ToList());
            }

            return new ReferenceTableData(columns, rows);
        }
    }

    private static string? Scalar(JsonElement value, int row) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => throw new ArgumentException($"'rows', linha {row.ToString(CultureInfo.InvariantCulture)}: valores precisam ser texto, número, booleano ou nulo."),
    };

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static void CheckSize(byte[] content, ReferenceTableLimits limits)
    {
        if (content.LongLength > limits.MaxBytes)
        {
            throw new ArgumentException($"Tabela acima do limite de {limits.MaxBytes} bytes.");
        }
    }

    private static string Decode(byte[] content)
    {
        try
        {
            var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(content);
            return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
        }
        catch (DecoderFallbackException ex)
        {
            throw new ArgumentException("CSV precisa estar em UTF-8 (bytes inválidos encontrados).", ex);
        }
    }

    private static char Detect(string text)
    {
        int semicolons = 0, commas = 0;
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && c is '\r' or '\n')
            {
                break;
            }
            else if (!quoted && c == ';')
            {
                semicolons++;
            }
            else if (!quoted && c == ',')
            {
                commas++;
            }
        }

        return commas > semicolons ? ',' : ';';
    }
}
