using Tradux.Domain.Mapping;

namespace Tradux.Contracts.Design;

// Assistente de mapeamento (ADR-0028): o editor manda o rascunho e um pedido;
// o serviço consulta o Claude com a chave do usuário e devolve PROPOSTAS
// validadas. Nada é aplicado nem gravado — quem aplica é o autor, no editor.

/// <summary>
/// Pedido ao assistente. <see cref="Mode"/>: <c>pending</c> (mapear os obrigatórios
/// pendentes), <c>field</c> (propor para <see cref="TargetPath"/>) ou <c>ask</c>
/// (pedido livre em <see cref="Instruction"/>). <see cref="SampleXml"/> e
/// <see cref="ExpectedXml"/> só vêm quando o autor optou por enviá-los (dados fiscais).
/// </summary>
public sealed record AssistantRequest(SchemaUpload Schema, MappingTemplate Mapping, SchemaUpload SourceSchema)
{
    public string Mode { get; init; } = "pending";

    public string? TargetPath { get; init; }

    public string? Instruction { get; init; }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LookupTables { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>();

    /// <summary>XML de exemplo (opt-in): enviado à Anthropic e usado para testar as propostas.</summary>
    public string? SampleXml { get; init; }

    /// <summary>XML esperado (opt-in, só com <see cref="SampleXml"/>).</summary>
    public string? ExpectedXml { get; init; }

    public IReadOnlyDictionary<string, string>? Parameters { get; init; }

    public DateTimeOffset? Now { get; init; }
}

/// <summary>
/// Proposta validada no servidor: o destino existe, os campos de origem existem no
/// escopo, os operadores existem com a aridade certa e a regra compila.
/// <see cref="Kind"/>: <c>value</c> (campo simples, regra em <see cref="Value"/>) ou
/// <c>repeat</c> (bloco repetível ligado à lista <see cref="SourceListPath"/>).
/// </summary>
public sealed record AssistantProposal(string TargetPath, string Kind, RuleNode? Value, string? SourceListPath, string Explanation);

/// <summary>Proposta do modelo recusada pela validação (o modelo recebeu o motivo e pôde corrigir).</summary>
public sealed record AssistantRejection(string TargetPath, string Reason);

public sealed record AssistantUsage(long InputTokens, long OutputTokens, long CacheReadInputTokens, long CacheCreationInputTokens, int ModelCalls);

/// <summary>
/// Resposta do assistente. <see cref="ProposedMapping"/> é o mapeamento atual com as
/// propostas aplicadas (o editor compara e deixa o autor escolher quais aceitar).
/// <see cref="Test"/> só existe quando o XML de exemplo foi enviado.
/// <see cref="Truncated"/>: o limite de chamadas acabou antes do modelo terminar.
/// </summary>
public sealed record AssistantResult(
    string Message,
    IReadOnlyList<AssistantProposal> Proposals,
    IReadOnlyList<AssistantRejection> Rejected,
    MappingTemplate ProposedMapping,
    DraftTestResult? Test,
    AssistantUsage Usage,
    bool Truncated);
