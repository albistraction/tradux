using System.Text.Json;
using Tradux.Application.Design;
using Tradux.Application.Layers;
using Tradux.Application.Ports;
using Tradux.Application.Security;
using Tradux.Contracts.Design;
using Tradux.Domain.Layers;
using Tradux.Domain.Mapping;

namespace Tradux.Application.Assistant;

/// <summary>
/// Assistente de mapeamento (ADR-0028). Monta o contexto do rascunho, conversa com o
/// modelo (chave do usuário, por pedido) e roda as ferramentas aqui, sobre os serviços
/// de desenho. Toda proposta é validada antes de ser aceita: destino existente e
/// mapeável, campos de origem existentes no escopo, operadores do catálogo com a
/// aridade certa e regra que compila. O resultado é uma PROPOSTA: nada é gravado.
/// </summary>
public sealed class MappingAssistantService
{
    public const int MaxModelCalls = 10;
    public const int MaxPendingPerRequest = 60;
    public const int MaxInstructionLength = 4000;
    public const int MaxRuleNodes = 300;
    private const int MaxToolOutput = 12_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly DraftDesignService _design;
    private readonly IAssistantModel? _model;
    private readonly IReferenceTableStore? _referenceTables;
    private readonly AuditTrail? _audit;

    public MappingAssistantService(DraftDesignService design, IAssistantModel? model, IReferenceTableStore? referenceTables = null, IAuditSink? audit = null)
    {
        _design = design;
        _model = model;
        _referenceTables = referenceTables;
        _audit = audit is null ? null : new AuditTrail(audit);
    }

    public bool Available => _model is not null;

    /// <exception cref="ArgumentException">Pedido incompleto ou XSD inválido.</exception>
    /// <exception cref="AssistantModelException">Falha ao falar com o modelo.</exception>
    public async Task<AssistantResult> RunAsync(AssistantRequest request, string apiKey, AccessPrincipal principal, CancellationToken cancellationToken = default)
    {
        if (_model is null)
        {
            throw new InvalidOperationException("Assistente indisponível neste servidor.");
        }

        Validate(request, apiKey);
        var target = _design.DescribeSchema(request.Schema);
        var source = _design.DescribeSource(request.SourceSchema);
        var entries = MappingPaths.Flatten(request.Mapping, target.RootElementName);
        var operators = _design.ListOperators();
        var tables = await ReferenceTablesAsync(principal, cancellationToken).ConfigureAwait(false);

        var run = new Run(this, request, principal, target, source, entries, operators);
        var pending = PendingRequired(target.Root, entries);
        var canTest = request.SampleXml is { Length: > 0 };

        var conversation = _model.Start(new AssistantConversationOptions(
            apiKey,
            [AssistantPrompt.Instructions, AssistantPrompt.Context(target, source, entries, operators, tables, request.LookupTables)],
            Tools()));

        long input = 0, output = 0, cacheRead = 0, cacheWrite = 0;
        var calls = 0;
        var message = new List<string>();
        var truncated = false;
        IReadOnlyList<AssistantInput> next = [new AssistantUserText(AssistantPrompt.Task(request, pending.Take(MaxPendingPerRequest).ToList(), pending.Count, canTest))];

        while (true)
        {
            if (calls == MaxModelCalls)
            {
                truncated = true;
                break;
            }

            var reply = await conversation.SendAsync(next, cancellationToken).ConfigureAwait(false);
            calls++;
            input += reply.InputTokens;
            output += reply.OutputTokens;
            cacheRead += reply.CacheReadInputTokens;
            cacheWrite += reply.CacheCreationInputTokens;
            if (reply.Text.Trim() is { Length: > 0 } said)
            {
                message.Add(said);
            }

            if (reply.StopReason == "refusal")
            {
                message.Add("O modelo recusou continuar este pedido.");
                break;
            }

            if (reply.ToolCalls.Count == 0)
            {
                truncated = reply.StopReason == "max_tokens";
                break;
            }

            var results = new List<AssistantInput>();
            foreach (var call in reply.ToolCalls)
            {
                var (content, isError) = await run.ExecuteAsync(call, cancellationToken).ConfigureAwait(false);
                results.Add(new AssistantToolResult(call.Id, Clip(content), isError));
            }

            next = results;
        }

        var proposedMapping = MappingPaths.Build(target.Root, run.Merged());
        DraftTestResult? test = null;
        if (canTest && run.Proposals.Count > 0)
        {
            test = await _design.TestAsync(run.TestRequest(proposedMapping), principal, cancellationToken).ConfigureAwait(false);
        }

        if (_audit is not null)
        {
            await _audit.RecordAsync(principal.OrganizationId, principal.Actor, "assistant.run", "design:assistant", AuditTrail.Success,
                new()
                {
                    ["mode"] = request.Mode,
                    ["proposals"] = run.Proposals.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["rejected"] = run.Rejected.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["modelCalls"] = calls.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["sampleSent"] = canTest ? "true" : "false",
                }, cancellationToken).ConfigureAwait(false);
        }

        return new AssistantResult(
            message.Count > 0 ? message[^1] : "Sem resposta do modelo.",
            [.. run.Proposals.Values],
            [.. run.Rejected],
            proposedMapping,
            test,
            new AssistantUsage(input, output, cacheRead, cacheWrite, calls),
            truncated);
    }

    private static void Validate(AssistantRequest request, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("Informe a chave da API da Anthropic.");
        }

        if (request?.Schema is null || request.Mapping is null || request.SourceSchema is null)
        {
            throw new ArgumentException("O assistente precisa do XSD de destino, do XSD de origem e do mapeamento atual.");
        }

        if (request.Mode is not ("pending" or "field" or "ask"))
        {
            throw new ArgumentException("Modo inválido: use 'pending', 'field' ou 'ask'.");
        }

        if (request.Mode == "field" && string.IsNullOrWhiteSpace(request.TargetPath))
        {
            throw new ArgumentException("Escolha o campo de destino ('targetPath').");
        }

        if (request.Mode == "ask" && string.IsNullOrWhiteSpace(request.Instruction))
        {
            throw new ArgumentException("Escreva o pedido ('instruction').");
        }

        if (request.Instruction is { Length: > MaxInstructionLength })
        {
            throw new ArgumentException($"O pedido passa de {MaxInstructionLength} caracteres.");
        }

        if (request.ExpectedXml is { Length: > 0 } && request.SampleXml is not { Length: > 0 })
        {
            throw new ArgumentException("O XML esperado só vai junto com o XML de exemplo.");
        }
    }

    private async Task<IReadOnlyList<(string Name, IReadOnlyList<string> Columns)>> ReferenceTablesAsync(AccessPrincipal principal, CancellationToken cancellationToken)
    {
        if (_referenceTables is null)
        {
            return [];
        }

        var list = await _referenceTables.ListAsync(principal.OrganizationId, cancellationToken).ConfigureAwait(false);
        return [.. list.Select(t => (t.Name, t.Columns))];
    }

    private static string Clip(string text) => text.Length <= MaxToolOutput ? text : text[..MaxToolOutput] + "\n(cortado)";

    /// <summary>
    /// Obrigatórios sem regra: escalares obrigatórios sob uma cadeia obrigatória (sem
    /// ramo de choice nem grupo opcional) e blocos repetíveis obrigatórios sem lista ligada.
    /// </summary>
    internal static List<string> PendingRequired(DestinationNode root, IReadOnlyDictionary<string, MappingEntry> entries)
    {
        var pending = new List<string>();
        Walk(root);
        return pending;

        void Walk(DestinationNode node)
        {
            foreach (var child in node.Children)
            {
                if (!child.Mappable || child.SignedByCaller || child.MinOccurs < 1)
                {
                    continue;
                }

                if (child.Kind == DestinationNodeKind.Group)
                {
                    if (child.ContentModel != Xsd.ParticleRules.ChoiceModel)
                    {
                        Walk(child);
                    }

                    continue;
                }

                if (child.Kind == DestinationNodeKind.Scalar)
                {
                    // Valor padrão/fixo do schema (ex.: @versao fixo) sai sem regra.
                    if (child.DefaultValue is null && (!entries.TryGetValue(child.Path, out var entry) || entry.Value is null))
                    {
                        pending.Add(child.Path);
                    }

                    continue;
                }

                if (child.IsRepeatable && (!entries.TryGetValue(child.Path, out var block) || block.Collection is null))
                {
                    pending.Add(child.Path + "  (bloco repetível: ligar a uma lista)");
                    continue;
                }

                if (child.ContentModel != Xsd.ParticleRules.ChoiceModel)
                {
                    Walk(child);
                }
            }
        }
    }

    private static IReadOnlyList<AssistantToolSpec> Tools() =>
    [
        new("propose_mapping",
            "Propõe a regra de um campo SIMPLES do destino. Substitui uma proposta anterior para o mesmo campo. " +
            "Responde 'ok' ou o motivo da recusa (caminho inexistente, operador desconhecido, aridade, regra que não compila).",
            Schema("""
                {"type":"object","properties":{
                  "target_path":{"type":"string","description":"Caminho do campo na árvore de destino, ex.: /DPS/infDPS/nDPS"},
                  "rule":{"type":"object","description":"Regra em JSON: field | literal | operator (ver instruções)"},
                  "explanation":{"type":"string","description":"Uma frase para o autor: de onde vem o valor e por quê"}
                },"required":["target_path","rule","explanation"]}
                """)),
        new("propose_repetition",
            "Liga um bloco REPETÍVEL do destino a uma lista de origem (um elemento por item). Proponha antes dos campos dentro dele.",
            Schema("""
                {"type":"object","properties":{
                  "target_path":{"type":"string","description":"Caminho do bloco repetível no destino"},
                  "source_list_path":{"type":"string","description":"Caminho da lista de origem no escopo do bloco"},
                  "explanation":{"type":"string"}
                },"required":["target_path","source_list_path","explanation"]}
                """)),
        new("withdraw_proposal",
            "Retira uma proposta feita antes nesta conversa.",
            Schema("""{"type":"object","properties":{"target_path":{"type":"string"}},"required":["target_path"]}""")),
        new("test_draft",
            "Compila o rascunho com as propostas e, se houver XML de exemplo, gera o XML e compara com o esperado. Devolve os diagnósticos.",
            Schema("""{"type":"object","properties":{}}""")),
    ];

    private static JsonElement Schema(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>Estado de um pedido: propostas aceitas, recusas e a execução das ferramentas.</summary>
    private sealed class Run(
        MappingAssistantService owner, AssistantRequest request, AccessPrincipal principal, DestinationTree target, SourceFieldTree source,
        Dictionary<string, MappingEntry> entries, IReadOnlyList<OperatorInfo> operators)
    {
        private readonly Dictionary<string, (DestinationNode Node, List<DestinationNode> Repeats)> _targets = Index(target.Root);
        private readonly SourceScope _root = SourceScope.From(source.Root.Children);
        private readonly Dictionary<string, OperatorInfo> _operators = operators.ToDictionary(o => o.Name, StringComparer.Ordinal);

        public Dictionary<string, AssistantProposal> Proposals { get; } = new(StringComparer.Ordinal);

        public List<AssistantRejection> Rejected { get; } = [];

        private static Dictionary<string, (DestinationNode, List<DestinationNode>)> Index(DestinationNode root)
        {
            var index = new Dictionary<string, (DestinationNode, List<DestinationNode>)>(StringComparer.Ordinal);
            Visit(root, []);
            return index;

            void Visit(DestinationNode node, List<DestinationNode> repeats)
            {
                foreach (var child in node.Children)
                {
                    if (child.Kind != DestinationNodeKind.Group)
                    {
                        index[child.Path] = (child, repeats);
                    }

                    var inner = child.Kind == DestinationNodeKind.Complex && child.IsRepeatable ? [.. repeats, child] : repeats;
                    Visit(child, inner);
                }
            }
        }

        public Dictionary<string, MappingEntry> Merged()
        {
            var merged = new Dictionary<string, MappingEntry>(entries, StringComparer.Ordinal);
            foreach (var proposal in Proposals.Values)
            {
                if (proposal.Kind == "repeat")
                {
                    var single = ScopeOf(proposal.TargetPath, includeSelf: false) is { } parent && parent.ItemScope(proposal.SourceListPath!, out var s) is not null && s;
                    var keep = merged.TryGetValue(proposal.TargetPath, out var old) ? old.Collection : null;
                    merged[proposal.TargetPath] = MappingEntry.ForEach(new CollectionEntry(proposal.SourceListPath!, keep?.Filter, keep?.OrderByKey, single, keep?.WhenEmpty));
                }
                else
                {
                    var condition = merged.TryGetValue(proposal.TargetPath, out var old) ? old.Condition : null;
                    merged[proposal.TargetPath] = MappingEntry.Scalar(proposal.Value!, condition);
                }
            }

            return merged;
        }

        public DraftTestRequest TestRequest(MappingTemplate mapping) =>
            new(request.Schema, mapping, default)
            {
                SourceSchema = request.SourceSchema,
                SourceXml = request.SampleXml,
                ExpectedXml = request.ExpectedXml,
                LookupTables = request.LookupTables,
                Parameters = request.Parameters,
                Now = request.Now,
            };

        public async Task<(string Content, bool IsError)> ExecuteAsync(AssistantToolCall call, CancellationToken cancellationToken)
        {
            try
            {
                return call.Name switch
                {
                    "propose_mapping" => await ProposeValueAsync(call.Input, cancellationToken).ConfigureAwait(false),
                    "propose_repetition" => ProposeRepetition(call.Input),
                    "withdraw_proposal" => Withdraw(call.Input),
                    "test_draft" => await TestAsync(cancellationToken).ConfigureAwait(false),
                    _ => ($"Ferramenta desconhecida: {call.Name}.", true),
                };
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                return ($"Entrada inválida para {call.Name}: {ex.Message}", true);
            }
        }

        private static string Text(JsonElement input, string name) =>
            input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : throw new ArgumentException($"falta '{name}'.");

        private (string, bool) Reject(string path, string reason)
        {
            Rejected.Add(new AssistantRejection(path, reason));
            return ($"Recusado: {reason}", true);
        }

        private async Task<(string, bool)> ProposeValueAsync(JsonElement input, CancellationToken cancellationToken)
        {
            var path = Text(input, "target_path");
            var explanation = input.TryGetProperty("explanation", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : string.Empty;
            if (!_targets.TryGetValue(path, out var found))
            {
                return Reject(path, $"o destino '{path}' não existe na árvore de destino.");
            }

            if (found.Node.Kind != DestinationNodeKind.Scalar)
            {
                return Reject(path, found.Node.IsRepeatable
                    ? "este destino é um bloco repetível: use propose_repetition e mapeie os campos dentro dele."
                    : "este destino é um grupo: mapeie os campos simples dentro dele.");
            }

            if (!found.Node.Mappable || found.Node.SignedByCaller)
            {
                return Reject(path, "este destino não é mapeável (conteúdo opaco ou assinatura de quem chama).");
            }

            if (!input.TryGetProperty("rule", out var ruleJson) || ruleJson.ValueKind != JsonValueKind.Object)
            {
                return Reject(path, "falta 'rule' (objeto JSON).");
            }

            RuleNode? rule;
            try
            {
                rule = ruleJson.Deserialize<RuleNode>(Json);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                return Reject(path, $"regra em JSON inválido ({ex.Message}). Use $type field/literal/operator.");
            }

            if (rule is null)
            {
                return Reject(path, "regra vazia.");
            }

            var scope = ScopeOf(path, includeSelf: false);
            if (scope is null)
            {
                return Reject(path, "o campo fica dentro de um bloco repetível sem lista ligada: proponha a repetição primeiro (propose_repetition).");
            }

            var count = 0;
            if (CheckNode(rule, scope, 0, ref count) is { } problem)
            {
                return Reject(path, problem);
            }

            if (await owner._design.CheckRuleAsync(rule, request.LookupTables, principal, cancellationToken).ConfigureAwait(false) is { } compile)
            {
                return Reject(path, $"a regra não compila: {compile}");
            }

            Proposals[path] = new AssistantProposal(path, "value", rule, null, explanation);
            return ("ok", false);
        }

        private (string, bool) ProposeRepetition(JsonElement input)
        {
            var path = Text(input, "target_path");
            var list = Text(input, "source_list_path");
            var explanation = input.TryGetProperty("explanation", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : string.Empty;
            if (!_targets.TryGetValue(path, out var found) || found.Node.Kind != DestinationNodeKind.Complex || !found.Node.IsRepeatable)
            {
                return Reject(path, $"'{path}' não é um bloco repetível da árvore de destino.");
            }

            if (ScopeOf(path, includeSelf: false) is not { } parent)
            {
                return Reject(path, "o bloco fica dentro de outro bloco repetível sem lista ligada: ligue o de fora primeiro.");
            }

            if (parent.ItemScope(list, out _) is null)
            {
                return Reject(path, $"'{list}' não é uma lista (nem objeto) de origem neste escopo.");
            }

            Proposals[path] = new AssistantProposal(path, "repeat", null, list, explanation);
            return ("ok", false);
        }

        private (string, bool) Withdraw(JsonElement input)
        {
            var path = Text(input, "target_path");
            return Proposals.Remove(path) ? ("ok", false) : ("Não havia proposta para esse destino.", true);
        }

        private async Task<(string, bool)> TestAsync(CancellationToken cancellationToken)
        {
            var mapping = MappingPaths.Build(target.Root, Merged());
            var canTest = request.SampleXml is { Length: > 0 };
            var testRequest = canTest
                ? TestRequest(mapping)
                : new DraftTestRequest(request.Schema, mapping, JsonDocument.Parse("{}").RootElement.Clone()) { LookupTables = request.LookupTables };
            var result = await owner._design.TestAsync(testRequest, principal, cancellationToken).ConfigureAwait(false);
            var diagnostics = result.CompileDiagnostics.Concat(canTest ? result.Generation?.Diagnostics ?? [] : [])
                .Take(40)
                .Select(d => $"- [{d.Code}] {d.DestinationXPath} {d.Message}");
            var summary = canTest
                ? $"Gerou: {(result.Generation?.Success == true ? "sim" : "não")}. Igual ao esperado: {result.ExpectedXmlMatches?.ToString() ?? "sem esperado"}."
                : "Só compilação (sem XML de exemplo).";
            var xml = canTest && result.Generation?.Xml is { } generated ? $"\nXML gerado:\n{generated}" : string.Empty;
            return ($"{summary}\nDiagnósticos:\n{string.Join('\n', diagnostics)}{xml}", false);
        }

        /// <summary>
        /// Escopo de origem de um destino: a raiz, ou o item da lista ligada ao bloco
        /// repetível mais interno (proposta desta conversa ou mapeamento atual). Nulo se
        /// algum bloco repetível no caminho ainda não tem lista.
        /// </summary>
        public SourceScope? ScopeOf(string path, bool includeSelf)
        {
            if (!_targets.TryGetValue(path, out var found))
            {
                return null;
            }

            var chain = includeSelf && found.Node.IsRepeatable ? [.. found.Repeats, found.Node] : found.Repeats;
            var scope = _root;
            foreach (var block in chain)
            {
                var list = Proposals.TryGetValue(block.Path, out var p) && p.Kind == "repeat" ? p.SourceListPath
                    : entries.TryGetValue(block.Path, out var entry) ? entry.Collection?.SourceCollectionPath : null;
                if (list is null || scope.ItemScope(list, out _) is not { } item)
                {
                    return null;
                }

                scope = item;
            }

            return scope;
        }

        private string? CheckNode(RuleNode node, SourceScope scope, int depth, ref int count)
        {
            if (++count > MaxRuleNodes || depth > 40)
            {
                return "regra grande demais.";
            }

            switch (node)
            {
                case LiteralNode:
                    return null;
                case FieldReferenceNode field:
                    var visible = field.Scope == FieldScope.Root ? _root : scope;
                    return visible.Has(field.Path) ? null
                        : $"o campo de origem '{field.Path}' não existe {(field.Scope == FieldScope.Root ? "na raiz" : "neste escopo")} (dentro de repetição os caminhos são relativos ao item; use scope root para a raiz).";
                case OperatorNode op:
                    if (!_operators.TryGetValue(op.OperatorName, out var info))
                    {
                        return $"o operador '{op.OperatorName}' não existe no catálogo.";
                    }

                    if (op.Arguments.Count < info.MinArguments || (info.MaxArguments is { } max && op.Arguments.Count > max))
                    {
                        return $"'{op.OperatorName}' recebe {info.MinArguments}..{info.MaxArguments?.ToString() ?? "n"} argumentos, não {op.Arguments.Count}.";
                    }

                    // Sub-regra por item (sum, count, any…): os caminhos dela são relativos ao item da lista.
                    var itemScope = scope;
                    if (info.Parameters.Any(p => p.Kind == "ItemRule"))
                    {
                        var list = op.Arguments.OfType<FieldReferenceNode>().FirstOrDefault();
                        var listScope = list?.Scope == FieldScope.Root ? _root : scope;
                        if (list is not null && listScope.ItemScope(list.Path, out _) is { } item)
                        {
                            itemScope = item;
                        }
                    }

                    foreach (var argument in op.Arguments)
                    {
                        // Com sub-regra por item, o argumento vale se existir no item ou no escopo de fora (a própria lista).
                        var problem = CheckNode(argument, itemScope, depth + 1, ref count);
                        if (problem is not null && !ReferenceEquals(itemScope, scope))
                        {
                            problem = CheckNode(argument, scope, depth + 1, ref count);
                        }

                        if (problem is not null)
                        {
                            return problem;
                        }
                    }

                    return null;
                default:
                    return "tipo de nó desconhecido.";
            }
        }
    }
}
