using Microsoft.AspNetCore.Http.HttpResults;
using Tradux.Application.Assistant;
using Tradux.Application.Security;
using Tradux.Contracts.Design;

namespace Tradux.Api;

/// <summary>
/// Assistente de mapeamento com o Claude (ADR-0028). A chave da API da Anthropic é do
/// usuário e vem no cabeçalho <see cref="KeyHeader"/> a cada pedido: o serviço a usa só
/// nesta chamada, nunca a grava nem a loga. Devolve propostas validadas; nada é aplicado.
/// </summary>
public static class AssistantEndpoints
{
    public const string KeyHeader = "X-Anthropic-Api-Key";

    public static IEndpointRouteBuilder MapTraduxAssistantEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/design/assistant").WithTags("Design").RequireCors(DesignEndpoints.CorsPolicy).WithBodyLimit(BodyLimitKind.Design);

        group.MapGet("", (MappingAssistantService service) => TypedResults.Ok(new { available = service.Available }))
            .RequirePermission(Permissions.AssistantUse)
            .WithName("AssistantStatus")
            .WithSummary("Se o assistente está ligado neste servidor.");

        group.MapPost("", RunAsync)
            .RequirePermission(Permissions.AssistantUse)
            .WithName("RunAssistant")
            .WithSummary("Pede ao Claude propostas de mapeamento para o rascunho (chave do usuário no cabeçalho X-Anthropic-Api-Key).")
            .WithDescription(
                "200: propostas validadas (destino e origem existentes, operadores do catálogo, regra que compila) e o mapeamento com elas aplicadas — " +
                "nada é gravado. 400: pedido incompleto. 401/429/502 vindos da Anthropic viram 422 com a explicação. 503: assistente desligado.");

        return app;
    }

    private static async Task<Results<Ok<AssistantResult>, ProblemHttpResult>> RunAsync(
        AssistantRequest request, MappingAssistantService service, HttpContext http, CancellationToken cancellationToken)
    {
        if (!service.Available)
        {
            return TypedResults.Problem("O assistente está desligado neste servidor (Assistant:Enabled).", statusCode: StatusCodes.Status503ServiceUnavailable, title: "Assistente indisponível");
        }

        var key = http.Request.Headers[KeyHeader].ToString();
        try
        {
            return TypedResults.Ok(await service.RunAsync(request, key, http.Principal(), cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "Pedido ao assistente inválido");
        }
        catch (AssistantModelException ex)
        {
            return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Failure switch
            {
                AssistantFailure.Unauthorized => "Chave da Anthropic recusada",
                AssistantFailure.RateLimited => "Limite de uso da Anthropic",
                AssistantFailure.Rejected => "Pedido recusado pela Anthropic",
                _ => "Anthropic indisponível",
            });
        }
    }
}
