using Microsoft.Extensions.Diagnostics.HealthChecks;
using Tradux.Application;
using Tradux.Application.Packaging;
using Tradux.Application.Seeding;

namespace Tradux.Api;

/// <summary>
/// Modo da instância (ADR-0031), em <c>Tradux:Mode</c>. Mesma imagem, dois papéis:
/// <list type="bullet">
/// <item><see cref="Authoring"/> (padrão): tudo — editor (rotas de desenho), publicação, rollback,
/// pacotes, camadas, tabelas de referência e conversão;</item>
/// <item><see cref="Runtime"/>: só converte e consulta versões. Os templates chegam pelo manifesto
/// de deploy (<c>Tradux:Seed:Manifest</c>) — nenhuma rota muda template.</item>
/// </list>
/// </summary>
public enum DeploymentMode
{
    Authoring,
    Runtime,
}

public static class Deployment
{
    public const string ModeKey = "Tradux:Mode";

    /// <exception cref="InvalidOperationException">Valor desconhecido (falha ao subir, nunca um modo adivinhado).</exception>
    public static DeploymentMode Mode(IConfiguration configuration)
    {
        var value = configuration[ModeKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return DeploymentMode.Authoring;
        }

        return Enum.TryParse<DeploymentMode>(value, ignoreCase: true, out var mode) && Enum.IsDefined(mode)
            ? mode
            : throw new InvalidOperationException($"'{ModeKey}' = '{value}': use 'Authoring' ou 'Runtime'.");
    }
}

/// <summary>Carga declarativa (ADR-0031): caminho do manifesto <c>templates.json</c>; nulo = sem carga.</summary>
public sealed class SeedOptions
{
    public const string SectionName = "Tradux:Seed";

    public string? Manifest { get; set; }

    /// <summary>Espera entre tentativas quando o MongoDB não responde.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>Resultado da carga, lido pela verificação de prontidão.</summary>
public sealed class SeedState
{
    private volatile SeedSnapshot _current = new(SeedPhase.Pending, null, null);

    public SeedSnapshot Current => _current;

    internal void Set(SeedPhase phase, SeedReport? report = null, string? problem = null) => _current = new(phase, report, problem);
}

public enum SeedPhase
{
    Pending,
    NotConfigured,
    Done,
    Failed,
}

public sealed record SeedSnapshot(SeedPhase Phase, SeedReport? Report, string? Problem);

/// <summary>
/// Lê o manifesto e os pacotes do disco (volume, ConfigMap ou pasta baixada de um bucket por um
/// initContainer) e chama <see cref="TemplateSeedService"/>. MongoDB fora do ar = nova tentativa;
/// pacote reprovado = a instância nunca fica pronta (<c>/health/ready</c> diz o motivo), em vez de
/// servir um template pela metade.
/// </summary>
internal sealed class TemplateSeedHostedService(
    SeedOptions options, SeedState state, TemplateSeedService seeding, ILogger<TemplateSeedHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(options.Manifest))
        {
            state.Set(SeedPhase.NotConfigured);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var report = await seeding.ApplyAsync(ReadItems(options.Manifest), stoppingToken);
                foreach (var item in report.Items)
                {
                    if (item.Status == SeedStatus.Failed)
                    {
                        foreach (var diagnostic in item.Diagnostics)
                        {
                            logger.LogError("Carga de templates: {Source} ({Template}) reprovado — {Code}: {Message}", item.Source, item.Template, diagnostic.Code, diagnostic.Message);
                        }
                    }
                    else
                    {
                        logger.LogInformation("Carga de templates: {Source} ({Template}) {Status}, versão {Version}.", item.Source, item.Template, item.Status, item.Version);
                    }
                }

                state.Set(report.Success ? SeedPhase.Done : SeedPhase.Failed, report);
                return;
            }
            catch (CodedArgumentException ex)
            {
                // Manifesto inválido: não adianta tentar de novo até alguém corrigir o arquivo.
                logger.LogError("Carga de templates: {Code}: {Message}", ex.Code, ex.Message);
                state.Set(SeedPhase.Failed, problem: $"{ex.Code}: {ex.Message}");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Carga de templates adiada ({Error}); nova tentativa em {Delay}.", ex.GetType().Name, options.RetryDelay);
                await Task.Delay(options.RetryDelay, stoppingToken);
            }
        }
    }

    /// <exception cref="CodedArgumentException">Manifesto ausente ou inválido.</exception>
    internal static IReadOnlyList<SeedItem> ReadItems(string manifestPath)
    {
        var path = Path.GetFullPath(manifestPath);
        if (!File.Exists(path))
        {
            throw new CodedArgumentException(TemplateSeedService.ManifestInvalidCode, $"Manifesto de templates não encontrado: '{manifestPath}'.");
        }

        var folder = Path.GetDirectoryName(path)!;
        var manifest = SeedManifest.Parse(File.ReadAllText(path));
        var limit = new PackageLimits().MaxTotalBytes;
        var items = new List<SeedItem>();
        foreach (var entry in manifest.Templates ?? [])
        {
            // O pacote fica na pasta do manifesto (ou abaixo dela): nada de "../" para fora.
            var package = Path.GetFullPath(Path.Combine(folder, entry.Pacote!));
            var inside = package.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            if (!inside || !File.Exists(package) || new FileInfo(package).Length > limit)
            {
                var reason = !inside ? "fora da pasta do manifesto" : !File.Exists(package) ? "não encontrado" : "maior que o limite de pacote";
                throw new CodedArgumentException(TemplateSeedService.PackageMissingCode, $"Pacote '{entry.Pacote}' {reason}.");
            }

            items.Add(new SeedItem(entry.Pacote!, File.ReadAllBytes(package), entry.Organizacao!, entry.Template, entry.Operacao, entry.Assumir));
        }

        return items;
    }
}

/// <summary>Pronto só depois da carga do manifesto (ou sem manifesto); reprovada = não pronto, com o motivo.</summary>
internal sealed class SeedReadinessCheck(SeedState state) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var current = state.Current;
        return Task.FromResult(current.Phase switch
        {
            SeedPhase.Done or SeedPhase.NotConfigured => HealthCheckResult.Healthy(),
            SeedPhase.Pending => HealthCheckResult.Unhealthy("Carregando os templates do manifesto."),
            _ => HealthCheckResult.Unhealthy(current.Problem ?? string.Join("; ", (current.Report?.Items ?? [])
                .Where(i => i.Status == SeedStatus.Failed)
                .Select(i => $"{i.Source}: {string.Join(", ", i.Diagnostics.Select(d => d.Code).Distinct())}"))),
        });
    }
}
