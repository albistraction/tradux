using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tradux.Domain.ReferenceData;

namespace Tradux.Application.Snapshots;

/// <summary>
/// Tabela de referência da organização fixada no snapshot (ADR-0027): a versão e o hash
/// que estavam vigentes na publicação, com o conteúdo inteiro — o snapshot continua
/// autocontido (cache-miss recompila sem ler a coleção de tabelas). O nome é a chave do
/// dicionário <see cref="SnapshotContent.ReferenceTables"/>.
/// </summary>
public sealed record PinnedReferenceTable(
    int Version,
    string ContentHash,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows)
{
    /// <summary>Tabela de domínio (valida colunas, chaves e número de valores por linha).</summary>
    /// <exception cref="ArgumentException">Conteúdo inválido.</exception>
    public ReferenceTable ToTable(string name) => new(name, Columns, Rows);
}

/// <summary>Hash de conteúdo de uma tabela de referência: SHA-256 de colunas + linhas em JSON canônico.</summary>
public static class ReferenceTableHashing
{
    public static string Compute(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        // Forma fixa ([colunas, linhas]), sem nomes de propriedade: renomear o DTO não muda o hash.
        var json = JsonSerializer.Serialize(new object[] { columns, rows }, SnapshotJson.Options);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }
}
