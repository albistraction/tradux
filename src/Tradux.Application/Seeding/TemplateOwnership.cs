using Tradux.Application.Ports;
using Tradux.Contracts;

namespace Tradux.Application.Seeding;

/// <summary>
/// Regra do dono único (ADR-0031): template de dono <see cref="TemplateOwner.Seed"/> só muda de versão
/// pela carga do manifesto (ator <see cref="SeedActor"/>). Publicar, importar ou reativar versão dele
/// por qualquer outro caminho é recusado com <see cref="ManagedBySeedCode"/> — senão o próximo
/// restart desfaria a mudança em silêncio.
/// </summary>
public static class TemplateOwnership
{
    /// <summary>Ator de sistema da carga do manifesto: aparece na auditoria como qualquer ator.</summary>
    public const string SeedActor = "system:seed";

    public const string ManagedBySeedCode = "TEMPLATE_MANAGED_BY_SEED";

    /// <summary>Nula se <paramref name="actor"/> pode mudar a versão ativa de <paramref name="key"/>; senão, a recusa.</summary>
    public static async Task<Diagnostic?> CheckChangeAsync(ITemplateOwnershipStore? store, TemplateKey key, string actor, CancellationToken cancellationToken)
    {
        if (store is null || actor == SeedActor)
        {
            return null;
        }

        return await store.GetAsync(key, cancellationToken).ConfigureAwait(false) == TemplateOwner.Seed
            ? ManagedBySeed(key)
            : null;
    }

    public static Diagnostic ManagedBySeed(TemplateKey key) => Diagnostic.Critical(ManagedBySeedCode,
        $"O template '{key.TemplateId}' é carregado do manifesto de deploy (dono: seed): a versão dele só muda pelo pacote no repositório.",
        "Exporte o pacote da nova versão, troque o arquivo no repositório de deploy e reimplante; para voltar a publicar pela API, passe o dono para 'api'.");
}
