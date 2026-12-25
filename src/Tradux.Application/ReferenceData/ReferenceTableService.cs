using System.Globalization;
using System.Text.Json;
using Tradux.Application.Layers;
using Tradux.Application.Ports;
using Tradux.Application.Publishing;
using Tradux.Application.Snapshots;
using Tradux.Contracts;
using Tradux.Contracts.ReferenceData;
using Tradux.Domain.ReferenceData;

namespace Tradux.Application.ReferenceData;

/// <summary>
/// Tabelas de referência da organização (ADR-0027): dados estáticos (listas de códigos, cadastros
/// de vários atributos) mantidos como tabelas versionadas — gravadas pela API, importadas de CSV/
/// JSON ou alimentadas por sistemas externos — em vez de conversores C# escritos à mão.
/// Cada gravação é uma versão imutável (conteúdo idêntico não gera versão nova). Templates fixam
/// a versão vigente na publicação; trocar a tabela não muda nenhum template até a republicação,
/// que passa pelos gates normais (<see cref="RepublishAsync"/>). Toda escrita é auditada.
/// </summary>
public sealed class ReferenceTableService
{
    public const string SourceApi = "api";
    public const string SourceCsv = "csv";
    public const string SourceJson = "json";

    private readonly IReferenceTableStore _store;
    private readonly IReferenceTableUsage _usage;
    private readonly ITemplateSnapshotRepository _snapshots;
    private readonly ContentPublicationService _content;
    private readonly LayeredTemplateService _layered;
    private readonly AuditTrail _audit;
    private readonly ReferenceTableLimits _limits;
    private readonly TimeProvider _time;

    public ReferenceTableService(
        IReferenceTableStore store,
        IReferenceTableUsage usage,
        ITemplateSnapshotRepository snapshots,
        ContentPublicationService content,
        LayeredTemplateService layered,
        IAuditSink audit,
        ReferenceTableLimits? limits = null,
        TimeProvider? time = null)
    {
        _store = store;
        _usage = usage;
        _snapshots = snapshots;
        _content = content;
        _layered = layered;
        _time = time ?? TimeProvider.System;
        _audit = new AuditTrail(audit, _time);
        _limits = (limits ?? ReferenceTableLimits.Default).Validated();
    }

    public ReferenceTableLimits Limits => _limits;

    /// <summary>Nome usável na URL e como literal nas regras: letras, dígitos, '.', '-' ou '_', começando por letra ou dígito, até 100.</summary>
    public static bool IsValidName(string? name) =>
        name is { Length: >= 1 and <= 100 } && char.IsAsciiLetterOrDigit(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    public async Task<IReadOnlyList<ReferenceTableInfo>> ListAsync(string organizationId, CancellationToken cancellationToken = default) =>
        (await _store.ListAsync(organizationId, cancellationToken).ConfigureAwait(false)).Select(Info).ToList();

    /// <summary>A versão vigente (com os dependentes) ou a versão informada. Nulo = não existe nesta organização.</summary>
    /// <exception cref="ArgumentException">Nome inválido.</exception>
    public async Task<ReferenceTableContent?> GetAsync(string organizationId, string name, int? version = null, CancellationToken cancellationToken = default)
    {
        RequireName(name);
        if (version is { } v)
        {
            var exact = await _store.GetVersionAsync(organizationId, name, v, cancellationToken).ConfigureAwait(false);
            return exact is null
                ? null
                : Content(exact, archived: await _store.GetLatestAsync(organizationId, name, cancellationToken).ConfigureAwait(false) is null);
        }

        var latest = await _store.GetLatestAsync(organizationId, name, cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return null;
        }

        return Content(latest, archived: false) with { Dependents = await DependentsAsync(organizationId, latest, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>Histórico (mais recente primeiro). Nulo = a tabela nunca existiu nesta organização.</summary>
    /// <exception cref="ArgumentException">Nome inválido.</exception>
    public async Task<IReadOnlyList<ReferenceTableInfo>?> ListVersionsAsync(string organizationId, string name, CancellationToken cancellationToken = default)
    {
        RequireName(name);
        var versions = await _store.ListVersionsAsync(organizationId, name, cancellationToken).ConfigureAwait(false);
        return versions.Count == 0 ? null : versions.Select(Info).ToList();
    }

    /// <summary>Grava a tabela inteira (substitui a vigente por uma versão nova; idêntica = nada gravado).</summary>
    /// <exception cref="ArgumentException">Nome, colunas ou linhas inválidos, ou acima dos limites (a mensagem diz qual).</exception>
    public Task<ReferenceTableSaveResult> SaveAsync(
        string organizationId, string name, ReferenceTableBody? body, string actor, CancellationToken cancellationToken = default) =>
        WriteAsync(organizationId, name, actor, SourceApi, () =>
        {
            if (body?.Columns is null || body.Rows is null)
            {
                throw new ArgumentException("Informe 'columns' (nomes das colunas; a primeira é a chave) e 'rows' (linhas, cada uma uma lista de valores).");
            }

            return new ReferenceTableData(body.Columns, body.Rows);
        }, cancellationToken);

    /// <summary>Importa CSV (<paramref name="format"/> = <c>csv</c>) ou JSON (<c>json</c>) e grava como nova versão.</summary>
    /// <param name="delimiter">Separador do CSV (<c>;</c> ou <c>,</c>); nulo = detecta pelo cabeçalho.</param>
    /// <exception cref="ArgumentException">Formato desconhecido, conteúdo malformado ou acima dos limites.</exception>
    public Task<ReferenceTableSaveResult> ImportAsync(
        string organizationId, string name, byte[] content, string format, char? delimiter, string actor, CancellationToken cancellationToken = default) =>
        WriteAsync(organizationId, name, actor, format, () => format switch
        {
            SourceCsv => ReferenceTableImport.ParseCsv(content, delimiter, _limits),
            SourceJson => ReferenceTableImport.ParseJson(content, _limits),
            _ => throw new ArgumentException("Formato de importação: 'csv' (text/csv) ou 'json' (application/json)."),
        }, cancellationToken);

    private async Task<ReferenceTableSaveResult> WriteAsync(
        string organizationId, string name, string actor, string source, Func<ReferenceTableData> read, CancellationToken cancellationToken)
    {
        RequireName(name);
        ReferenceTable table;
        try
        {
            table = Validate(name, read());
        }
        catch (ArgumentException)
        {
            // Recusa auditada só com o tipo — nem a mensagem (pode citar uma chave) vai para a trilha.
            await _audit.RecordAsync(organizationId, actor, "reference-table.write", Target(name), AuditTrail.Rejected,
                new() { ["source"] = source }, cancellationToken).ConfigureAwait(false);
            throw;
        }

        var write = await _store.AddVersionAsync(new StoredReferenceTable(
            organizationId, name, 0, ReferenceTableHashing.Compute(table.Columns, table.Rows), table.Columns, table.Rows,
            _time.GetUtcNow(), actor, source), cancellationToken).ConfigureAwait(false);

        await _audit.RecordAsync(organizationId, actor, "reference-table.write", Target(name), AuditTrail.Success, new()
        {
            ["source"] = source,
            ["version"] = write.Table.Version.ToString(CultureInfo.InvariantCulture),
            ["hash"] = write.Table.ContentHash,
            ["rows"] = write.Table.Rows.Count.ToString(CultureInfo.InvariantCulture),
            ["created"] = write.Created ? "true" : "false",
        }, cancellationToken).ConfigureAwait(false);
        return new ReferenceTableSaveResult(write.Created, Info(write.Table));
    }

    /// <summary>
    /// Arquiva a tabela — só se nenhuma versão ativa de template a fixa (senão nada muda e
    /// <see cref="ReferenceTableArchiveResult.UsedBy"/> diz quem usa). Versões antigas continuam
    /// legíveis por número e os snapshots que as fixaram continuam autocontidos (rollback funciona).
    /// </summary>
    /// <exception cref="ArgumentException">Nome inválido.</exception>
    public async Task<ReferenceTableArchiveResult> ArchiveAsync(string organizationId, string name, string actor, CancellationToken cancellationToken = default)
    {
        RequireName(name);
        var latest = await _store.GetLatestAsync(organizationId, name, cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return new ReferenceTableArchiveResult(false, false, []);
        }

        var usedBy = await DependentsAsync(organizationId, latest, cancellationToken).ConfigureAwait(false);
        if (usedBy.Count > 0)
        {
            await _audit.RecordAsync(organizationId, actor, "reference-table.archive", Target(name), AuditTrail.Rejected,
                new() { ["usedBy"] = usedBy.Count.ToString(CultureInfo.InvariantCulture) }, cancellationToken).ConfigureAwait(false);
            return new ReferenceTableArchiveResult(true, false, usedBy);
        }

        var archived = await _store.ArchiveAsync(organizationId, name, cancellationToken).ConfigureAwait(false);
        await _audit.RecordAsync(organizationId, actor, "reference-table.archive", Target(name), archived ? AuditTrail.Success : AuditTrail.Rejected,
            new() { ["version"] = latest.Version.ToString(CultureInfo.InvariantCulture) }, cancellationToken).ConfigureAwait(false);
        return new ReferenceTableArchiveResult(archived, archived, []);
    }

    /// <summary>
    /// Republica, pelos gates normais de publicação, cada template da organização cuja versão ativa
    /// fixa uma versão anterior da tabela (a republicação fixa a vigente de TODAS as tabelas que o
    /// template usa). Gate reprovado nunca troca a versão ativa. Com <paramref name="dryRun"/>,
    /// só avalia (gates completos, nada gravado). Nulo = a tabela não existe.
    /// </summary>
    /// <exception cref="ArgumentException">Nome inválido.</exception>
    public async Task<ReferenceTableRepublishResult?> RepublishAsync(
        string organizationId, string name, string actor, bool dryRun = false, CancellationToken cancellationToken = default)
    {
        RequireName(name);
        var latest = await _store.GetLatestAsync(organizationId, name, cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return null;
        }

        var outcomes = new List<TemplateRepublication>();
        foreach (var dependent in await PinsAsync(organizationId, name, cancellationToken).ConfigureAwait(false))
        {
            var (key, activeVersion, pin) = dependent;
            if (pin.ContentHash == latest.ContentHash)
            {
                outcomes.Add(new TemplateRepublication(key.TemplateId, key.Operation, RepublishOutcome.UpToDate, activeVersion, pin.Version, null, []));
                continue;
            }

            outcomes.Add(await RepublishOneAsync(key, activeVersion, pin, actor, dryRun, cancellationToken).ConfigureAwait(false));
        }

        if (!dryRun)
        {
            await _audit.RecordAsync(organizationId, actor, "reference-table.republish", Target(name), AuditTrail.Success, new()
            {
                ["version"] = latest.Version.ToString(CultureInfo.InvariantCulture),
                ["republished"] = Count(outcomes, RepublishOutcome.Republished),
                ["failed"] = Count(outcomes, RepublishOutcome.Failed),
                ["upToDate"] = Count(outcomes, RepublishOutcome.UpToDate),
            }, cancellationToken).ConfigureAwait(false);
        }

        return new ReferenceTableRepublishResult(name, latest.Version, latest.ContentHash, dryRun, outcomes);
    }

    private async Task<TemplateRepublication> RepublishOneAsync(
        TemplateKey key, int activeVersion, ReferenceTablePin pin, string actor, bool dryRun, CancellationToken cancellationToken)
    {
        TemplateRepublication Outcome(string outcome, int? newVersion, IReadOnlyList<Diagnostic> diagnostics) =>
            new(key.TemplateId, key.Operation, outcome, activeVersion, pin.Version, newVersion, diagnostics);

        var active = await _snapshots.GetActiveAsync(key, cancellationToken).ConfigureAwait(false);
        if (active is null || active.Version != activeVersion)
        {
            return Outcome(dryRun ? RepublishOutcome.WouldFail : RepublishOutcome.Failed, null,
                [Diagnostic.Critical(PublicationResult.ConcurrentChangeCode, $"A versão ativa de '{key}' mudou durante a republicação; tente de novo.")]);
        }

        var layeredTop = active.Manifest is { Layers.Count: > 0 } manifest ? manifest.Layers[^1].Ref : null;
        if (dryRun)
        {
            var failures = layeredTop is not null
                ? await _layered.EvaluatePublicationAsync(key, layeredTop, cancellationToken).ConfigureAwait(false)
                : await _content.EvaluateAsync(key, active.Content, active.Scenarios, cancellationToken).ConfigureAwait(false);
            return Outcome(failures.Count == 0 ? RepublishOutcome.WouldRepublish : RepublishOutcome.WouldFail, null, failures);
        }

        // Mesmo caminho de uma publicação: re-resolve (camadas) ou reaproveita o conteúdo ativo,
        // fixa as tabelas vigentes, roda os gates e grava condicionado à versão ativa lida.
        var result = layeredTop is not null
            ? await _layered.PublishAsync(key, layeredTop, actor, cancellationToken, expectedActiveVersion: activeVersion).ConfigureAwait(false)
            : await _content.PublishAsync(key, active.Content, active.Scenarios, actor, cancellationToken, expectedActiveVersion: activeVersion).ConfigureAwait(false);
        return result.Success
            ? Outcome(result.SnapshotVersion == activeVersion ? RepublishOutcome.UpToDate : RepublishOutcome.Republished,
                result.SnapshotVersion == activeVersion ? null : result.SnapshotVersion, [])
            : Outcome(RepublishOutcome.Failed, null, result.Diagnostics);
    }

    private static string Count(List<TemplateRepublication> outcomes, string outcome) =>
        outcomes.Count(o => o.Outcome == outcome).ToString(CultureInfo.InvariantCulture);

    private async Task<IReadOnlyList<ReferenceTableDependent>> DependentsAsync(string organizationId, StoredReferenceTable latest, CancellationToken cancellationToken) =>
        (await PinsAsync(organizationId, latest.Name, cancellationToken).ConfigureAwait(false))
            .Select(p => new ReferenceTableDependent(p.Key.TemplateId, p.Key.Operation, p.ActiveVersion, p.Pin.Version, p.Pin.ContentHash, p.Pin.ContentHash == latest.ContentHash))
            .ToList();

    private async Task<List<(TemplateKey Key, int ActiveVersion, ReferenceTablePin Pin)>> PinsAsync(string organizationId, string name, CancellationToken cancellationToken) =>
        (await _usage.ListActivePinsAsync(organizationId, cancellationToken).ConfigureAwait(false))
            .Where(t => t.Key.OrganizationId == organizationId && t.Pins.ContainsKey(name))
            .Select(t => (t.Key, t.ActiveVersion, t.Pins[name]))
            .OrderBy(t => t.Key.TemplateId, StringComparer.Ordinal)
            .ThenBy(t => t.Key.Operation, StringComparer.Ordinal)
            .ToList();

    /// <exception cref="ArgumentException">Fora dos limites ou inválida pelo domínio.</exception>
    private ReferenceTable Validate(string name, ReferenceTableData data)
    {
        if (data.Columns.Count > _limits.MaxColumns)
        {
            throw new ArgumentException($"Tabela com {data.Columns.Count} colunas (limite {_limits.MaxColumns}).");
        }

        if (data.Rows.Count > _limits.MaxRows)
        {
            throw new ArgumentException($"Tabela com {data.Rows.Count} linhas (limite {_limits.MaxRows}).");
        }

        if (data.Columns.Any(c => c?.Length > _limits.MaxCellLength) || data.Rows.Any(r => r is null || r.Any(v => v?.Length > _limits.MaxCellLength)))
        {
            throw new ArgumentException($"Linha nula ou valor acima de {_limits.MaxCellLength} caracteres.");
        }

        for (var i = 0; i < data.Rows.Count; i++)
        {
            if (data.Rows[i].Count > 0 && data.Rows[i][0] is not { Length: > 0 })
            {
                throw new ArgumentException($"Tabela '{name}', linha {i + 1}: chave (primeira coluna) vazia.");
            }
        }

        var table = new ReferenceTable(name, data.Columns, data.Rows);
        var size = JsonSerializer.SerializeToUtf8Bytes(new object[] { table.Columns, table.Rows }, SnapshotJson.Options).LongLength;
        if (size > _limits.MaxBytes)
        {
            throw new ArgumentException($"Tabela com {size} bytes serializada (limite {_limits.MaxBytes}).");
        }

        return table;
    }

    private static void RequireName(string name)
    {
        if (!IsValidName(name))
        {
            throw new ArgumentException("Nome da tabela: letras, dígitos, '.', '-' ou '_', começando por letra ou dígito, até 100 caracteres.", nameof(name));
        }
    }

    private static string Target(string name) => "reference-table:" + name;

    private static ReferenceTableInfo Info(StoredReferenceTable t) =>
        new(t.Name, t.Version, t.ContentHash, t.Columns, t.Rows.Count, t.CreatedAtUtc, t.CreatedBy, t.Source, Archived: false);

    private static ReferenceTableInfo Info(ReferenceTableVersionSummary s) =>
        new(s.Name, s.Version, s.ContentHash, s.Columns, s.RowCount, s.CreatedAtUtc, s.CreatedBy, s.Source, s.Archived);

    private static ReferenceTableContent Content(StoredReferenceTable t, bool archived) =>
        new(t.Name, t.Version, t.ContentHash, t.Columns, t.Rows, t.CreatedAtUtc, t.CreatedBy, t.Source, archived);
}
