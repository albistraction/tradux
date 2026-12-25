using System.Globalization;
using System.Text;
using Tradux.Domain.SourceData;

namespace Tradux.Engine.Operators;

/// <summary>
/// Execução dos operadores de contexto, datas em formato livre, posição em listas, documentos e
/// utilidades de texto (ADR-0027). O contexto da requisição chega na raiz da entrada em chaves
/// reservadas: <see cref="ParamsKey"/> (parâmetros enviados por quem chama) e <see cref="NowKey"/>
/// (instante da geração, fixado pelo serviço — cenários de teste fixam o seu, para o XML esperado
/// continuar determinístico).
/// </summary>
public static class ContextOperatorMethods
{
    public const string ParamsKey = "$params";
    public const string NowKey = "$now";

    // ---- Contexto ----------------------------------------------------------------------

    public static object? Param(SourceDataTree scope, string name, bool hasDefault, object? defaultValue)
    {
        if (scope.Root.TryGetValue(ParamsKey, out var bag) && bag is IReadOnlyDictionary<string, object?> parameters
            && parameters.TryGetValue(name, out var value))
        {
            return value;
        }

        return hasDefault
            ? defaultValue
            : throw new RuleOperatorException("PARAM_MISSING", $"Parâmetro '{name}' não foi enviado na requisição e a regra não tem padrão.");
    }

    public static object? Now(SourceDataTree scope, object? offset)
    {
        var instant = scope.Root.TryGetValue(NowKey, out var now) && ScalarValues.TryToDate(now, out var fixedNow)
            ? fixedNow
            : DateTimeOffset.UtcNow;
        var text = ExtendedOperatorMethods.ToTimeZone(instant.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture), offset ?? "+00:00");
        return text;
    }

    // ---- Datas -------------------------------------------------------------------------

    /// <summary>Lê data em formato livre (ex.: dd/MM/yyyy, yyyyMMdd) e devolve ISO-8601 (só data, data e hora, ou com fuso).</summary>
    public static object? ParseDate(object? value, object? format)
    {
        if (value is null)
        {
            return null;
        }

        var text = Text(value, "parseDate");
        var fmt = Text(format, "parseDate");
        if (!DateTimeOffset.TryParseExact(text, fmt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
        {
            throw new RuleOperatorException("PARSE_DATE_FAILED", $"'parseDate': '{text}' não está no formato '{fmt}'.");
        }

        var hasZone = fmt.Contains('z') || fmt.Contains('K');
        var hasTime = fmt.IndexOfAny(['H', 'h', 'm', 's']) >= 0;
        return hasZone
            ? date.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)
            : hasTime
                ? date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
                : date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static object? DatePart(object? value, object? part)
    {
        if (value is null)
        {
            return null;
        }

        if (!ScalarValues.TryToDate(value, out var date))
        {
            throw new RuleOperatorException("EXPECTED_DATE", $"'datePart' espera data em texto ISO-8601, recebeu '{ScalarValues.DescribeKind(value)}'.");
        }

        return (part as string) switch
        {
            "year" => (decimal)date.Year,
            "month" => date.Month,
            "day" => date.Day,
            "hour" => date.Hour,
            "minute" => date.Minute,
            "second" => date.Second,
            "offsetHours" => (decimal)date.Offset.TotalHours,
            _ => throw new RuleOperatorException(
                "DATE_PART_INVALID", $"'datePart': parte '{part}' inválida (year, month, day, hour, minute, second, offsetHours)."),
        };
    }

    // ---- Posição em listas ------------------------------------------------------------

    public static object? ItemAt(object? list, object? index, Func<SourceDataTree, object?> itemRule, SourceDataTree scope)
    {
        var items = ExtendedOperatorMethods.ItemTrees(list, scope, "itemAt").ToList();
        var i = Integer(index, "itemAt");
        if (i < 0)
        {
            i += items.Count; // -1 = último
        }

        return i >= 0 && i < items.Count ? itemRule(items[i]) : null;
    }

    public static object? LastOf(
        object? list, Func<SourceDataTree, object?> itemRule, Func<SourceDataTree, object?>? condition, SourceDataTree scope) =>
        ExtendedOperatorMethods.ItemTrees(list, scope, "lastOf")
            .Where(item => condition is null || ScalarValues.ToBool(condition(item)))
            .Select(itemRule)
            .LastOrDefault(v => v is not null);

    /// <summary>Valor da sub-regra no item com a maior (desc) ou menor (asc) chave de ordenação, entre os que passam no filtro.</summary>
    public static object? TopOf(
        object? list,
        Func<SourceDataTree, object?> itemRule,
        Func<SourceDataTree, object?> orderKey,
        bool descending,
        Func<SourceDataTree, object?>? condition,
        SourceDataTree scope)
    {
        SourceDataTree? best = null;
        object? bestKey = null;
        foreach (var item in ExtendedOperatorMethods.ItemTrees(list, scope, "topOf"))
        {
            if (condition is not null && !ScalarValues.ToBool(condition(item)) || orderKey(item) is not { } key)
            {
                continue;
            }

            var comparison = bestKey is null ? 1 : ExtendedOperatorMethods.CompareValues(key, bestKey, "topOf");
            if (bestKey is null || (descending ? comparison > 0 : comparison < 0))
            {
                best = item;
                bestKey = key;
            }
        }

        return best is null ? null : itemRule(best);
    }

    // ---- Validação ---------------------------------------------------------------------

    /// <summary>Interrompe a conversão com uma mensagem do autor (use dentro de <c>ifElse</c>/<c>cond</c>).</summary>
    public static object? Fail(object? message) =>
        throw new RuleOperatorException("RULE_FAILED", ScalarValues.TryToText(message, out var text) && text.Length > 0 ? text : "Regra de validação falhou.");

    // ---- Texto -------------------------------------------------------------------------

    /// <summary>Quebra o texto em linhas de até <paramref name="width"/> caracteres, unidas pelo separador; com máximo de linhas, descarta o excesso.</summary>
    public static object? Wrap(object? value, object? width, object? separator, object? maxLines)
    {
        if (value is null)
        {
            return null;
        }

        var text = Text(value, "wrap");
        var size = Integer(width, "wrap");
        if (size < 1)
        {
            throw new RuleOperatorException("WRAP_WIDTH_OUT_OF_RANGE", $"'wrap' espera largura maior que zero, recebeu {size}.");
        }

        var lines = Enumerable.Range(0, (text.Length + size - 1) / size)
            .Select(i => text.Substring(i * size, Math.Min(size, text.Length - (i * size))));
        if (maxLines is not null)
        {
            lines = lines.Take(Integer(maxLines, "wrap"));
        }

        return string.Join(Text(separator, "wrap"), lines);
    }

    /// <summary>Limita o texto a N bytes em UTF-8 sem cortar um caractere ao meio.</summary>
    public static object? TruncateBytes(object? value, object? maxBytes)
    {
        if (value is null)
        {
            return null;
        }

        var text = Text(value, "truncateBytes");
        var max = Integer(maxBytes, "truncateBytes");
        if (Encoding.UTF8.GetByteCount(text) <= max)
        {
            return text;
        }

        var builder = new StringBuilder();
        var used = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            var bytes = Encoding.UTF8.GetByteCount(element);
            if (used + bytes > max)
            {
                break;
            }

            builder.Append(element);
            used += bytes;
        }

        return builder.ToString();
    }

    public static object? Base64(object? value) =>
        value is null ? null : Convert.ToBase64String(Encoding.UTF8.GetBytes(Text(value, "base64")));

    public static object? FormatNumberWithSeparator(object? value, object? format, object? decimalSeparator)
    {
        var formatted = RuleOperatorMethods.FormatNumber(value, format);
        return (decimalSeparator as string) switch
        {
            null or "." => formatted,
            "," => formatted is string text
                ? string.Concat(text.Select(c => c switch { '.' => ',', ',' => '.', _ => c }))
                : formatted,
            _ => throw new RuleOperatorException("DECIMAL_SEPARATOR_INVALID", $"'formatNumber': separador decimal '{decimalSeparator}' inválido (. ou ,)."),
        };
    }

    // ---- Documentos --------------------------------------------------------------------

    /// <summary>Dígito verificador módulo 11 (pesos 2 a 9 da direita para a esquerda; resto 0 ou 1 → 0).</summary>
    public static object? Mod11(object? value)
    {
        if (value is null)
        {
            return null;
        }

        var digits = Text(value, "mod11");
        if (digits.Length == 0 || digits.Any(c => c is < '0' or > '9'))
        {
            throw new RuleOperatorException("EXPECTED_DIGITS", $"'mod11' espera só dígitos, recebeu '{digits}'.");
        }

        return CheckDigit(digits.Select(c => c - '0').ToArray(), maxWeight: 9).ToString(CultureInfo.InvariantCulture);
    }

    public static object? IsCpf(object? value)
    {
        if (value is null)
        {
            return false;
        }

        var digits = (string)ExtendedOperatorMethods.DigitsOnly(value)!;
        if (digits.Length != 11 || digits.Distinct().Count() == 1 || Text(value, "isCpf").Any(char.IsLetter))
        {
            return false;
        }

        var numbers = digits.Select(c => c - '0').ToArray();
        return CpfDigit(numbers[..9]) == numbers[9] && CpfDigit(numbers[..10]) == numbers[10];
    }

    /// <summary>CNPJ numérico ou alfanumérico (letras nas 12 primeiras posições valem o código ASCII − 48).</summary>
    public static object? IsCnpj(object? value)
    {
        if (value is null)
        {
            return false;
        }

        var raw = Text(value, "isCnpj").ToUpperInvariant();
        var chars = raw.Where(char.IsLetterOrDigit).ToArray();
        if (chars.Length != 14 || !chars[12..].All(char.IsDigit) || chars.Distinct().Count() == 1
            || raw.Any(c => !char.IsLetterOrDigit(c) && c is not ('.' or '/' or '-' or ' ')))
        {
            return false;
        }

        var values = chars.Select(c => c - '0').ToArray();
        return CheckDigit(values[..12], maxWeight: 9) == values[12] && CheckDigit(values[..13], maxWeight: 9) == values[13];
    }

    private static int CpfDigit(int[] numbers)
    {
        var sum = 0;
        for (var i = 0; i < numbers.Length; i++)
        {
            sum += numbers[i] * (numbers.Length + 1 - i);
        }

        var rest = sum % 11;
        return rest < 2 ? 0 : 11 - rest;
    }

    private static int CheckDigit(int[] numbers, int maxWeight)
    {
        var sum = 0;
        var weight = 2;
        for (var i = numbers.Length - 1; i >= 0; i--)
        {
            sum += numbers[i] * weight;
            weight = weight == maxWeight ? 2 : weight + 1;
        }

        var rest = sum % 11;
        return rest < 2 ? 0 : 11 - rest;
    }

    private static int Integer(object? value, string operatorName) =>
        ScalarValues.TryToDecimal(value, out var number) && number == decimal.Truncate(number)
            ? checked((int)number)
            : throw new RuleOperatorException(
                "EXPECTED_INTEGER", $"'{operatorName}' espera um número inteiro, recebeu '{ScalarValues.DescribeKind(value)}'.");

    private static string Text(object? value, string operatorName) =>
        value is not null && ScalarValues.TryToText(value, out var text)
            ? text
            : throw new RuleOperatorException(
                "EXPECTED_STRING", $"'{operatorName}' espera texto, recebeu '{ScalarValues.DescribeKind(value)}'.");
}
