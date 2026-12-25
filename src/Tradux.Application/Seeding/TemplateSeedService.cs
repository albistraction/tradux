using System.Globalization;
using System.Text.Json;
using Tradux.Application.Layers;
using Tradux.Application.Packaging;
using Tradux.Application.Ports;
using Tradux.Application.Publishing;
using Tradux.Contracts;

namespace Tradux.Application.Seeding;

/// <summary>
/// Manifesto de deploy (ADR-0031): os pacotes de template que o serviço carrega ao subir, cada um
/// na organização que a infra declara. Fica no repositório de deploy, ao lado do compose/Helm:
/// <code>
/// { "templates": [ { "pacote": "itaborai.zip", "organizacao": "org-a" } ] }
/// </code>
/// </summary>
public sealed record SeedManifest
{
    public IReadOnlyList<SeedManifestEntry>? Templates { get; init; }

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    /// <exception cref="CodedArgumentException">JSON inválido ou entrada sem pacote/organização (<see cref="TemplateSeedService.ManifestInvalidCode"/>).</exception>
    public static SeedManifest Parse(string json)
    {
        SeedManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<SeedManifest>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new CodedArgumentException(TemplateSeedService.ManifestInvalidCode,
                $"Manifesto de templates com JSON inválido (linha {(ex.LineNumber + 1)?.ToString(CultureInfo.InvariantCulture) ?? "?"}).");
        }

        var entries = manifest?.Templates ?? [];
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i] is not { Pacote.Length: > 0, Organizacao.Length: > 0 })
            {
                throw new CodedArgumentException(TemplateSeedService.ManifestInvalidCode,
                    $"Manifesto de templates, item {(i + 1).ToString(CultureInfo.InvariantCulture)}: informe \"pacote\" e \"organizacao\".");
            }
        }

        return new SeedManifest { Templates = entries };
    }
}

/// <param name="Pacote">Arquivo do pacote (.zip exportado do editor), relativo à pasta do manifesto.</param>
/// <param name="Organizacao">Organização dona do template neste ambiente (o pacote não decide isso).</param>
/// <param name="Template">Nome do template neste ambiente; nulo = o nome que está no pacote.</param>
/// <param name="Operacao">Operação; nula = a que está no pacote.</param>
/// <param name="Assumir">Template que já existe publicado pela API passa a ter dono seed (ação explícita, auditada).</param>
public sealed record SeedManifestEntry(string? Pacote, string? Organizacao, string? Template = null, string? Operacao = null, bool Assumir = false);

/// <summary>Um pacote já lido do disco, pronto para carregar.</summary>
/// <param name="Source">Nome do arquivo, para as mensagens.</param>
public sealed record SeedItem(string Source, byte[] Package, string OrganizationId, string? TemplateId = null, string? Operation = null, bool TakeOver = false);

public enum SeedStatus
{
    /// <summary>Nova versão publicada pelos gates.</summary>
    Published,

    /// <summary>O pacote já era uma versão publicada: só voltou a ser a ativa (rollback por GitOps).</summary>
    Reactivated,

    /// <summary>O pacote já é a versão ativa: nada a fazer (restart, outra réplica chegou antes).</summary>
    Unchanged,

    Failed,
}

public sealed record SeedOutcome(string Source, string? Template, SeedStatus Status, int? Version, IReadOnlyList<Diagnostic> Diagnostics);

public sealed record SeedReport(IReadOnlyList<SeedOutcome> Items)
{
    public bool Success => Items.All(i => i.Status != SeedStatus.Failed);
}

/// <summary>
/// Carga declarativa dos templates no startup (ADR-0031). Para cada pacote do manifesto:
/// <list type="number">
/// <item>o template passa a ter dono <see cref="TemplateOwner.Seed"/> (se já existir publicado pela
/// API, só com <c>"assumir": true</c>; senão a carga falha com <see cref="OwnedByApiCode"/>);</item>
/// <item>se o conteúdo do pacote (hash) já é a versão ativa, nada muda; se é uma versão antiga, ela é
/// reativada; senão o pacote é importado — sempre pelos mesmos gates da publicação.</item>
/// </list>
/// Idempotente: reiniciar não cria versão, e réplicas subindo juntas publicam uma vez só (a segunda
/// perde a corrida na gravação condicionada e encontra o hash já publicado).
/// </summary>
public sealed class TemplateSeedService(
    ITemplateSnapshotRepository snapshots,
    ITemplateOwnershipStore ownership,
    PackageService packages,
    LayeredTemplateService layered,
    IAuditSink audit)
{
    public const string ManifestInvalidCode = "SEED_MANIFEST_INVALID";
    public const string PackageInvalidCode = "SEED_PACKAGE_INVALID";
    public const string PackageMissingCode = "SEED_PACKAGE_NOT_FOUND";
    public const string DuplicateTemplateCode = "SEED_DUPLICATE_TEMPLATE";
    public const string OwnedByApiCode = "SEED_TEMPLATE_OWNED_BY_API";

    private readonly AuditTrail _audit = new(audit);

    public async Task<SeedReport> ApplyAsync(IReadOnlyList<SeedItem> items, CancellationToken cancellationToken = default)
    {
        var resolved = items.Select(Resolve).ToList();
        var duplicates = resolved.Where(r => r.Key is not null).GroupBy(r => r.Key!.ToString()).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

        var outcomes = new List<SeedOutcome>(items.Count);
        foreach (var (item, key, failure) in resolved)
        {
            if (failure is not null)
            {
                outcomes.Add(new SeedOutcome(item.Source, null, SeedStatus.Failed, null, [failure]));
            }
            else if (duplicates.Contains(key!.ToString()))
            {
                outcomes.Add(Failed(item, key, Diagnostic.Critical(DuplicateTemplateCode,
                    $"O template '{key.TemplateId}' aparece mais de uma vez no manifesto.", "Deixe um pacote por template no manifesto.")));
            }
            else
            {
                outcomes.Add(await ApplyAsync(item, key, cancellationToken).ConfigureAwait(false));
            }
        }

        return new SeedReport(outcomes);
    }

    private static (SeedItem Item, TemplateKey? Key, Diagnostic? Failure) Resolve(SeedItem item)
    {
        try
        {
            var (manifest, _) = PackageArchive.Read(item.Package);
            return (item, new TemplateKey(item.OrganizationId, item.TemplateId ?? manifest.TemplateId, item.Operation ?? manifest.Operation), null);
        }
        catch (Exception ex) when (ex is PackageValidationException or ArgumentException or JsonException or InvalidOperationException)
        {
            var detail = ex is PackageValidationException validation ? string.Join("; ", validation.Problems) : ex.Message;
            return (item, null, Diagnostic.Critical(PackageInvalidCode, $"Pacote '{item.Source}' inválido: {detail}",
                "Use o pacote exportado pelo editor (Exportar pacote), sem alterar o arquivo."));
        }
    }

    private async Task<SeedOutcome> ApplyAsync(SeedItem item, TemplateKey key, CancellationToken cancellationToken)
    {
        if (await ClaimAsync(item, key, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return Failed(item, key, refused);
        }

        var hash = PackageArchive.Read(item.Package).Manifest.SnapshotContentHash;
        if (await ExistingAsync(key, hash, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return existing;
        }

        var import = await packages.ImportAsync(item.Package, key, TemplateOwnership.SeedActor, cancellationToken).ConfigureAwait(false);
        if (import.Success)
        {
            return new SeedOutcome(item.Source, key.TemplateId, SeedStatus.Published, import.SnapshotVersion, []);
        }

        // Outra réplica publicou o mesmo pacote no meio: o hash já está lá.
        if (import.Diagnostics.Any(d => d.Code == PublicationResult.ConcurrentChangeCode)
            && await ExistingAsync(key, hash, cancellationToken).ConfigureAwait(false) is { } raced)
        {
            return raced;
        }

        return new SeedOutcome(item.Source, key.TemplateId, SeedStatus.Failed, import.SnapshotVersion, import.Diagnostics);

        async Task<SeedOutcome?> ExistingAsync(TemplateKey target, string contentHash, CancellationToken token)
        {
            var versions = await snapshots.ListVersionsAsync(target, token).ConfigureAwait(false);
            if (versions.FirstOrDefault(v => v.ContentHash == contentHash) is not { } match)
            {
                return null;
            }

            var active = await snapshots.GetActiveVersionAsync(target, token).ConfigureAwait(false);
            if (match.Version == active)
            {
                return new SeedOutcome(item.Source, target.TemplateId, SeedStatus.Unchanged, match.Version, []);
            }

            var rollback = await layered.RollbackAsync(target, match.Version, TemplateOwnership.SeedActor, token).ConfigureAwait(false);
            return rollback.Success
                ? new SeedOutcome(item.Source, target.TemplateId, SeedStatus.Reactivated, match.Version, [])
                : Failed(item, target, Diagnostic.Critical(rollback.Code ?? LayeredTemplateService.RollbackFailedCode, rollback.Error ?? "Rollback recusado."));
        }
    }

    /// <summary>Passa o template para dono seed; nula se pode carregar, senão a recusa.</summary>
    private async Task<Diagnostic?> ClaimAsync(SeedItem item, TemplateKey key, CancellationToken cancellationToken)
    {
        if (await ownership.GetAsync(key, cancellationToken).ConfigureAwait(false) == TemplateOwner.Seed)
        {
            return null;
        }

        var published = (await snapshots.ListVersionsAsync(key, cancellationToken).ConfigureAwait(false)).Count > 0;
        if (published && !item.TakeOver)
        {
            return Diagnostic.Critical(OwnedByApiCode,
                $"O template '{key.TemplateId}' já é publicado pela API nesta organização: o manifesto não o assume sozinho.",
                "Para o repositório de deploy passar a ser a fonte da verdade dele, marque \"assumir\": true neste item do manifesto; ou use outro nome em \"template\".");
        }

        await ownership.SetAsync(key, TemplateOwner.Seed, TemplateOwnership.SeedActor, cancellationToken).ConfigureAwait(false);
        await _audit.RecordAsync(key, TemplateOwnership.SeedActor, "template.owner", AuditTrail.Success,
            new() { ["from"] = "api", ["to"] = "seed", ["source"] = item.Source }, cancellationToken).ConfigureAwait(false);
        return null;
    }

    private static SeedOutcome Failed(SeedItem item, TemplateKey key, Diagnostic diagnostic) =>
        new(item.Source, key.TemplateId, SeedStatus.Failed, null, [diagnostic]);
}

/// <summary>Troca explícita do dono de um template (ADR-0031), auditada.</summary>
public sealed class TemplateOwnershipService(ITemplateOwnershipStore store, IAuditSink audit)
{
    private readonly AuditTrail _audit = new(audit);

    public Task<TemplateOwner> GetAsync(TemplateKey key, CancellationToken cancellationToken = default) => store.GetAsync(key, cancellationToken);

    public async Task ChangeAsync(TemplateKey key, TemplateOwner owner, string actor, CancellationToken cancellationToken = default)
    {
        var current = await store.GetAsync(key, cancellationToken).ConfigureAwait(false);
        if (current == owner)
        {
            return;
        }

        await store.SetAsync(key, owner, actor, cancellationToken).ConfigureAwait(false);
        await _audit.RecordAsync(key, actor, "template.owner", AuditTrail.Success,
            new() { ["from"] = Name(current), ["to"] = Name(owner) }, cancellationToken).ConfigureAwait(false);
    }

    public static string Name(TemplateOwner owner) => owner == TemplateOwner.Seed ? "seed" : "api";
}
