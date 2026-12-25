using Tradux.Application.Snapshots;

namespace Tradux.Application.Quality;

/// <summary>
/// Tabelas que a suíte estrutural consulta para gerar chaves válidas (ADR-0027): as DE-PARA do
/// template e as de referência fixadas no conteúdo, no mesmo formato chave → valor (valor = 2ª
/// coluna, ou a própria chave em tabela só com a coluna-chave). A suíte só usa as chaves; com o
/// mesmo nome, a DE-PARA do template prevalece, como na compilação.
/// </summary>
public static class QualityTables
{
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Keys(SnapshotContent content)
    {
        if (content.ReferenceTables is not { Count: > 0 } references)
        {
            return content.LookupTables;
        }

        var tables = new Dictionary<string, IReadOnlyDictionary<string, string>>(content.LookupTables, StringComparer.Ordinal);
        foreach (var (name, table) in references)
        {
            if (tables.ContainsKey(name) || table?.Rows is null)
            {
                continue;
            }

            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in table.Rows)
            {
                if (row is { Count: > 0 } && row[0] is { } key)
                {
                    keys.TryAdd(key, row.Count > 1 ? row[1] ?? key : key);
                }
            }

            tables[name] = keys;
        }

        return tables;
    }
}
