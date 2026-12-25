using Tradux.Contracts.Design;
using Tradux.Domain.Mapping;

namespace Tradux.Application.Snapshots;

/// <summary>
/// Conteúdo autocontido de um snapshot (ADR-0004): tudo o que é preciso para
/// recompilá-lo a partir de uma única leitura — os próprios arquivos XSD de
/// destino (nome relativo → bytes), o mapeamento já resolvido e as tabelas
/// de lookup. Nenhuma referência a outra coleção é seguida no cache-miss.
/// </summary>
public sealed record SnapshotContent
{
    public required IReadOnlyDictionary<string, byte[]> SchemaFiles { get; init; }
    public required string SchemaEntryPoint { get; init; }
    public string? RootElementName { get; init; }
    public required MappingTemplate Mapping { get; init; }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LookupTables { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>();

    /// <summary>
    /// XSD de origem (ADR-0015): com ele o template aceita XML de entrada nesse
    /// formato, validado antes do mapeamento. Nulo = entrada só por JSON.
    /// Faz parte do hash do snapshot (só quando presente — hashes antigos não mudam).
    /// </summary>
    public SourceSchemaContent? SourceSchema { get; init; }

    /// <summary>
    /// Tabelas de referência da organização usadas pelo mapeamento, fixadas na versão vigente
    /// quando o snapshot foi publicado (ADR-0027). Faz parte do hash só quando houver alguma —
    /// hashes de conteúdos sem tabelas de referência não mudam.
    /// </summary>
    public IReadOnlyDictionary<string, PinnedReferenceTable> ReferenceTables { get; init; } =
        new Dictionary<string, PinnedReferenceTable>(StringComparer.Ordinal);

    /// <summary>
    /// Versão de layout desta variante (ADR-0030): rótulos de origem/destino e as condições que a
    /// identificam no XML de entrada. Nulo = template sem versões de layout (comportamento anterior).
    /// Faz parte do hash só quando presente.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Domain.Layouts.LayoutDefinition? Layout { get; init; }

    /// <summary>
    /// Outras versões de layout do mesmo template (ADR-0030), na ordem de fallback depois desta
    /// (a principal, a preferida). Cada uma é um conteúdo completo — XSD de origem, DE-PARA, XSD de
    /// destino — com o próprio <see cref="Layout"/> e sem variantes próprias. Nulo/vazio = só esta.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SnapshotContent>? AlternateLayouts { get; init; }

    /// <summary>
    /// Exigir identificação (ADR-0030): XML sem versão de layout identificável é reprovado em vez de
    /// tentar as variantes na ordem. Só faz sentido com <see cref="Layout"/>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireLayoutIdentification { get; init; }

    /// <summary>Esta variante na forma do editor (ADR-0030); só para alternativas, que sempre têm <see cref="Layout"/>.</summary>
    public LayoutVariantUpload ToLayoutUpload() => new(
        SchemaUploads.Encode(SchemaFiles, SchemaEntryPoint, RootElementName),
        Mapping,
        Layout ?? throw new InvalidOperationException("Versão de layout sem identidade."),
        SourceSchema is { } source ? SchemaUploads.Encode(source.Files, source.EntryPoint, source.RootElementName) : null,
        LookupTables);

    /// <summary>As variantes na ordem de fallback: esta (sem as alternativas) e depois as alternativas.</summary>
    public IReadOnlyList<SnapshotContent> LayoutVariants() =>
        AlternateLayouts is { Count: > 0 } alternates
            ? [this with { AlternateLayouts = null, RequireLayoutIdentification = false }, .. alternates]
            : [this];

    /// <summary>Conteúdo a partir do que o editor envia (XSDs em Base64).</summary>
    /// <exception cref="ArgumentException">Sem arquivo, sem ponto de entrada ou Base64 inválido.</exception>
    public static SnapshotContent FromUpload(
        SchemaUpload schema,
        MappingTemplate mapping,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? lookupTables = null,
        SchemaUpload? sourceSchema = null,
        Domain.Layouts.LayoutDefinition? layout = null,
        IReadOnlyList<LayoutVariantUpload>? alternateLayouts = null,
        bool requireLayoutIdentification = false) => new()
    {
        Layout = layout,
        AlternateLayouts = alternateLayouts is { Count: > 0 }
            ? alternateLayouts.Select((a, i) => a is null || a.Schema is null || a.Mapping is null || a.Layout is null
                ? throw new ArgumentException($"Versão de layout alternativa {i + 1}: informe 'schema', 'mapping' e 'layout'.")
                : FromUpload(a.Schema, a.Mapping, a.LookupTables, a.SourceSchema, a.Layout)).ToList()
            : null,
        RequireLayoutIdentification = requireLayoutIdentification,
        SchemaFiles = SchemaUploads.Decode(schema),
        SchemaEntryPoint = schema.EntryPoint,
        RootElementName = schema.RootElementName,
        Mapping = mapping,
        LookupTables = lookupTables ?? new Dictionary<string, IReadOnlyDictionary<string, string>>(),
        SourceSchema = sourceSchema is null ? null : new SourceSchemaContent(SchemaUploads.Decode(sourceSchema), sourceSchema.EntryPoint, sourceSchema.RootElementName),
    };
}

/// <summary>Arquivos do XSD de origem (nome relativo → bytes), ponto de entrada e elemento raiz opcional.</summary>
public sealed record SourceSchemaContent(IReadOnlyDictionary<string, byte[]> Files, string EntryPoint, string? RootElementName = null)
{
    /// <summary>Extensões de origem de snapshots antigos (ADR-0016): o motor ainda as lê, nada novo as grava.</summary>
    public IReadOnlyList<Domain.SourceContracts.SourceExtension> Extensions { get; init; } = [];

    /// <summary>
    /// Hash estável do conjunto (arquivos, ponto de entrada, raiz) e, só quando houver, das
    /// extensões na forma canônica — conteúdos sem extensões mantêm o hash anterior à Fase 13.
    /// </summary>
    public string Hash() => SchemaFilesHash.Of(Files, EntryPoint, RootElementName,
        Extensions.Count > 0 ? "|ext:" + System.Text.Json.JsonSerializer.Serialize(Xsd.SourceExtensionMerger.Normalize(Extensions), SnapshotJson.Options) : "");
}
