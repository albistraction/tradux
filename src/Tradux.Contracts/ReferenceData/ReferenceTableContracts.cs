namespace Tradux.Contracts.ReferenceData;

/// <summary>Corpo de gravação de uma tabela de referência (ADR-0027): a primeira coluna é a chave (única).</summary>
public sealed record ReferenceTableBody(IReadOnlyList<string>? Columns, IReadOnlyList<IReadOnlyList<string?>>? Rows);

/// <summary>Uma versão de tabela de referência, sem as linhas.</summary>
public sealed record ReferenceTableInfo(
    string Name,
    int Version,
    string ContentHash,
    IReadOnlyList<string> Columns,
    int RowCount,
    DateTimeOffset CreatedAtUtc,
    string CreatedBy,
    string Source,
    bool Archived);

/// <summary>Versão fixada num snapshot: número e hash de conteúdo da tabela.</summary>
public sealed record ReferenceTablePin(int Version, string ContentHash);

/// <summary>Template cuja versão ativa fixa a tabela; <see cref="UpToDate"/> = fixa a versão vigente.</summary>
public sealed record ReferenceTableDependent(
    string TemplateId, string Operation, int ActiveVersion, int PinnedTableVersion, string PinnedContentHash, bool UpToDate);

/// <summary>Conteúdo completo de uma versão e, para a vigente, os templates que dependem da tabela.</summary>
public sealed record ReferenceTableContent(
    string Name,
    int Version,
    string ContentHash,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    DateTimeOffset CreatedAtUtc,
    string CreatedBy,
    string Source,
    bool Archived)
{
    /// <summary>Templates cuja versão ativa fixa esta tabela (qualquer versão dela); vazio em consulta de versão específica.</summary>
    public IReadOnlyList<ReferenceTableDependent> Dependents { get; init; } = [];

    /// <summary>Quantos dependentes fixam uma versão anterior à vigente (o editor mostra "N templates usam versão anterior").</summary>
    public int OutdatedDependents => Dependents.Count(d => !d.UpToDate);
}

/// <summary>Resultado de gravação/importação: <see cref="Created"/> falso = conteúdo idêntico à versão vigente (nada gravado).</summary>
public sealed record ReferenceTableSaveResult(bool Created, ReferenceTableInfo Table);

/// <summary>Resultado do arquivamento: recusado (<see cref="Archived"/> falso) enquanto algum template ativo usa a tabela.</summary>
public sealed record ReferenceTableArchiveResult(bool Found, bool Archived, IReadOnlyList<ReferenceTableDependent> UsedBy);

/// <summary>Resultado da republicação (ou da simulação) para um template.</summary>
public static class RepublishOutcome
{
    /// <summary>Nova versão ativa publicada, fixando a versão vigente da tabela.</summary>
    public const string Republished = "republished";

    /// <summary>Simulação: os gates passariam.</summary>
    public const string WouldRepublish = "would-republish";

    /// <summary>Gates reprovaram (ou reprovariam): a versão ativa não muda.</summary>
    public const string Failed = "failed";

    /// <summary>Simulação: os gates reprovariam.</summary>
    public const string WouldFail = "would-fail";

    /// <summary>A versão ativa já fixa a versão vigente da tabela.</summary>
    public const string UpToDate = "up-to-date";
}

/// <summary>Um template na republicação: de que versão saiu, o que fixava e o resultado.</summary>
public sealed record TemplateRepublication(
    string TemplateId,
    string Operation,
    string Outcome,
    int ActiveVersion,
    int PinnedTableVersion,
    int? NewVersion,
    IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>Republicação dos templates que fixam uma versão anterior da tabela (pelos gates normais).</summary>
public sealed record ReferenceTableRepublishResult(
    string Name, int Version, string ContentHash, bool DryRun, IReadOnlyList<TemplateRepublication> Templates);
