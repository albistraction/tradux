namespace Tradux.Application.Ports;

/// <summary>
/// Versão imutável de uma tabela de referência da organização (ADR-0027). <see cref="Version"/> é
/// sequencial por (organização, nome), atribuída pelo repositório; <see cref="ContentHash"/> é
/// <see cref="Snapshots.ReferenceTableHashing"/> sobre colunas + linhas.
/// </summary>
public sealed record StoredReferenceTable(
    string OrganizationId,
    string Name,
    int Version,
    string ContentHash,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    DateTimeOffset CreatedAtUtc,
    string CreatedBy,
    string Source);

/// <summary>Resumo de uma versão (sem as linhas).</summary>
public sealed record ReferenceTableVersionSummary(
    string Name,
    int Version,
    string ContentHash,
    IReadOnlyList<string> Columns,
    int RowCount,
    DateTimeOffset CreatedAtUtc,
    string CreatedBy,
    string Source,
    bool Archived);

/// <summary>Resultado da gravação: a versão vigente e se ela foi criada agora (falso = conteúdo idêntico à última).</summary>
public sealed record ReferenceTableWrite(StoredReferenceTable Table, bool Created);

/// <summary>
/// Porta das tabelas de referência (ADR-0027): append-only — nenhuma operação altera o conteúdo
/// de uma versão gravada. Toda operação recebe a organização e filtra por ela (isolamento
/// multiempresa). Implementada por <c>Tradux.Infrastructure.MongoDb</c>. Nunca é lida no caminho
/// de geração: o snapshot carrega as tabelas que fixou.
/// </summary>
public interface IReferenceTableStore
{
    /// <summary>Última versão, ou nulo se a tabela não existe ou está arquivada.</summary>
    Task<StoredReferenceTable?> GetLatestAsync(string organizationId, string name, CancellationToken cancellationToken = default);

    /// <summary>Versão exata (inclusive de tabela arquivada: é o que snapshots antigos fixaram).</summary>
    Task<StoredReferenceTable?> GetVersionAsync(string organizationId, string name, int version, CancellationToken cancellationToken = default);

    /// <summary>Última versão de cada tabela não arquivada da organização, por nome.</summary>
    Task<IReadOnlyList<ReferenceTableVersionSummary>> ListAsync(string organizationId, CancellationToken cancellationToken = default);

    /// <summary>Histórico da tabela, da versão mais recente para a mais antiga (vazio se nunca existiu).</summary>
    Task<IReadOnlyList<ReferenceTableVersionSummary>> ListVersionsAsync(string organizationId, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Grava a próxima versão (a versão informada em <paramref name="table"/> é ignorada). Se a
    /// última versão não arquivada tem o mesmo <see cref="StoredReferenceTable.ContentHash"/>,
    /// devolve ela sem gravar (<see cref="ReferenceTableWrite.Created"/> falso).
    /// </summary>
    Task<ReferenceTableWrite> AddVersionAsync(StoredReferenceTable table, CancellationToken cancellationToken = default);

    /// <summary>Arquiva a tabela (todas as versões ficam legíveis por número, a tabela some da lista). Falso se não existia ativa.</summary>
    Task<bool> ArchiveAsync(string organizationId, string name, CancellationToken cancellationToken = default);
}

/// <summary>Versão ativa de um template e as tabelas de referência que ela fixa (nome → versão/hash).</summary>
public sealed record TemplateTablePins(TemplateKey Key, int ActiveVersion, IReadOnlyDictionary<string, Contracts.ReferenceData.ReferenceTablePin> Pins);

/// <summary>
/// Quais versões ativas fixam quais tabelas de referência (ADR-0027) — só metadados, sem o
/// conteúdo dos snapshots. Usado para dependentes, arquivamento e republicação; nunca na geração.
/// Implementado pelo repositório de snapshots.
/// </summary>
public interface IReferenceTableUsage
{
    /// <summary>Versões ativas da organização que fixam ao menos uma tabela de referência.</summary>
    Task<IReadOnlyList<TemplateTablePins>> ListActivePinsAsync(string organizationId, CancellationToken cancellationToken = default);
}
