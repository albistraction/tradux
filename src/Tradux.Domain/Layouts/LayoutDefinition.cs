namespace Tradux.Domain.Layouts;

/// <summary>
/// Identidade de uma variante de layout de um template (ADR-0030): o rótulo da versão do layout
/// de origem (ex.: <c>1.01</c>), o rótulo do layout de destino que ela produz (declarado pelo
/// autor, nunca inferido da saída) e as condições que identificam a variante num XML de entrada.
/// Puro dado de configuração: nenhuma expressão arbitrária é avaliada.
/// </summary>
/// <param name="SourceLayout">Versão do layout de origem; única entre as variantes do template.</param>
/// <param name="TargetLayout">Versão do layout de destino produzido; nulo = não informada.</param>
/// <param name="Conditions">
/// Todas precisam valer (E) para o XML ser identificado como esta variante. Vazio = a variante
/// não é identificável pelo XML (só permitido em template de uma variante).
/// </param>
public sealed record LayoutDefinition(string SourceLayout, string? TargetLayout, IReadOnlyList<LayoutCondition> Conditions)
{
    public const int MaxLabelLength = 32;
    public const int MaxConditions = 8;

    /// <summary>Nunca nulo: JSON sem <c>conditions</c> (ou com <c>null</c>) vira lista vazia.</summary>
    public IReadOnlyList<LayoutCondition> Conditions { get; init; } = Conditions ?? [];

    /// <summary>Rótulo de versão: 1–32 caracteres entre letras, dígitos e <c>. _ -</c>.</summary>
    public static bool IsValidLabel(string? label) =>
        label is { Length: > 0 and <= MaxLabelLength } && label.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>Problemas de forma desta definição (rótulos, quantidade e sintaxe das condições); vazio = válida.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (!IsValidLabel(SourceLayout))
        {
            problems.Add("versão do layout de origem: 1 a 32 caracteres entre letras, dígitos e . _ -");
        }

        if (TargetLayout is not null && !IsValidLabel(TargetLayout))
        {
            problems.Add("versão do layout de destino: 1 a 32 caracteres entre letras, dígitos e . _ -");
        }

        var conditions = Conditions ?? [];
        if (conditions.Count > MaxConditions)
        {
            problems.Add($"no máximo {MaxConditions} condições por versão de layout");
        }

        foreach (var condition in conditions)
        {
            if (condition is null)
            {
                problems.Add("condição vazia");
                continue;
            }

            problems.AddRange(condition.Problems());
        }

        if (conditions.Where(c => c is not null).GroupBy(c => c.Path, StringComparer.Ordinal).Any(g => g.Count() > 1))
        {
            problems.Add("o mesmo caminho aparece em mais de uma condição (junte os valores aceitos numa condição só)");
        }

        return problems;
    }
}

/// <summary>Como uma condição de identificação testa o caminho (ADR-0030).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<LayoutConditionMatch>))]
public enum LayoutConditionMatch
{
    /// <summary>O valor lido no caminho é um dos valores aceitos (padrão; JSON sem <c>match</c>).</summary>
    Value,

    /// <summary>A tag (ou o atributo) do caminho existe no XML, com qualquer conteúdo — ex.: um grupo que só a NT nova tem.</summary>
    Present,
}

/// <summary>
/// Uma condição de identificação. Com <see cref="Match"/> = <see cref="LayoutConditionMatch.Value"/>,
/// o valor lido em <see cref="Path"/> precisa ser um dos <see cref="Values"/> (comparação exata, sem
/// espaços nas pontas); com <see cref="LayoutConditionMatch.Present"/>, basta a tag ou o atributo
/// existir (sem valores).
/// </summary>
/// <param name="Path">Caminho restrito (<see cref="LayoutPath"/>), ex.: <c>/DPS/@versao</c>, <c>/*/infDPS/@versao</c>, <c>/*/#namespace</c>.</param>
/// <param name="Values">Valores aceitos (OU); ao menos um no modo valor, nenhum no modo "existe".</param>
public sealed record LayoutCondition(string Path, IReadOnlyList<string> Values)
{
    public const int MaxValues = 16;
    public const int MaxValueLength = 256;

    /// <summary>Nunca nulo: JSON sem <c>values</c> vira lista vazia.</summary>
    public IReadOnlyList<string> Values { get; init; } = Values ?? [];

    /// <summary>Omitido no JSON quando é o padrão: o conteúdo gravado (e o hash do snapshot) de quem só compara valor não muda.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LayoutConditionMatch Match { get; init; } = LayoutConditionMatch.Value;

    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        var parsed = LayoutPath.TryParse(Path, out var path, out var pathError);
        if (!parsed)
        {
            problems.Add($"caminho '{Truncate(Path)}': {pathError}");
        }

        var values = Values ?? [];
        if (!Enum.IsDefined(Match))
        {
            problems.Add($"caminho '{Truncate(Path)}': modo de condição desconhecido");
        }
        else if (Match == LayoutConditionMatch.Present)
        {
            if (values.Count > 0)
            {
                problems.Add($"caminho '{Truncate(Path)}': a condição \"existe\" não leva valores");
            }

            if (parsed && path.Target == LayoutPathTarget.Namespace)
            {
                problems.Add($"caminho '{Truncate(Path)}': namespace sempre existe; compare o valor dele");
            }
        }
        else if (values.Count == 0 || values.Count > MaxValues)
        {
            problems.Add($"caminho '{Truncate(Path)}': informe de 1 a {MaxValues} valores aceitos");
        }
        else if (values.Any(v => string.IsNullOrWhiteSpace(v) || v.Length > MaxValueLength))
        {
            problems.Add($"caminho '{Truncate(Path)}': valor aceito vazio ou com mais de {MaxValueLength} caracteres");
        }

        return problems;
    }

    private static string Truncate(string? text) => text is null ? "" : text.Length <= 80 ? text : text[..80] + "…";
}
