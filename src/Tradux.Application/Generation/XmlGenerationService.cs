using System.Diagnostics;
using System.Globalization;
using Tradux.Application.Caching;
using Tradux.Application.Snapshots;
using Tradux.Contracts;
using Tradux.Domain.SourceData;
using Tradux.Engine;
using Tradux.Xsd;

namespace Tradux.Application.Generation;

/// <summary>
/// Caso de uso "Gerar XML" a partir de um snapshot publicado (seção 26):
/// o único ponto de entrada de geração da API. A entrada é JSON
/// (<see cref="GenerateAsync"/>) ou XML de origem validado pelo XSD de origem
/// do template (<see cref="TransformAsync"/>, ADR-0015) — daí em diante o
/// caminho é o mesmo.
///
/// Com o cache aquecido, nada aqui acessa o repositório (ADR-0005).
/// </summary>
public sealed class XmlGenerationService
{
    public const string SnapshotNotFoundCode = "TEMPLATE_SNAPSHOT_NOT_FOUND";
    public const string SnapshotCompilationFailedCode = "TEMPLATE_SNAPSHOT_COMPILATION_FAILED";
    public const string SourceSchemaMissingCode = "TEMPLATE_WITHOUT_SOURCE_SCHEMA";
    public const string SourceXmlInvalidCode = "SOURCE_XML_INVALID";

    /// <summary>O XML declara uma versão de layout que o template não tem (ADR-0030); nunca cai para outra versão.</summary>
    public const string LayoutUnknownCode = "LAYOUT_UNKNOWN";

    /// <summary>O template exige identificação e o XML não declara versão de layout identificável (ADR-0030).</summary>
    public const string LayoutNotIdentifiedCode = "LAYOUT_NOT_IDENTIFIED";

    /// <summary><c>?layout=</c> pediu uma versão de layout que a versão do template não tem (ADR-0030).</summary>
    public const string LayoutNotFoundCode = "LAYOUT_NOT_FOUND";

    /// <summary>Padrão do limite de versões candidatas no fallback (revisão da Fase 7, W7): cada uma pode ser compilada e ir para o cache.</summary>
    public const int DefaultMaxCandidateVersions = 5;

    private readonly CompiledSnapshotCache _cache;
    private readonly TimeProvider _time;

    /// <param name="time">Relógio do instante da geração (<c>$now</c>, operador <c>now</c>); nulo = relógio do sistema.</param>
    public XmlGenerationService(
        CompiledSnapshotCache cache, int maxCandidateVersions = DefaultMaxCandidateVersions, GenerationLimits? limits = null, TimeProvider? time = null)
    {
        _cache = cache;
        _time = time ?? TimeProvider.System;
        MaxCandidateVersions = maxCandidateVersions;
        Limits = (limits ?? GenerationLimits.Default).Validated();
    }

    public int MaxCandidateVersions { get; }

    /// <summary>Limites de entrada aplicados a toda geração (ADR-0014 §3).</summary>
    public GenerationLimits Limits { get; }

    /// <summary>Converte a entrada para a árvore interna com a versão de layout que vai gerar; ou diagnósticos de entrada inválida.</summary>
    private delegate InputOutcome InputResolver(CompiledSnapshot compiled, CompiledLayout layout);

    /// <summary>Versões de layout a tentar num snapshot (ADR-0030), como foram escolhidas, ou a falha da escolha.</summary>
    private readonly record struct LayoutChoice(IReadOnlyList<CompiledLayout> Layouts, string? Identification, IReadOnlyList<Diagnostic> Failures);

    private delegate LayoutChoice LayoutSelector(CompiledSnapshot compiled);

    private readonly record struct InputOutcome(SourceDataTree? Tree, IReadOnlyList<Diagnostic> Failures);

    /// <summary>Gera a partir de dados JSON.</summary>
    /// <exception cref="ArgumentException"><see cref="GenerateXmlRequest.Data"/> não é um objeto JSON válido para a árvore interna.</exception>
    public Task<GenerationResult> GenerateAsync(GenerateXmlRequest request, CancellationToken cancellationToken = default)
    {
        ValidateCorrelationId(request.CorrelationId);
        var key = new TemplateKey(request.OrganizationId, request.TemplateId, request.Operation);
        var context = RequestContext.Of(RequestParameters.Validate(request.Parameters, Limits), _time.GetUtcNow());
        var data = SourceInputs.Json(request.Data, Limits, context);
        InputOutcome Input(CompiledSnapshot _, CompiledLayout variant) => MissingParameters(variant, context) ?? new(data, []);
        LayoutChoice Select(CompiledSnapshot compiled) => ChooseLayouts(compiled, sourceXml: null, request.Layout);
        return request.CandidateVersions is { Count: > 0 } candidates
            ? RunFallbackAsync(key, Input, Select, candidates, request.CorrelationId, cancellationToken)
            : RunAsync(key, Input, Select, request.Version, request.CorrelationId, cancellationToken);
    }

    /// <summary>
    /// Gera a partir de um XML de origem (ADR-0015), lido dos bytes (respeita a
    /// codificação declarada no XML): valida contra o XSD de origem da versão
    /// usada, converte para a árvore interna e segue o mesmo caminho da geração
    /// por JSON. XML fora do XSD → resultado com <see cref="SourceXmlInvalidCode"/>
    /// (linha/coluna); template sem XSD de origem → <see cref="SourceSchemaMissingCode"/>.
    /// </summary>
    /// <exception cref="ArgumentException">Correlação, lista de versões ou limite de entrada.</exception>
    public Task<GenerationResult> TransformAsync(
        TemplateKey key, byte[] sourceXml, int? version = null, IReadOnlyList<int>? candidateVersions = null, string? correlationId = null,
        CancellationToken cancellationToken = default) =>
        TransformAsync(key, sourceXml, version, candidateVersions, correlationId, parameters: null, cancellationToken);

    /// <param name="parameters">Parâmetros da requisição (operador <c>param</c>), validados por <see cref="RequestParameters"/>.</param>
    /// <param name="layout">Versão de layout de origem pedida (<c>?layout=</c>, ADR-0030); nula = identificar pelo XML.</param>
    /// <param name="validateSource">
    /// Falso = o sistema de quem chama já valida o XML pelo XSD de origem antes de enviar: o motor não
    /// valida de novo (o XML ainda precisa ser bem formado e ter a raiz do contrato). O XML gerado
    /// continua sempre validado pelo XSD de destino.
    /// </param>
    /// <exception cref="ArgumentException">Correlação, lista de versões, parâmetros ou limite de entrada.</exception>
    public async Task<GenerationResult> TransformAsync(
        TemplateKey key, byte[] sourceXml, int? version, IReadOnlyList<int>? candidateVersions, string? correlationId,
        IReadOnlyDictionary<string, string>? parameters, CancellationToken cancellationToken = default, string? layout = null,
        bool validateSource = true)
    {
        SourceInputs.EnforceSize(sourceXml.Length, Limits); // antes de procurar a versão
        ValidateCorrelationId(correlationId);
        var context = RequestContext.Of(RequestParameters.Validate(parameters, Limits), _time.GetUtcNow());
        LayoutChoice Select(CompiledSnapshot compiled) => ChooseLayouts(compiled, sourceXml, layout);
        InputOutcome Resolve(CompiledSnapshot compiled, CompiledLayout variant)
        {
            if (MissingParameters(variant, context) is { } missing)
            {
                return missing;
            }

            if (variant.Source is not { } source)
            {
                return Invalid(SourceSchemaMissingCode,
                    $"A versão {compiled.Version.ToString(CultureInfo.InvariantCulture)}{LayoutSuffix(variant)} de '{key}' não tem XSD de origem: não aceita XML de entrada.",
                    "Publique o template com o XSD de origem (ou envie os dados em JSON).");
            }

            try
            {
                return new InputOutcome(SourceInputs.Xml(source, sourceXml, Limits, context, validateSource), []);
            }
            catch (SourceXmlException ex)
            {
                return new InputOutcome(null, SourceInputs.Diagnostics(ex));
            }
        }

        return candidateVersions is { Count: > 0 }
            ? await RunFallbackAsync(key, Resolve, Select, candidateVersions, correlationId, cancellationToken).ConfigureAwait(false)
            : await RunAsync(key, Resolve, Select, version, correlationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Escolha das versões de layout de um snapshot (ADR-0030):
    /// <list type="number">
    /// <item><c>?layout=</c> pedido → só ela (ou <see cref="LayoutNotFoundCode"/>);</item>
    /// <item>entrada JSON, ou template sem condições → a principal;</item>
    /// <item>XML identificado → só as variantes cujas condições valeram, na ordem do template (uma só =
    /// <c>identified</c>; várias, ex. notas técnicas com o mesmo <c>versao</c> = a primeira que valida, <c>inferred</c>);</item>
    /// <item>XML com versão declarada que nenhuma variante aceita → <see cref="LayoutUnknownCode"/>, sem fallback;</item>
    /// <item>XML sem versão declarada → todas na ordem (<c>inferred</c>), ou <see cref="LayoutNotIdentifiedCode"/> se o template exige identificação.</item>
    /// </list>
    /// </summary>
    private static LayoutChoice ChooseLayouts(CompiledSnapshot compiled, byte[]? sourceXml, string? requested)
    {
        var layouts = compiled.Layouts;
        var labels = string.Join(", ", layouts.Select(l => l.Layout?.SourceLayout).OfType<string>());
        var version = compiled.Version.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return layouts.FirstOrDefault(l => l.Layout?.SourceLayout == requested) is { } chosen
                ? new LayoutChoice([chosen], LayoutIdentifications.Requested, [])
                : new LayoutChoice([], null, [Diagnostic.Critical(LayoutNotFoundCode,
                    $"A versão {version} do template não tem a versão de layout pedida.",
                    labels.Length > 0 ? $"Versões de layout desta versão do template: {labels}." : "Esta versão do template não tem versões de layout: não informe 'layout'.")]);
        }

        var principal = layouts[0];
        var byDefault = principal.Layout is null ? null : LayoutIdentifications.Default;
        if (sourceXml is null || compiled.LayoutIdentifier is not { } identifier)
        {
            return new LayoutChoice([principal], byDefault, []);
        }

        var match = identifier.Identify(sourceXml);
        switch (match.Kind)
        {
            case Engine.Layouts.LayoutMatchKind.Identified:
                return match.Candidates.Count == 1
                    ? new LayoutChoice([layouts[match.VariantIndex]], LayoutIdentifications.Identified, [])
                    : new LayoutChoice(match.Candidates.Select(i => layouts[i]).ToList(), LayoutIdentifications.Inferred, []);
            case Engine.Layouts.LayoutMatchKind.Unknown:
                // Ecoa ao chamador o que o próprio XML declarou (curto; nunca vai para log — só o código vai).
                var observed = string.Join(", ", match.Observed.Select(o => $"{o.Key} = '{Shorten(o.Value)}'"));
                return new LayoutChoice([], null, [Diagnostic.Critical(LayoutUnknownCode,
                    $"O XML declara uma versão de layout que a versão {version} do template não tem ({observed}).",
                    $"Versões de layout aceitas: {labels}. Cadastre a nova versão de layout no template ou envie o XML numa versão aceita.")]);
            case Engine.Layouts.LayoutMatchKind.LimitReached:
                // Não dá para afirmar que o XML não declara a versão: nunca vira fallback silencioso.
                return new LayoutChoice([], null, [Diagnostic.Critical(LayoutNotIdentifiedCode,
                    $"A versão de layout não foi encontrada nos primeiros {Engine.Layouts.LayoutIdentifier.MaxNodes} nós do XML.",
                    $"Declare a versão perto do início do documento (caminhos lidos: {string.Join(", ", identifier.ProbePaths)}) ou informe 'layout'.")]);
            default:
                return compiled.RequireLayoutIdentification
                    ? new LayoutChoice([], null, [Diagnostic.Critical(LayoutNotIdentifiedCode,
                        $"O XML não declara a versão de layout e a versão {version} do template exige identificação.",
                        $"Envie o XML com a versão declarada (caminhos lidos: {string.Join(", ", identifier.ProbePaths)}) ou informe 'layout'.")])
                    : new LayoutChoice(layouts, LayoutIdentifications.Inferred, []);
        }
    }

    private static string Shorten(string value) => value.Length <= 40 ? value : value[..40] + "…";

    private static string LayoutSuffix(CompiledLayout layout) => layout.Layout is { } l ? $" (layout {l.SourceLayout})" : "";

    /// <summary>Prazo de uma requisição de geração, somadas todas as versões tentadas no fallback.</summary>
    public static readonly TimeSpan RequestBudget = TimeSpan.FromSeconds(8);

    public const string RequestTimeLimitCode = "GENERATION_TIME_LIMIT";

    /// <summary>
    /// A correlação vai para log e trace (seção 23): só identificador opaco,
    /// até 64 caracteres [A-Za-z0-9._:-] (revisão da Fase 9, W3). Não use
    /// dado fiscal (CNPJ, número da nota) como correlação.
    /// </summary>
    /// <exception cref="ArgumentException">Formato inválido.</exception>
    public static void ValidateCorrelationId(string? correlationId)
    {
        if (correlationId is not null
            && (correlationId.Length is 0 or > 64 || !correlationId.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-')))
        {
            throw new ArgumentException("correlationId: até 64 caracteres entre letras, dígitos e . _ : -", nameof(correlationId));
        }
    }

    /// <summary>
    /// Fallback de execução (seção 17): tenta as versões na ordem dada, usa a
    /// primeira que gera XML válido e, se todas falharem, devolve os erros
    /// agrupados por versão em <see cref="GenerationResult.VersionsAttempted"/>.
    /// O fallback é local: escolhe uma versão que gera e valida aqui, não
    /// descobre o que a prefeitura aceita (CLAUDE.md, limites do núcleo).
    /// </summary>
    private async Task<GenerationResult> RunFallbackAsync(
        TemplateKey key, InputResolver input, LayoutSelector select, IReadOnlyList<int> candidateVersions, string? correlationId, CancellationToken cancellationToken)
    {
        if (candidateVersions.Count == 0 || candidateVersions.Count > MaxCandidateVersions)
        {
            throw new ArgumentException($"Informe de 1 a {MaxCandidateVersions} versões candidatas.", nameof(candidateVersions));
        }

        using var activity = Observability.TraduxTelemetry.StartGeneration(key, fallback: true, requestedVersion: null);
        var result = await FallbackCoreAsync(key, input, select, candidateVersions, correlationId, cancellationToken).ConfigureAwait(false);
        Observability.TraduxTelemetry.CompleteGeneration(activity, key, fallback: true, result);
        return result;
    }

    private async Task<GenerationResult> RunAsync(
        TemplateKey key, InputResolver input, LayoutSelector select, int? version, string? correlationId, CancellationToken cancellationToken)
    {
        using var activity = Observability.TraduxTelemetry.StartGeneration(key, fallback: false, version);
        var result = await GenerateCoreAsync(key, input, select, version, correlationId, cancellationToken).ConfigureAwait(false);
        Observability.TraduxTelemetry.CompleteGeneration(activity, key, fallback: false, result);
        return result;
    }

    private async Task<GenerationResult> FallbackCoreAsync(
        TemplateKey key, InputResolver input, LayoutSelector select, IReadOnlyList<int> candidateVersions, string? correlationId, CancellationToken cancellationToken)
    {
        using var deadline = Engine.Validation.GenerationDeadline.Start(RequestBudget);
        var stopwatch = Stopwatch.StartNew();
        correlationId ??= Guid.NewGuid().ToString("N");
        var attempts = new List<VersionAttempt>();

        foreach (var version in candidateVersions.Distinct())
        {
            var label = version.ToString(CultureInfo.InvariantCulture);
            if (Engine.Validation.GenerationDeadline.Expired)
            {
                // Prazo do pedido esgotado: as versões restantes não são tentadas (nunca multiplica o orçamento).
                attempts.Add(new VersionAttempt(label, false, [TimeLimit("esta versão")], TimeSpan.Zero));
                continue;
            }

            CompiledSnapshot? compiled;
            try
            {
                compiled = await _cache.GetVersionAsync(key, version, cancellationToken).ConfigureAwait(false);
            }
            catch (SnapshotCompilationException ex)
            {
                attempts.Add(new VersionAttempt(label, false, [new Diagnostic(DiagnosticSeverity.Critical, SnapshotCompilationFailedCode, ex.Message, null, null, null)], TimeSpan.Zero));
                continue;
            }

            if (compiled is null)
            {
                attempts.Add(new VersionAttempt(label, false,
                    [new Diagnostic(DiagnosticSeverity.Critical, SnapshotNotFoundCode, $"Template '{key}' não tem a versão {label}.", null, null, null)], TimeSpan.Zero));
                continue;
            }

            // Cada versão lê a entrada com o próprio XSD de origem (e as próprias versões de layout): o XML pode valer numa e não noutra.
            if (TrySnapshot(key, compiled, input, select, attempts, correlationId, stopwatch) is { } success)
            {
                return success;
            }
        }

        stopwatch.Stop();
        return new GenerationResult(false, null, attempts.SelectMany(a => a.Diagnostics).ToList(), stopwatch.Elapsed)
        {
            VersionsAttempted = attempts,
            CorrelationId = correlationId,
            Metadata = Metadata(key, compiled: null),
        };
    }

    private async Task<GenerationResult> GenerateCoreAsync(
        TemplateKey key, InputResolver input, LayoutSelector select, int? version, string? correlationId, CancellationToken cancellationToken)
    {
        using var deadline = Engine.Validation.GenerationDeadline.Start(RequestBudget);
        var stopwatch = Stopwatch.StartNew();
        correlationId ??= Guid.NewGuid().ToString("N");

        CompiledSnapshot? compiled;
        try
        {
            compiled = version is { } pinned
                ? await _cache.GetVersionAsync(key, pinned, cancellationToken).ConfigureAwait(false)
                : await _cache.GetActiveAsync(key, cancellationToken).ConfigureAwait(false);
        }
        catch (SnapshotCompilationException ex)
        {
            return Failure(key, version, correlationId, stopwatch,
                [Diagnostic.Critical(SnapshotCompilationFailedCode, ex.Message, "Verifique se os operadores customizados usados pelo template estão registrados neste processo.")]);
        }

        if (compiled is null)
        {
            var what = version is { } v ? $"a versão {v.ToString(CultureInfo.InvariantCulture)}" : "uma versão ativa publicada";
            return Failure(key, version, correlationId, stopwatch,
                [Diagnostic.Critical(SnapshotNotFoundCode, $"Template '{key}' não tem {what}.", "Confira organização, template e operação, ou publique o template antes de gerar.")]);
        }

        var attempts = new List<VersionAttempt>();
        if (TrySnapshot(key, compiled, input, select, attempts, correlationId, stopwatch) is { } success)
        {
            return success;
        }

        stopwatch.Stop();
        // Uma variante tentada: os diagnósticos dela (incluindo avisos). Várias: os de todas, agrupados em VersionsAttempted.
        return new GenerationResult(false, null, attempts.SelectMany(a => a.Diagnostics).ToList(), stopwatch.Elapsed)
        {
            VersionsAttempted = attempts,
            CorrelationId = correlationId,
            Metadata = Metadata(key, compiled),
        };
    }

    /// <summary>
    /// Tenta um snapshot: escolhe as versões de layout (ADR-0030) e gera com cada uma, na ordem,
    /// até a primeira que valida. Cada tentativa vai para <paramref name="attempts"/>; devolve o
    /// resultado de sucesso ou nulo.
    /// </summary>
    private static GenerationResult? TrySnapshot(
        TemplateKey key, CompiledSnapshot compiled, InputResolver input, LayoutSelector select, List<VersionAttempt> attempts,
        string correlationId, Stopwatch stopwatch)
    {
        var label = compiled.Version.ToString(CultureInfo.InvariantCulture);
        var choice = select(compiled);
        if (choice.Layouts.Count == 0)
        {
            attempts.Add(new VersionAttempt(label, false, choice.Failures, TimeSpan.Zero));
            return null;
        }

        foreach (var layout in choice.Layouts)
        {
            if (attempts.Count > 0 && Engine.Validation.GenerationDeadline.Expired)
            {
                attempts.Add(Attempt(label, layout, false, [TimeLimit("esta versão de layout")], TimeSpan.Zero));
                continue;
            }

            var resolved = input(compiled, layout);
            if (resolved.Tree is null)
            {
                attempts.Add(Attempt(label, layout, false, resolved.Failures, TimeSpan.Zero));
                continue;
            }

            var outcome = XmlGenerationEngine.Generate(layout.Template, resolved.Tree);
            var diagnostics = GenerationResultMapper.ToContract(outcome.Diagnostics);
            attempts.Add(Attempt(label, layout, outcome.Success, diagnostics, outcome.Duration));
            if (outcome.Success)
            {
                stopwatch.Stop();
                return new GenerationResult(true, outcome.Xml, diagnostics, stopwatch.Elapsed)
                {
                    VersionUsed = label,
                    VersionsAttempted = attempts,
                    CorrelationId = correlationId,
                    Metadata = Metadata(key, compiled),
                    SourceLayout = layout.Layout?.SourceLayout,
                    TargetLayout = layout.Layout?.TargetLayout,
                    LayoutIdentification = choice.Identification,
                };
            }
        }

        return null;
    }

    private static VersionAttempt Attempt(string version, CompiledLayout layout, bool success, IReadOnlyList<Diagnostic> diagnostics, TimeSpan duration) =>
        new(version, success, diagnostics, duration) { SourceLayout = layout.Layout?.SourceLayout, TargetLayout = layout.Layout?.TargetLayout };

    private static Diagnostic TimeLimit(string what) =>
        new(DiagnosticSeverity.Critical, RequestTimeLimitCode, $"Tempo da requisição esgotado ({RequestBudget.TotalSeconds:0} s) antes de tentar {what}.", null, null, null);

    /// <summary>Parâmetros obrigatórios da versão de layout que a requisição não trouxe: recusa antes de ler a entrada.</summary>
    private static InputOutcome? MissingParameters(CompiledLayout variant, RequestContext context) =>
        RequestParameters.Missing(variant.Template.RequiredParameters, context.Parameters) is { Count: > 0 } missing ? new InputOutcome(null, missing) : null;

    private static InputOutcome Invalid(string code, string message, string suggestion) => new(null, [Diagnostic.Critical(code, message, suggestion)]);

    private static GenerationResult Failure(
        TemplateKey key, int? version, string correlationId, Stopwatch stopwatch, IReadOnlyList<Diagnostic> diagnostics)
    {
        stopwatch.Stop();
        return new GenerationResult(false, null, diagnostics, stopwatch.Elapsed)
        {
            VersionsAttempted = version is { } v
                ? [new VersionAttempt(v.ToString(CultureInfo.InvariantCulture), false, diagnostics, TimeSpan.Zero)]
                : [],
            CorrelationId = correlationId,
            Metadata = Metadata(key, compiled: null),
        };
    }

    private static Dictionary<string, string> Metadata(TemplateKey key, CompiledSnapshot? compiled)
    {
        var metadata = new Dictionary<string, string>
        {
            ["organizationId"] = key.OrganizationId,
            ["templateId"] = key.TemplateId,
            ["operation"] = key.Operation,
        };

        if (compiled is not null)
        {
            metadata["snapshotVersion"] = compiled.Version.ToString(CultureInfo.InvariantCulture);
            metadata["snapshotContentHash"] = compiled.ContentHash;
        }

        return metadata;
    }
}
