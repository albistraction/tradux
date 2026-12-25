using System.Globalization;
using Tradux.Application.Ports;
using Tradux.Application.Snapshots;
using Tradux.Application.Testing;
using Tradux.Contracts;

namespace Tradux.Application.Publishing;

/// <summary>
/// Publicação de um conteúdo completo (sem camadas): o caminho do editor e
/// do cadastro de template do microsserviço. Mesmos gates da publicação por
/// camadas, auditada e condicionada à versão ativa lida (ADR-0011 §5).
/// Falha nunca altera a versão ativa.
/// </summary>
public sealed class ContentPublicationService
{
    private readonly ITemplateSnapshotRepository _snapshots;
    private readonly SnapshotPublisher _publisher;
    private readonly AuditTrail _audit;
    private readonly SnapshotCompiler _compiler;
    private readonly IReferenceTableStore? _referenceTables;
    private readonly ITemplateOwnershipStore? _ownership;

    /// <param name="limits">Limites de entrada dos gates (os mesmos da geração); nulo = padrão.</param>
    /// <param name="referenceTables">Tabelas de referência da organização (ADR-0027), fixadas no conteúdo a cada publicação; nulo = conteúdo publicado como veio.</param>
    public ContentPublicationService(
        ITemplateSnapshotRepository snapshots, SnapshotCompiler compiler, IAuditSink audit, Generation.GenerationLimits? limits = null,
        IReferenceTableStore? referenceTables = null, ITemplateOwnershipStore? ownership = null)
    {
        _ownership = ownership;
        _snapshots = snapshots;
        _compiler = compiler;
        _referenceTables = referenceTables;
        _publisher = new SnapshotPublisher(snapshots, compiler, (limits ?? Generation.GenerationLimits.Default).Validated());
        _audit = new AuditTrail(audit);
    }

    /// <summary>
    /// Fixa as tabelas de referência vigentes que o mapeamento usa (ADR-0027 — as que o conteúdo
    /// trouxer são substituídas), prepara, roda os gates e publica.
    /// </summary>
    /// <param name="expectedActiveVersion">
    /// Versão ativa que quem chama leu (republicação, ADR-0027): se outra publicação entrou no meio, a
    /// gravação falha com <see cref="PublicationResult.ConcurrentChangeCode"/> em vez de sobrescrevê-la.
    /// Nulo = a versão ativa lida aqui.
    /// </param>
    public async Task<PublicationResult> PublishAsync(
        TemplateKey key, SnapshotContent content, IReadOnlyList<FunctionalScenario> scenarios, string actor, CancellationToken cancellationToken = default,
        int? expectedActiveVersion = null)
    {
        content = await ReferenceData.ReferenceTablePinning.PinLatestAsync(_referenceTables, _compiler, key.OrganizationId, content, cancellationToken).ConfigureAwait(false);
        return Prepare(content, out var failure) is { } candidate
            ? await PublishAsync(key, candidate, scenarios, actor, cancellationToken, expectedActiveVersion).ConfigureAwait(false)
            : await RejectAsync(key, actor, [failure!], null, cancellationToken).ConfigureAwait(false);
    }

    internal PublicationCandidate? Prepare(SnapshotContent content, out Diagnostic? failure) => _publisher.Prepare(content, out failure);

    /// <summary>Simulação (ADR-0027): fixa as tabelas vigentes, prepara e roda os gates sem gravar nem auditar. Vazio = passaria.</summary>
    internal async Task<IReadOnlyList<Diagnostic>> EvaluateAsync(
        TemplateKey key, SnapshotContent content, IReadOnlyList<FunctionalScenario> scenarios, CancellationToken cancellationToken)
    {
        content = await ReferenceData.ReferenceTablePinning.PinLatestAsync(_referenceTables, _compiler, key.OrganizationId, content, cancellationToken).ConfigureAwait(false);
        return Prepare(content, out var failure) is { } candidate ? _publisher.Gate(candidate, scenarios).Failures : [failure!];
    }

    /// <summary>Publica um conteúdo já preparado (a importação de pacote confere o hash antes).</summary>
    internal async Task<PublicationResult> PublishAsync(
        TemplateKey key, PublicationCandidate candidate, IReadOnlyList<FunctionalScenario> scenarios, string actor, CancellationToken cancellationToken,
        int? expectedActiveVersion = null)
    {
        if (await Seeding.TemplateOwnership.CheckChangeAsync(_ownership, key, actor, cancellationToken).ConfigureAwait(false) is { } managed)
        {
            return await RejectAsync(key, actor, [managed], null, cancellationToken).ConfigureAwait(false);
        }

        var active = expectedActiveVersion ?? await _snapshots.GetActiveVersionAsync(key, cancellationToken).ConfigureAwait(false);
        var gates = _publisher.Gate(candidate, scenarios);
        if (gates.Failures.Count > 0)
        {
            return await RejectAsync(key, actor, gates.Failures, gates.Report, cancellationToken).ConfigureAwait(false);
        }

        SnapshotSummary published;
        try
        {
            published = await _publisher.WriteAsync(key, candidate, manifest: null, active, scenarios, cancellationToken).ConfigureAwait(false);
        }
        catch (SnapshotConcurrencyException ex)
        {
            return await RejectAsync(key, actor, [Diagnostic.Critical(PublicationResult.ConcurrentChangeCode, ex.Message)], gates.Report, cancellationToken).ConfigureAwait(false);
        }

        Observability.TraduxTelemetry.Publication(key, "content", true, []);
        await _audit.RecordAsync(key, actor, "template.publish", AuditTrail.Success, new Dictionary<string, string>
        {
            ["version"] = published.Version.ToString(CultureInfo.InvariantCulture),
            ["structuralCases"] = gates.Report.Cases.Count.ToString(CultureInfo.InvariantCulture),
            ["scenarios"] = scenarios.Count.ToString(CultureInfo.InvariantCulture),
        }, cancellationToken).ConfigureAwait(false);
        return new PublicationResult(true, published.Version, [], [], gates.Report);
    }

    private async Task<PublicationResult> RejectAsync(
        TemplateKey key, string actor, IReadOnlyList<Diagnostic> failures, Contracts.Quality.QualityReport? report, CancellationToken cancellationToken)
    {
        Observability.TraduxTelemetry.Publication(key, "content", false, failures);
        await _audit.RecordAsync(key, actor, "template.publish", AuditTrail.Rejected,
            new Dictionary<string, string> { ["failures"] = AuditTrail.Failures(failures) }, cancellationToken).ConfigureAwait(false);
        return new PublicationResult(false, null, [], failures, report);
    }
}
