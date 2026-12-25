using Tradux.Application.Ports;
using Tradux.Application.Snapshots;
using Tradux.Domain.Mapping;

namespace Tradux.Application.ReferenceData;

/// <summary>
/// Fixação das tabelas de referência num conteúdo (ADR-0027): no teste de rascunho e em toda
/// publicação que monta conteúdo novo (cadastro, camadas, republicação), cada tabela de
/// referência que o mapeamento usa é lida na versão vigente da organização e embutida no
/// conteúdo. Daí em diante o snapshot é autocontido — geração e cache-miss nunca leem a
/// coleção de tabelas. Tabela que não existe na organização fica de fora e a compilação
/// reprova com a mensagem do motor ("tabela não existe").
/// </summary>
internal static class ReferenceTablePinning
{
    /// <summary>Conteúdo com as tabelas usadas fixadas na versão vigente; sem repositório, o conteúdo volta como está.</summary>
    public static async Task<SnapshotContent> PinLatestAsync(
        IReferenceTableStore? store, SnapshotCompiler compiler, string organizationId, SnapshotContent content, CancellationToken cancellationToken)
    {
        if (store is null)
        {
            return content;
        }

        List<SnapshotContent>? alternates = null;
        if (content.AlternateLayouts is { Count: > 0 } variants)
        {
            // Cada versão de layout (ADR-0030) fixa as tabelas que o próprio DE-PARA usa.
            alternates = [];
            foreach (var variant in variants)
            {
                alternates.Add(await PinLatestAsync(store, compiler, organizationId, variant, cancellationToken).ConfigureAwait(false));
            }
        }

        return content with
        {
            ReferenceTables = await PinAsync(store, compiler, organizationId, content.Mapping, content.LookupTables, cancellationToken).ConfigureAwait(false),
            AlternateLayouts = alternates ?? content.AlternateLayouts,
        };
    }

    public static async Task<IReadOnlyDictionary<string, PinnedReferenceTable>> PinAsync(
        IReferenceTableStore? store,
        SnapshotCompiler compiler,
        string organizationId,
        MappingTemplate? mapping,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? lookupTables,
        CancellationToken cancellationToken)
    {
        var pinned = new Dictionary<string, PinnedReferenceTable>(StringComparer.Ordinal);
        if (store is null)
        {
            return pinned;
        }

        foreach (var name in compiler.ReferencedTableNames(mapping, lookupTables))
        {
            if (await store.GetLatestAsync(organizationId, name, cancellationToken).ConfigureAwait(false) is { } latest)
            {
                pinned[name] = Pin(latest);
            }
        }

        return pinned;
    }

    public static PinnedReferenceTable Pin(StoredReferenceTable table) => new(table.Version, table.ContentHash, table.Columns, table.Rows);
}
