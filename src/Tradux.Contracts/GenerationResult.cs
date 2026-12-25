using System.Text.Json.Serialization;

namespace Tradux.Contracts;

/// <summary>
/// Resultado da geração de XML (seção 26 do requisito de origem,
/// docs/api/README.md §3–4), igual em <c>POST …/xml</c>, <c>…/transform</c> e
/// <c>…/convert?format=json</c>.
/// </summary>
public sealed record GenerationResult(
    bool Success,
    string? Xml,
    IReadOnlyList<Diagnostic> Diagnostics,
    [property: JsonPropertyName("durationMs"), JsonConverter(typeof(MillisecondsTimeSpanJsonConverter))]
    TimeSpan Duration)
{
    /// <summary>Versão de snapshot que produziu o resultado; <c>null</c> quando nenhuma versão gerou XML válido.</summary>
    public string? VersionUsed { get; init; }

    /// <summary>Versões tentadas, em ordem (seção 17). Vazio quando o template não tem versão ativa.</summary>
    public IReadOnlyList<VersionAttempt> VersionsAttempted { get; init; } = [];

    /// <summary>Ecoa o identificador de correlação da entrada, ou um gerado pelo motor quando ausente.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Versão de layout de origem usada (ADR-0030); omitida quando o template não tem versões de layout.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceLayout { get; init; }

    /// <summary>Versão de layout de destino produzida (declarada pelo autor na variante usada); omitida se não houver.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetLayout { get; init; }

    /// <summary>
    /// Como a versão de layout foi escolhida (<see cref="LayoutIdentifications"/>): <c>identified</c> (o XML a
    /// declarou), <c>inferred</c> (o XML não a declarou; foi a primeira variante que validou), <c>requested</c>
    /// (<c>?layout=</c>) ou <c>default</c> (entrada JSON ou template sem condições). Omitida sem versões de layout.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LayoutIdentification { get; init; }

    /// <summary>Dados não normativos (ex.: <c>snapshotContentHash</c>, identificadores ecoados).</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
}

/// <summary>Valores de <see cref="GenerationResult.LayoutIdentification"/> (ADR-0030).</summary>
public static class LayoutIdentifications
{
    public const string Identified = "identified";
    public const string Inferred = "inferred";
    public const string Requested = "requested";
    public const string Default = "default";
}
