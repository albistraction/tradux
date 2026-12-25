using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Tradux.Domain.SourceData;

namespace Tradux.Engine.Operators;

/// <summary>
/// Execução dos operadores estendidos (ADR-0027): aritmética decimal, comparação, texto,
/// escolha múltipla, datas e agregação sobre listas. Mesmas regras do catálogo inicial:
/// coerção por <see cref="ScalarValues"/>, cultura invariante, nulo explícito (operando nulo
/// devolve nulo nas contas — use <c>coalesce</c>/<c>setDefault</c> para tratar como zero) e
/// toda falha como <see cref="RuleOperatorException"/> com código estável.
/// </summary>
public static class ExtendedOperatorMethods
{
    // ---- Aritmética -------------------------------------------------------------------

    public static object? Add(object?[] values) => Fold(values, "add", static (a, b) => a + b);

    public static object? Multiply(object?[] values) => Fold(values, "multiply", static (a, b) => a * b);

    public static object? Subtract(object? a, object? b) =>
        a is null || b is null ? null : Number(a, "subtract") - Number(b, "subtract");

    public static object? Divide(object? a, object? b)
    {
        if (a is null || b is null)
        {
            return null;
        }

        var divisor = Number(b, "divide");
        return divisor == 0
            ? throw new RuleOperatorException("DIVISION_BY_ZERO", "'divide': divisão por zero.")
            : Number(a, "divide") / divisor;
    }

    public static object? Round(object? value, object? digits, object? mode)
    {
        if (value is null)
        {
            return null;
        }

        var places = Integer(digits, "round");
        if (places is < 0 or > 28)
        {
            throw new RuleOperatorException("ROUND_DIGITS_OUT_OF_RANGE", $"'round' aceita de 0 a 28 casas, recebeu {places}.");
        }

        var rounding = (mode as string) switch
        {
            null or "halfUp" => MidpointRounding.AwayFromZero,
            "halfEven" => MidpointRounding.ToEven,
            "truncate" => MidpointRounding.ToZero,
            "ceiling" => MidpointRounding.ToPositiveInfinity,
            "floor" => MidpointRounding.ToNegativeInfinity,
            _ => throw new RuleOperatorException(
                "ROUND_MODE_INVALID", $"'round': modo '{mode}' inválido (halfUp, halfEven, truncate, ceiling, floor)."),
        };
        return decimal.Round(Number(value, "round"), places, rounding);
    }

    public static object? Abs(object? value) => value is null ? null : Math.Abs(Number(value, "abs"));

    public static object? Min(object?[] values) => Extreme(values, "min", pickGreater: false);

    public static object? Max(object?[] values) => Extreme(values, "max", pickGreater: true);

    // ---- Comparação --------------------------------------------------------------------

    public static object? GreaterOrEqual(object? a, object? b) => CompareValues(a, b, "greaterOrEqual") >= 0;

    public static object? LessOrEqual(object? a, object? b) => CompareValues(a, b, "lessOrEqual") <= 0;

    public static object? Between(object? value, object? min, object? max) =>
        CompareValues(value, min, "between") >= 0 && CompareValues(value, max, "between") <= 0;

    public static object? In(object?[] values) => values.Skip(1).Any(option => (bool)RuleOperatorMethods.AreEqual(values[0], option)!);

    public static object? NotIn(object?[] values) => !(bool)In(values)!;

    // ---- Texto -------------------------------------------------------------------------

    public static object? Upper(object? value) => value is null ? null : Text(value, "upper").ToUpperInvariant();

    public static object? Lower(object? value) => value is null ? null : Text(value, "lower").ToLowerInvariant();

    /// <summary>Só os dígitos 0-9 (tira máscara de CNPJ, CPF, CEP, telefone).</summary>
    public static object? DigitsOnly(object? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = Text(value, "digitsOnly");
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= '0' and <= '9')
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>Tira acentos e cedilha (decomposição Unicode, descarta as marcas).</summary>
    public static object? RemoveAccents(object? value)
    {
        if (value is null)
        {
            return null;
        }

        var decomposed = Text(value, "removeAccents").Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Texto vazio ou só com espaços vira nulo (para <c>coalesce</c>/<c>setDefault</c> tratarem).</summary>
    public static object? BlankToNull(object? value) =>
        value is string text && string.IsNullOrWhiteSpace(text) ? null : value;

    public static object? Length(object? value) => value is null ? 0m : (decimal)Text(value, "length").Length;

    public static object? Contains(object? value, object? part) =>
        value is not null && Text(value, "contains").Contains(Text(part, "contains"), StringComparison.Ordinal);

    public static object? StartsWith(object? value, object? part) =>
        value is not null && Text(value, "startsWith").StartsWith(Text(part, "startsWith"), StringComparison.Ordinal);

    public static object? EndsWith(object? value, object? part) =>
        value is not null && Text(value, "endsWith").EndsWith(Text(part, "endsWith"), StringComparison.Ordinal);

    /// <summary>Os últimos N caracteres (o texto inteiro se for menor).</summary>
    public static object? Right(object? value, object? count)
    {
        if (value is null)
        {
            return null;
        }

        var text = Text(value, "right");
        var n = Integer(count, "right");
        return n < 0
            ? throw new RuleOperatorException("RIGHT_LENGTH_OUT_OF_RANGE", $"'right' espera tamanho maior ou igual a zero, recebeu {n}.")
            : text.Length <= n ? text : text[^n..];
    }

    /// <summary>Parte <paramref name="index"/> (0 = primeira) do texto dividido pelo separador; nulo se não existir.</summary>
    public static object? Split(object? value, object? separator, object? index)
    {
        if (value is null)
        {
            return null;
        }

        var parts = Text(value, "split").Split(Text(separator, "split"));
        var i = Integer(index, "split");
        return i >= 0 && i < parts.Length ? parts[i] : null;
    }

    public static object? Matches(object? value, Regex pattern) =>
        value is not null && RegexCall(() => pattern.IsMatch(Text(value, "matches")));

    public static object? RegexReplace(object? value, Regex pattern, object? replacement) =>
        value is null ? null : RegexCall(() => pattern.Replace(Text(value, "regexReplace"), Text(replacement, "regexReplace")));

    // ---- Datas -------------------------------------------------------------------------

    public static object? AddDays(object? date, object? days) =>
        date is null ? null : ShiftDate(date, "addDays", d => d.AddDays(Integer(days, "addDays")));

    public static object? AddMonths(object? date, object? months) =>
        date is null ? null : ShiftDate(date, "addMonths", d => d.AddMonths(Integer(months, "addMonths")));

    /// <summary>Dias inteiros entre duas datas (b − a), pelo calendário de cada uma.</summary>
    public static object? DaysBetween(object? a, object? b) =>
        a is null || b is null ? null : (decimal)(Date(b, "daysBetween").Date - Date(a, "daysBetween").Date).Days;

    /// <summary>O mesmo instante em outro fuso (ex.: "-03:00"), como xs:dateTime com o deslocamento.</summary>
    public static object? ToTimeZone(object? date, object? offset)
    {
        if (date is null)
        {
            return null;
        }

        var text = Text(offset, "toTimeZone");
        if (!TimeSpan.TryParseExact(text.TrimStart('+', '-'), @"hh\:mm", CultureInfo.InvariantCulture, out var span) || text.Length != 6
            || (text[0] != '+' && text[0] != '-'))
        {
            throw new RuleOperatorException("TIMEZONE_INVALID", $"'toTimeZone' espera fuso no formato ±hh:mm, recebeu '{text}'.");
        }

        var shift = text[0] == '-' ? -span : span;
        return Date(date, "toTimeZone").ToOffset(shift).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    // ---- Agregação sobre listas -------------------------------------------------------

    public static object? Sum(object? list, Func<SourceDataTree, object?> itemRule, SourceDataTree scope)
    {
        var total = 0m;
        foreach (var value in ItemTrees(list, scope, "sum").Select(itemRule))
        {
            if (value is not null)
            {
                total += Number(value, "sum");
            }
        }

        return total;
    }

    public static object? Count(object? list, Func<SourceDataTree, object?>? condition, SourceDataTree scope) =>
        (decimal)ItemTrees(list, scope, "count").Count(item => condition is null || ScalarValues.ToBool(condition(item)));

    public static object? Any(object? list, Func<SourceDataTree, object?> condition, SourceDataTree scope) =>
        ItemTrees(list, scope, "any").Any(item => ScalarValues.ToBool(condition(item)));

    public static object? All(object? list, Func<SourceDataTree, object?> condition, SourceDataTree scope) =>
        ItemTrees(list, scope, "all").All(item => ScalarValues.ToBool(condition(item)));

    public static object? MinOf(object? list, Func<SourceDataTree, object?> itemRule, SourceDataTree scope) =>
        Extreme(ItemTrees(list, scope, "minOf").Select(itemRule).ToArray(), "minOf", pickGreater: false);

    public static object? MaxOf(object? list, Func<SourceDataTree, object?> itemRule, SourceDataTree scope) =>
        Extreme(ItemTrees(list, scope, "maxOf").Select(itemRule).ToArray(), "maxOf", pickGreater: true);

    /// <summary>Primeiro valor não nulo da sub-regra entre os itens que passam no filtro (opcional).</summary>
    public static object? FirstOf(
        object? list, Func<SourceDataTree, object?> itemRule, Func<SourceDataTree, object?>? condition, SourceDataTree scope) =>
        ItemTrees(list, scope, "firstOf")
            .Where(item => condition is null || ScalarValues.ToBool(condition(item)))
            .Select(itemRule)
            .FirstOrDefault(v => v is not null);

    public static object? JoinItems(object? list, Func<SourceDataTree, object?> itemRule, object? separator, SourceDataTree scope) =>
        string.Join(
            separator is null ? string.Empty : Text(separator, "joinItems"),
            ItemTrees(list, scope, "joinItems").Select(itemRule).Where(v => v is not null).Select(v => Text(v, "joinItems")));

    // ---- Apoio -------------------------------------------------------------------------

    /// <summary>Árvores dos itens (mesma forma do bloco "for each": chaves do item, <c>$index</c>, raiz da entrada).</summary>
    internal static IEnumerable<SourceDataTree> ItemTrees(object? list, SourceDataTree scope, string operatorName) => list switch
    {
        null => [],
        string or IDictionary or IReadOnlyDictionary<string, object?> => throw new RuleOperatorException(
            "AGGREGATE_SOURCE_NOT_LIST", $"'{operatorName}' espera uma lista, recebeu '{ScalarValues.DescribeKind(list)}'."),
        IEnumerable items => items.Cast<object?>().Select((item, index) =>
            SourceDataTree.FromItem(item, new Dictionary<string, object?> { ["$index"] = (decimal)index }, scope.Root)),
        _ => throw new RuleOperatorException(
            "AGGREGATE_SOURCE_NOT_LIST", $"'{operatorName}' espera uma lista, recebeu '{ScalarValues.DescribeKind(list)}'."),
    };

    private static object? Fold(object?[] values, string operatorName, Func<decimal, decimal, decimal> step)
    {
        if (values.Any(v => v is null))
        {
            return null;
        }

        var result = Number(values[0], operatorName);
        for (var i = 1; i < values.Length; i++)
        {
            result = step(result, Number(values[i], operatorName));
        }

        return result;
    }

    /// <summary>Menor/maior valor não nulo (números ou datas ISO); nulo se não houver nenhum.</summary>
    private static object? Extreme(object?[] values, string operatorName, bool pickGreater)
    {
        object? best = null;
        foreach (var value in values.Where(v => v is not null))
        {
            if (best is null || (pickGreater ? CompareValues(value, best, operatorName) > 0 : CompareValues(value, best, operatorName) < 0))
            {
                best = value;
            }
        }

        return best is string text && ScalarValues.TryToDecimal(text, out var number) ? number : best;
    }

    internal static int CompareValues(object? a, object? b, string operatorName)
    {
        if (a is null || b is null)
        {
            throw new RuleOperatorException("COMPARISON_NULL_OPERAND", $"'{operatorName}' não aceita operando nulo.");
        }

        if (ScalarValues.TryToDecimal(a, out var da) && ScalarValues.TryToDecimal(b, out var db))
        {
            return da.CompareTo(db);
        }

        if (ScalarValues.TryToDate(a, out var dateA) && ScalarValues.TryToDate(b, out var dateB))
        {
            return dateA.CompareTo(dateB);
        }

        if (a is string textA && b is string textB)
        {
            return string.CompareOrdinal(textA, textB);
        }

        throw new RuleOperatorException(
            "COMPARISON_INCOMPATIBLE_TYPES",
            $"'{operatorName}' não sabe comparar '{ScalarValues.DescribeKind(a)}' com '{ScalarValues.DescribeKind(b)}'.");
    }

    private static object ShiftDate(object date, string operatorName, Func<DateTimeOffset, DateTimeOffset> shift)
    {
        var text = Text(date, operatorName);
        var shifted = shift(Date(date, operatorName));
        return shifted.ToString(SameForm(text), CultureInfo.InvariantCulture);
    }

    /// <summary>Formato que reproduz a forma do texto recebido: mês, data ou data e hora; com ou sem fração; sem fuso, "Z" ou ±hh:mm.</summary>
    private static string SameForm(string text)
    {
        if (text.Length == 7)
        {
            return "yyyy-MM";
        }

        var zone = text.EndsWith('Z') ? "'Z'"
            : text.Length > 10 && (text[^6] is '+' or '-') && text[^3] == ':' ? "zzz"
            : string.Empty;
        if (!text.Contains('T'))
        {
            return "yyyy-MM-dd" + zone;
        }

        return "yyyy-MM-ddTHH:mm:ss" + (text.Contains('.') ? ".FFFFFFF" : string.Empty) + zone;
    }

    private static DateTimeOffset Date(object? value, string operatorName) =>
        ScalarValues.TryToDate(value, out var date)
            ? date
            : throw new RuleOperatorException(
                "EXPECTED_DATE", $"'{operatorName}' espera data em texto ISO-8601, recebeu '{ScalarValues.DescribeKind(value)}'.");

    private static decimal Number(object? value, string operatorName) =>
        ScalarValues.TryToDecimal(value, out var number)
            ? number
            : throw new RuleOperatorException(
                "EXPECTED_NUMBER", $"'{operatorName}' espera um número, recebeu '{ScalarValues.DescribeKind(value)}'.");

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

    private static T RegexCall<T>(Func<T> call)
    {
        try
        {
            return call();
        }
        catch (RegexMatchTimeoutException)
        {
            throw new RuleOperatorException("REGEX_TIMEOUT", "A expressão regular estourou o tempo máximo de avaliação.");
        }
    }
}
