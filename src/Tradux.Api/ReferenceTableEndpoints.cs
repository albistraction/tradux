using Microsoft.AspNetCore.Http.HttpResults;
using Tradux.Application.ReferenceData;
using Tradux.Application.Security;
using Tradux.Contracts.ReferenceData;

namespace Tradux.Api;

/// <summary>
/// Tabelas de referência da organização (ADR-0027) — a organização vem da credencial, como em
/// <c>/v1/templates</c>; tabela de outra organização é 404. Só transporte: toda regra
/// (validação, versionamento, importação, fixação, republicação pelos gates) está em
/// <see cref="ReferenceTableService"/>. Permissões existentes: leitura = <c>template.read</c>,
/// escrita/importação/arquivamento = <c>template.edit</c>, republicação = <c>template.publish</c>.
/// </summary>
public static class ReferenceTableEndpoints
{
    public static IEndpointRouteBuilder MapTraduxReferenceTableEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/reference-tables").WithTags("Tabelas de referência").RequireCors(DesignEndpoints.CorsPolicy);

        group.MapGet("", ListAsync)
            .RequirePermission(Permissions.TemplateRead)
            .WithName("ListReferenceTables")
            .WithSummary("Tabelas de referência da organização (versão vigente de cada uma, sem as linhas).");

        group.MapGet("/{name}", GetAsync)
            .RequirePermission(Permissions.TemplateRead)
            .WithName("GetReferenceTable")
            .WithSummary("Conteúdo da versão vigente (ou `?version=N`) e os templates que dependem da tabela.")
            .WithDescription("`dependents` lista as versões ativas que fixam a tabela; `upToDate` falso = fixam uma versão anterior (republique para atualizar).");

        group.MapGet("/{name}/versions", ListVersionsAsync)
            .RequirePermission(Permissions.TemplateRead)
            .WithName("ListReferenceTableVersions")
            .WithSummary("Histórico de versões da tabela, da mais recente para a mais antiga.");

        group.MapPut("/{name}", SaveAsync)
            .RequirePermission(Permissions.TemplateEdit)
            .WithBodyLimit(BodyLimitKind.ReferenceTable)
            .WithName("SaveReferenceTable")
            .WithSummary("Grava a tabela inteira como nova versão: `{columns:[...], rows:[[...]]}`; a primeira coluna é a chave (única).")
            .WithDescription("Conteúdo idêntico ao vigente não cria versão (`created` falso). Templates só passam a usar a nova versão quando republicados.");

        // Sem .Accepts(): a restrição de tipo responderia 415 antes da autorização.
        group.MapPost("/{name}/import", ImportAsync)
            .RequirePermission(Permissions.TemplateEdit)
            .WithBodyLimit(BodyLimitKind.ReferenceTable)
            .WithName("ImportReferenceTable")
            .WithSummary("Importa CSV (`text/csv`, UTF-8, cabeçalho = colunas) ou JSON (`application/json`) como nova versão.")
            .WithDescription("CSV: `?delimiter=;` ou `?delimiter=,` (padrão: detecta pelo cabeçalho); campos entre aspas, `\"\"` = aspas literal; célula vazia = nulo.");

        group.MapDelete("/{name}", ArchiveAsync)
            .RequirePermission(Permissions.TemplateEdit)
            .WithName("ArchiveReferenceTable")
            .WithSummary("Arquiva a tabela — recusado (409) enquanto alguma versão ativa de template a usa.");

        group.MapPost("/{name}/republish", RepublishAsync)
            .RequirePermission(Permissions.TemplatePublish)
            .WithName("RepublishReferenceTableDependents")
            .WithSummary("Republica, pelos gates de publicação, os templates que fixam uma versão anterior da tabela.")
            .WithDescription("`?dryRun=true`: só avalia (gates completos, nada gravado). Gate reprovado nunca troca a versão ativa; o resultado vem por template.");

        return app;
    }

    private static async Task<Ok<IReadOnlyList<ReferenceTableInfo>>> ListAsync(HttpContext http, ReferenceTableService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.ListAsync(http.Principal().OrganizationId, cancellationToken));

    private static async Task<Results<Ok<ReferenceTableContent>, NotFound, ProblemHttpResult>> GetAsync(
        string name, HttpContext http, ReferenceTableService service, CancellationToken cancellationToken, int? version = null)
    {
        try
        {
            return await service.GetAsync(http.Principal().OrganizationId, name, version, cancellationToken) is { } table
                ? TypedResults.Ok(table)
                : TypedResults.NotFound();
        }
        catch (ArgumentException ex)
        {
            return TemplateRequests.Bad(ex.Message);
        }
    }

    private static async Task<Results<Ok<IReadOnlyList<ReferenceTableInfo>>, NotFound, ProblemHttpResult>> ListVersionsAsync(
        string name, HttpContext http, ReferenceTableService service, CancellationToken cancellationToken)
    {
        try
        {
            return await service.ListVersionsAsync(http.Principal().OrganizationId, name, cancellationToken) is { } versions
                ? TypedResults.Ok(versions)
                : TypedResults.NotFound();
        }
        catch (ArgumentException ex)
        {
            return TemplateRequests.Bad(ex.Message);
        }
    }

    private static async Task<Results<Ok<ReferenceTableSaveResult>, ProblemHttpResult>> SaveAsync(
        string name, ReferenceTableBody body, HttpContext http, ReferenceTableService service, CancellationToken cancellationToken)
    {
        var principal = http.Principal();
        try
        {
            return TypedResults.Ok(await service.SaveAsync(principal.OrganizationId, name, body, principal.Actor, cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return TemplateRequests.Bad(ex.Message);
        }
    }

    private static async Task<Results<Ok<ReferenceTableSaveResult>, ProblemHttpResult>> ImportAsync(
        string name, HttpContext http, ReferenceTableService service, CancellationToken cancellationToken, string? delimiter = null)
    {
        var mediaType = http.Request.ContentType?.Split(';')[0].Trim().ToLowerInvariant();
        var format = mediaType switch
        {
            "text/csv" or "application/csv" or "text/plain" => ReferenceTableService.SourceCsv,
            "application/json" => ReferenceTableService.SourceJson,
            _ => null,
        };
        if (format is null)
        {
            return TemplateRequests.Bad("Envie a tabela como text/csv (CSV UTF-8 com cabeçalho) ou application/json ({columns, rows}).");
        }

        char? separator = delimiter switch
        {
            null or "" => null,
            ";" => ';',
            "," => ',',
            _ => '\0',
        };
        if (separator == '\0')
        {
            return TemplateRequests.Bad("delimiter: ';' ou ','.");
        }

        using var buffer = new MemoryStream();
        await http.Request.Body.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length == 0)
        {
            return TemplateRequests.Bad("Envie o conteúdo da tabela no corpo.");
        }

        var principal = http.Principal();
        try
        {
            return TypedResults.Ok(await service.ImportAsync(principal.OrganizationId, name, buffer.ToArray(), format, separator, principal.Actor, cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return TemplateRequests.Bad(ex.Message);
        }
    }

    private static async Task<Results<NoContent, NotFound, Conflict<ReferenceTableArchiveResult>, ProblemHttpResult>> ArchiveAsync(
        string name, HttpContext http, ReferenceTableService service, CancellationToken cancellationToken)
    {
        var principal = http.Principal();
        ReferenceTableArchiveResult result;
        try
        {
            result = await service.ArchiveAsync(principal.OrganizationId, name, principal.Actor, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return TemplateRequests.Bad(ex.Message);
        }

        if (!result.Found)
        {
            return TypedResults.NotFound();
        }

        return result.Archived ? TypedResults.NoContent() : TypedResults.Conflict(result);
    }

    private static async Task<Results<Ok<ReferenceTableRepublishResult>, NotFound, ProblemHttpResult>> RepublishAsync(
        string name, HttpContext http, ReferenceTableService service, CancellationToken cancellationToken, bool dryRun = false)
    {
        var principal = http.Principal();
        try
        {
            return await service.RepublishAsync(principal.OrganizationId, name, principal.Actor, dryRun, cancellationToken) is { } result
                ? TypedResults.Ok(result)
                : TypedResults.NotFound();
        }
        catch (ArgumentException ex)
        {
            return TemplateRequests.Bad(ex.Message);
        }
    }
}
