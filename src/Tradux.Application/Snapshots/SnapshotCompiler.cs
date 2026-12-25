using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tradux.Engine.Compilation;
using Tradux.Engine.Operators;
using Tradux.Xsd;

namespace Tradux.Application.Snapshots;

/// <summary>
/// Transforma o conteúdo autocontido de um snapshot em template executável:
/// importa os XSDs em memória (<see cref="XsdSchemaImporter.ImportInMemory"/>,
/// com as mesmas proteções do pacote ZIP) e compila o mapeamento
/// (<see cref="TemplateCompiler"/>, ADR-0001). Usado na publicação (para
/// validar antes de gravar) e no cache-miss (para reconstruir a entrada).
/// </summary>
public sealed class SnapshotCompiler
{
    private readonly RuleOperatorCatalog _operatorCatalog;
    private readonly XsdImportSecurityOptions _importOptions;

    public SnapshotCompiler(RuleOperatorCatalog? operatorCatalog = null, XsdImportSecurityOptions? importOptions = null)
    {
        _operatorCatalog = operatorCatalog ?? RuleOperatorCatalog.CreateDefault();
        _importOptions = importOptions ?? XsdImportSecurityOptions.Default;
    }

    public CompiledSnapshot Compile(TemplateSnapshot snapshot)
    {
        var content = snapshot.Content;
        if (LayoutRules.Problems(content) is { Count: > 0 } problems)
        {
            throw new SnapshotCompilationException($"Versões de layout inválidas: {string.Join("; ", problems)}.");
        }

        var layouts = content.LayoutVariants()
            .Select(variant => new CompiledLayout(variant.Layout, CompileContent(variant).Template, CompileSource(variant)))
            .ToList();
        return new CompiledSnapshot(snapshot.Key, snapshot.Version, snapshot.ContentHash, layouts[0].Template)
        {
            Source = layouts[0].Source,
            Layouts = layouts,
            LayoutIdentifier = content.Layout is null ? null : Engine.Layouts.LayoutIdentifier.Create(layouts.Select(l => l.Layout!).ToList()),
            RequireLayoutIdentification = content.RequireLayoutIdentification,
        };
    }

    /// <summary>Importa e compila o conteúdo; devolve também o hash do conjunto XSD (entrada de <see cref="ComputeContentHash"/>).</summary>
    public (string XsdContentHash, CompiledTemplate Template) CompileContent(SnapshotContent content)
    {
        ImportedXsd xsd;
        try
        {
            xsd = XsdSchemaImporter.ImportInMemory(content.SchemaFiles, content.SchemaEntryPoint, content.RootElementName, _importOptions);
        }
        catch (Exception ex) when (XsdSchemaImporter.IsImportFailure(ex))
        {
            throw new SnapshotCompilationException($"Falha ao importar o XSD de destino do snapshot: {ex.Message}", ex);
        }

        try
        {
            return (xsd.ContentHash, TemplateCompiler.Compile(content.Mapping, xsd, _operatorCatalog, content.LookupTables, ReferenceTables(content)));
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            throw new SnapshotCompilationException($"Falha ao compilar o mapeamento do snapshot: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Tabelas de referência fixadas no conteúdo, na forma do domínio. O hash fixado precisa
    /// bater com as linhas (pacote editado à mão não passa com metadado desatualizado).
    /// </summary>
    /// <exception cref="ArgumentException">Tabela inválida ou com hash que não confere.</exception>
    private static Dictionary<string, Domain.ReferenceData.ReferenceTable>? ReferenceTables(SnapshotContent content)
    {
        if (content.ReferenceTables is not { Count: > 0 } pinned)
        {
            return null;
        }

        var tables = new Dictionary<string, Domain.ReferenceData.ReferenceTable>(StringComparer.Ordinal);
        foreach (var (name, table) in pinned)
        {
            if (table?.Columns is null || table.Rows is null || table.Rows.Any(r => r is null))
            {
                throw new ArgumentException($"Tabela de referência '{name}' fixada no snapshot está malformada.");
            }

            if (ReferenceTableHashing.Compute(table.Columns, table.Rows) != table.ContentHash)
            {
                throw new ArgumentException($"Tabela de referência '{name}' fixada no snapshot não confere com o próprio hash de conteúdo.");
            }

            tables[name] = table.ToTable(name);
        }

        return tables;
    }

    /// <summary>
    /// Nomes das tabelas de referência que o mapeamento usa: argumentos literais declarados como
    /// <see cref="RuleArgumentKind.LookupTable"/> nos metadados do catálogo (extensível — operador
    /// novo com parâmetro de tabela entra sem mudar aqui), menos as tabelas DE-PARA do próprio
    /// template, que têm precedência na compilação.
    /// </summary>
    public IReadOnlySet<string> ReferencedTableNames(
        Domain.Mapping.MappingTemplate? mapping, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? lookupTables)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (mapping is null)
        {
            return names;
        }

        var tableParameters = _operatorCatalog.Describe().ToDictionary(
            o => o.Definition.Name,
            o => o.Metadata.Parameters.Select((p, i) => (p, i)).Where(x => x.p.Kind == RuleArgumentKind.LookupTable).Select(x => x.i).ToArray(),
            StringComparer.Ordinal);

        // Operador com coluna nomeada (lookupColumn) só lê tabela de referência: o DE-PARA do template com o mesmo nome não a substitui.
        var referenceOnly = _operatorCatalog.Describe()
            .Where(o => o.Metadata.Parameters.Any(p => p.Kind == RuleArgumentKind.TableColumn))
            .Select(o => o.Definition.Name)
            .ToHashSet(StringComparer.Ordinal);

        void Visit(Domain.Mapping.RuleNode? node, int depth)
        {
            if (node is not Domain.Mapping.OperatorNode op || depth > 256 || op.Arguments is null)
            {
                return;
            }

            if (op.OperatorName is { } opName && tableParameters.TryGetValue(opName, out var indexes))
            {
                foreach (var index in indexes)
                {
                    if (index < op.Arguments.Count && op.Arguments[index] is Domain.Mapping.LiteralNode { Value: string { Length: > 0 } name }
                        && (referenceOnly.Contains(opName) || lookupTables?.ContainsKey(name) != true))
                    {
                        names.Add(name);
                    }
                }
            }

            foreach (var argument in op.Arguments)
            {
                Visit(argument, depth + 1);
            }
        }

        void Walk(Domain.Mapping.MappingTemplate? template, int depth)
        {
            if (template is null || depth > 64)
            {
                return;
            }

            foreach (var field in template.Fields ?? [])
            {
                Visit(field?.Value, 0);
                Visit(field?.Condition, 0);
            }

            foreach (var complex in template.Complex ?? [])
            {
                Walk(complex?.Content, depth + 1);
            }

            foreach (var collection in template.Collections ?? [])
            {
                Visit(collection?.Filter, 0);
                Visit(collection?.OrderByKey, 0);
                Walk(collection?.ItemContent, depth + 1);
                Walk(collection?.WhenEmpty, depth + 1);
            }
        }

        Walk(mapping, 0);
        return names;
    }

    /// <summary>Importa o XSD de origem (mesmas proteções da importação de XSD); nulo se o conteúdo não tem.</summary>
    /// <exception cref="SnapshotCompilationException">XSD de origem inválido.</exception>
    public SourceSchema? CompileSource(SnapshotContent content)
    {
        if (content.SourceSchema is not { } source)
        {
            return null;
        }

        try
        {
            return XsdSchemaImporter.ImportSourceInMemory(source.Files, source.EntryPoint, source.RootElementName, _importOptions)
                .WithExtensions(source.Extensions);
        }
        catch (Exception ex) when (XsdSchemaImporter.IsImportFailure(ex))
        {
            throw new SnapshotCompilationException($"Falha ao importar o XSD de origem do snapshot: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Hash de conteúdo do snapshot (ADR-0003): SHA-256 sobre o hash do
    /// conjunto XSD, o mapeamento serializado e as tabelas de lookup com
    /// chaves ordenadas (+ XSD de origem, só quando presente — ADR-0015;
    /// + tabelas de referência fixadas, só quando houver — ADR-0027).
    /// Mesmo conteúdo → mesmo hash, sempre.
    /// </summary>
    public static string ComputeContentHash(string xsdContentHash, SnapshotContent content)
    {
        var mappingJson = JsonSerializer.Serialize(content.Mapping, SnapshotJson.Options);
        var sortedLookups = content.LookupTables
            .OrderBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => new KeyValuePair<string, KeyValuePair<string, string>[]>(
                t.Key, t.Value.OrderBy(e => e.Key, StringComparer.Ordinal).ToArray()))
            .ToArray();
        var lookupsJson = JsonSerializer.Serialize(sortedLookups, SnapshotJson.Options);

        var canonical = string.Join('\n', xsdContentHash, content.RootElementName ?? string.Empty, mappingJson, lookupsJson);
        if (content.SourceSchema is { } source)
        {
            canonical += "\nsource:" + source.Hash(); // só com origem: hashes anteriores à Fase 12 não mudam
        }

        if (content.ReferenceTables is { Count: > 0 } tables)
        {
            // Só com tabelas de referência (ADR-0027): hashes anteriores não mudam. O hash de cada
            // tabela é recalculado das linhas — nunca confia no metadado fixado. A versão fica de
            // fora: o mesmo conteúdo republicado sob outra versão da tabela é o mesmo snapshot.
            var pinned = tables
                .OrderBy(t => t.Key, StringComparer.Ordinal)
                .Select(t => new[] { t.Key, ReferenceTableHashing.Compute(t.Value.Columns, t.Value.Rows) })
                .ToArray();
            canonical += "\nrefs:" + JsonSerializer.Serialize(pinned, SnapshotJson.Options);
        }

        if (content.Layout is { } layout)
        {
            // Só com versão de layout (ADR-0030): hashes anteriores não mudam. As variantes
            // alternativas entram pelo hash de cada uma (ver PublicationCandidate.SnapshotHash).
            canonical += "\nlayout:" + JsonSerializer.Serialize(layout, SnapshotJson.Options);
        }

        if (content.RequireLayoutIdentification)
        {
            canonical += "\nlayout-required";
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
