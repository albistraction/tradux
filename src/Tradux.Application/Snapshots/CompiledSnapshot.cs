using Tradux.Engine.Compilation;

namespace Tradux.Application.Snapshots;

/// <summary>
/// Entrada imutável do cache (ADR-0005): identifica a versão exata e carrega
/// o template já compilado (ADR-0001). Trocar a versão ativa troca a
/// referência inteira, nunca edita uma entrada em uso.
/// </summary>
public sealed record CompiledSnapshot(TemplateKey Key, int Version, string ContentHash, CompiledTemplate Template)
{
    /// <summary>XSD de origem compilado (ADR-0015); nulo = template sem entrada XML.</summary>
    public Xsd.SourceSchema? Source { get; init; }

    /// <summary>
    /// Versões de layout na ordem de fallback (ADR-0030); a primeira é a principal
    /// (<see cref="Template"/>/<see cref="Source"/>). Template sem versões de layout: uma só, sem rótulo.
    /// </summary>
    public IReadOnlyList<CompiledLayout> Layouts { get => field ?? [new CompiledLayout(null, Template, Source)]; init; }

    /// <summary>Identificador compilado das condições; nulo = template sem condições de layout.</summary>
    public Engine.Layouts.LayoutIdentifier? LayoutIdentifier { get; init; }

    /// <summary>XML sem versão identificável é reprovado em vez de tentar as variantes (ADR-0030).</summary>
    public bool RequireLayoutIdentification { get; init; }
}

/// <summary>Uma versão de layout compilada: identidade (nula sem versões de layout), DE-PARA e XSD de origem.</summary>
public sealed record CompiledLayout(Domain.Layouts.LayoutDefinition? Layout, CompiledTemplate Template, Xsd.SourceSchema? Source);
