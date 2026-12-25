using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using Tradux.Application.Assistant;

namespace Tradux.Infrastructure.Anthropic;

/// <summary>
/// Adaptador do assistente para a API da Anthropic (ADR-0028), com o SDK oficial.
/// A chave é a do usuário, recebida por pedido: vive só no cliente desta conversa,
/// nunca é gravada nem logada. Modelo Claude Opus 5.5 com pensamento adaptativo; os
/// blocos de sistema e as ferramentas são marcados para cache de prompt; recusas são
/// reatendidas pelo modelo de reserva do servidor (fallback padrão).
/// </summary>
public sealed class AnthropicAssistantModel(AnthropicAssistantOptions? options = null) : IAssistantModel
{
    private readonly AnthropicAssistantOptions _options = options ?? new AnthropicAssistantOptions();

    public IAssistantConversation Start(AssistantConversationOptions options) => new Conversation(_options, options);

    private sealed class Conversation(AnthropicAssistantOptions settings, AssistantConversationOptions options) : IAssistantConversation
    {
        private readonly AnthropicClient _client = new()
        {
            ApiKey = options.ApiKey,
            Timeout = settings.Timeout,
            MaxRetries = 2,
        };

        private readonly List<BetaMessageParam> _messages = [];

        private readonly List<BetaToolUnion> _tools = [.. options.Tools.Select((tool, i) => (BetaToolUnion)new BetaTool
        {
            Name = tool.Name,
            Description = tool.Description,
            InputSchema = Schema(tool.InputSchema),
            CacheControl = i == options.Tools.Count - 1 ? new BetaCacheControlEphemeral() : null,
        })];

        private readonly List<BetaTextBlockParam> _system = [.. options.SystemBlocks.Select(text => new BetaTextBlockParam
        {
            Text = text,
            CacheControl = new BetaCacheControlEphemeral(),
        })];

        private static InputSchema Schema(JsonElement schema)
        {
            var properties = new Dictionary<string, JsonElement>();
            if (schema.TryGetProperty("properties", out var props))
            {
                foreach (var property in props.EnumerateObject())
                {
                    properties[property.Name] = property.Value.Clone();
                }
            }

            var required = schema.TryGetProperty("required", out var req) ? req.EnumerateArray().Select(r => r.GetString()!).ToList() : [];
            return new InputSchema { Properties = properties, Required = required };
        }

        public async Task<AssistantReply> SendAsync(IReadOnlyList<AssistantInput> inputs, CancellationToken cancellationToken)
        {
            List<BetaContentBlockParam> user = [];
            foreach (var input in inputs)
            {
                switch (input)
                {
                    case AssistantUserText said:
                        user.Add(new BetaTextBlockParam { Text = said.Text });
                        break;
                    case AssistantToolResult result:
                        user.Add(new BetaToolResultBlockParam { ToolUseID = result.ToolUseId, Content = result.Content, IsError = result.IsError });
                        break;
                }
            }

            _messages.Add(new BetaUserMessageParam { Content = user });

            BetaMessage response;
            try
            {
                response = await _client.Beta.Messages.Create(new MessageCreateParams
                {
                    Model = settings.Model,
                    MaxTokens = options.MaxTokens,
                    Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                    Fallbacks = new Default(),
                    Thinking = new BetaThinkingConfigAdaptive(),
                    OutputConfig = new BetaOutputConfig { Effort = Effort.High },
                    System = _system,
                    Tools = _tools,
                    Messages = _messages,
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AssistantModelException(AssistantFailure.Unavailable, "A API da Anthropic não respondeu a tempo. Tente de novo.");
            }
            catch (AnthropicApiException ex)
            {
                throw Translate(ex);
            }
            catch (HttpRequestException ex)
            {
                throw new AssistantModelException(AssistantFailure.Unavailable, "Não foi possível falar com a API da Anthropic a partir do servidor.", ex);
            }

            // Ecoa a resposta inteira no histórico (só acrescenta): pensamento e reserva preservados.
            List<BetaContentBlockParam> echo = [];
            var text = new List<string>();
            var calls = new List<AssistantToolCall>();
            foreach (var block in response.Content)
            {
                if (block.TryPickText(out var t))
                {
                    echo.Add(new BetaTextBlockParam { Text = t.Text });
                    text.Add(t.Text);
                }
                else if (block.TryPickThinking(out var thinking))
                {
                    echo.Add(new BetaThinkingBlockParam { Thinking = thinking.Thinking, Signature = thinking.Signature });
                }
                else if (block.TryPickRedactedThinking(out var redacted))
                {
                    echo.Add(new BetaRedactedThinkingBlockParam { Data = redacted.Data });
                }
                else if (block.TryPickToolUse(out var use))
                {
                    echo.Add(new BetaToolUseBlockParam { ID = use.ID, Name = use.Name, Input = use.Input });
                    calls.Add(new AssistantToolCall(use.ID, use.Name, JsonSerializer.SerializeToElement(use.Input)));
                }
                else if (block.TryPickFallback(out var fallback))
                {
                    echo.Add(new BetaFallbackBlockParam { From = new BetaFallbackInfoParam { Model = fallback.From.Model }, To = new BetaFallbackInfoParam { Model = fallback.To.Model } });
                }
            }

            _messages.Add(new BetaAssistantMessageParam { Content = echo });
            var usage = response.Usage;
            return new AssistantReply(
                string.Join("\n", text),
                calls,
                response.StopReason?.ToString() ?? "end_turn",
                usage.InputTokens,
                usage.OutputTokens,
                usage.CacheReadInputTokens ?? 0,
                usage.CacheCreationInputTokens ?? 0);
        }

        // Mensagens para o autor: nunca repassam o corpo do erro (pode ecoar parte do pedido).
        private static AssistantModelException Translate(AnthropicApiException ex) => ex switch
        {
            AnthropicUnauthorizedException or AnthropicForbiddenException =>
                new(AssistantFailure.Unauthorized, "A chave da API da Anthropic foi recusada. Confira a chave em console.anthropic.com.", ex),
            AnthropicRateLimitException =>
                new(AssistantFailure.RateLimited, "Limite de uso da sua conta na Anthropic atingido. Aguarde um pouco ou confira os créditos.", ex),
            AnthropicBadRequestException =>
                new(AssistantFailure.Rejected, "A API da Anthropic recusou o pedido (tamanho ou formato). Tente um pedido menor.", ex),
            Anthropic5xxException =>
                new(AssistantFailure.Unavailable, "A API da Anthropic está indisponível no momento. Tente de novo em instantes.", ex),
            _ => new(AssistantFailure.Unavailable, "Falha ao falar com a API da Anthropic.", ex),
        };
    }
}

/// <summary>Configuração do adaptador (seção <c>Assistant</c>); a chave nunca fica aqui.</summary>
public sealed class AnthropicAssistantOptions
{
    public const string SectionName = "Assistant";

    /// <summary>Desliga o assistente no servidor (padrão: ligado; cada usuário traz a própria chave).</summary>
    public bool Enabled { get; init; } = true;

    public string Model { get; init; } = "claude-opus-5-5";

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);
}
