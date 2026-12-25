namespace Tradux.Domain.ReferenceData;

/// <summary>
/// Tabela de referência (ADR-0027): dados estáticos que as regras consultam — listas de
/// códigos, tabelas DE-PARA com várias colunas, cadastros mantidos por sistemas externos.
/// A primeira coluna é a chave (única); as demais são atributos lidos por nome. Dado puro:
/// o motor monta os índices na compilação, nunca consulta banco durante a geração.
/// </summary>
public sealed record ReferenceTable
{
    public ReferenceTable(string name, IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Tabela de referência sem nome.", nameof(name));
        }

        if (columns.Count < 1)
        {
            throw new ArgumentException($"Tabela '{name}' precisa de ao menos uma coluna (a chave).", nameof(columns));
        }

        var duplicateColumn = columns.GroupBy(c => c, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicateColumn is not null || columns.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException($"Tabela '{name}': colunas vazias ou repetidas ({duplicateColumn?.Key}).", nameof(columns));
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Count != columns.Count)
            {
                throw new ArgumentException(
                    $"Tabela '{name}', linha {i + 1}: {row.Count} valor(es) para {columns.Count} coluna(s).", nameof(rows));
            }

            if (row[0] is not { } key || !keys.Add(key))
            {
                throw new ArgumentException($"Tabela '{name}', linha {i + 1}: chave vazia ou repetida ('{row[0]}').", nameof(rows));
            }
        }

        Name = name;
        Columns = columns;
        Rows = rows;
    }

    public string Name { get; }

    /// <summary>Nomes das colunas; a primeira é a chave.</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>Linhas, cada uma com um valor por coluna (o primeiro é a chave, nunca nulo).</summary>
    public IReadOnlyList<IReadOnlyList<string?>> Rows { get; }

    public string KeyColumn => Columns[0];

    /// <summary>Índice da coluna pelo nome, ou -1.</summary>
    public int ColumnIndex(string column)
    {
        for (var i = 0; i < Columns.Count; i++)
        {
            if (string.Equals(Columns[i], column, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
