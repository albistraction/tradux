using Tradux.Domain.ReferenceData;

namespace Tradux.Engine.Operators;

/// <summary>Tabela de referência indexada pela chave (primeira coluna) para consulta em O(1) na geração.</summary>
public sealed class ReferenceTableIndex
{
    private readonly Dictionary<string, IReadOnlyList<string?>> _rows;

    internal ReferenceTableIndex(ReferenceTable table)
    {
        Table = table;
        _rows = table.Rows.ToDictionary(r => r[0]!, r => r, StringComparer.Ordinal);
    }

    public ReferenceTable Table { get; }

    public bool ContainsKey(string key) => _rows.ContainsKey(key);

    public bool TryGetRow(string key, out IReadOnlyList<string?> row) => _rows.TryGetValue(key, out row!);
}
