using System.Text.Json;

namespace Tradux.Application.Assistant;

/// <summary>
/// Porta para o modelo de linguagem do assistente (ADR-0028). A implementação vive em
/// <c>Tradux.Infrastructure.Anthropic</c> — Application, Domain e Engine não fazem rede.
/// A conversa guarda o histórico do lado do adaptador (só acrescenta, nunca reescreve).
/// </summary>
public interface IAssistantModel
{
    IAssistantConversation Start(AssistantConversationOptions options);
}

/// <param name="ApiKey">Chave da API do usuário — usada só nesta conversa; nunca gravada nem logada.</param>
/// <param name="SystemBlocks">Blocos do prompt de sistema, do mais estável ao mais variável (cada um vira ponto de cache).</param>
public sealed record AssistantConversationOptions(
    string ApiKey,
    IReadOnlyList<string> SystemBlocks,
    IReadOnlyList<AssistantToolSpec> Tools,
    int MaxTokens = 16000);

public sealed record AssistantToolSpec(string Name, string Description, JsonElement InputSchema);

public interface IAssistantConversation
{
    /// <summary>Envia o próximo turno do usuário (texto ou resultados de ferramenta) e devolve a resposta do modelo.</summary>
    /// <exception cref="AssistantModelException">Chave recusada, limite de uso, indisponibilidade ou recusa do modelo.</exception>
    Task<AssistantReply> SendAsync(IReadOnlyList<AssistantInput> inputs, CancellationToken cancellationToken);
}

public abstract record AssistantInput;

public sealed record AssistantUserText(string Text) : AssistantInput;

public sealed record AssistantToolResult(string ToolUseId, string Content, bool IsError) : AssistantInput;

public sealed record AssistantToolCall(string Id, string Name, JsonElement Input);

/// <param name="StopReason"><c>end_turn</c>, <c>tool_use</c>, <c>max_tokens</c>, <c>refusal</c>…</param>
public sealed record AssistantReply(
    string Text,
    IReadOnlyList<AssistantToolCall> ToolCalls,
    string StopReason,
    long InputTokens,
    long OutputTokens,
    long CacheReadInputTokens,
    long CacheCreationInputTokens);

public enum AssistantFailure
{
    /// <summary>Chave ausente, inválida ou sem permissão.</summary>
    Unauthorized,

    /// <summary>Limite de uso ou de crédito da conta do usuário.</summary>
    RateLimited,

    /// <summary>Serviço do modelo indisponível ou sem resposta a tempo.</summary>
    Unavailable,

    /// <summary>Pedido recusado pelo modelo ou pela API (conteúdo, tamanho).</summary>
    Rejected,
}

/// <summary>Falha ao falar com o modelo; a mensagem é segura para mostrar ao autor (nunca contém a chave).</summary>
public sealed class AssistantModelException(AssistantFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public AssistantFailure Failure { get; } = failure;
}
