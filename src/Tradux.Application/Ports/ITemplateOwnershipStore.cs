namespace Tradux.Application.Ports;

/// <summary>
/// Quem é a fonte da verdade de um template (ADR-0031). Cada template tem um dono só:
/// <see cref="Api"/> (publicação e rollback pela API/editor — o padrão, também de todo template
/// sem registro) ou <see cref="Seed"/> (carregado no startup a partir do manifesto de deploy,
/// versionado no Git: a API recusa publicar ou reativar versão dele).
/// </summary>
public enum TemplateOwner
{
    Api,
    Seed,
}

/// <summary>Dono de cada template (ADR-0031); ausência de registro = <see cref="TemplateOwner.Api"/>.</summary>
public interface ITemplateOwnershipStore
{
    Task<TemplateOwner> GetAsync(TemplateKey key, CancellationToken cancellationToken = default);

    /// <summary>Grava o dono (idempotente: gravar o mesmo dono de novo não muda nada).</summary>
    Task SetAsync(TemplateKey key, TemplateOwner owner, string actor, CancellationToken cancellationToken = default);
}
