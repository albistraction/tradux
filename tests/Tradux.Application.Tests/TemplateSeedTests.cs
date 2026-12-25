using Tradux.Application.Ports;
using Tradux.Application.Seeding;
using Tradux.Tests.Shared;

namespace Tradux.Application.Tests;

/// <summary>
/// ADR-0031: o template vira artefato. O autor exporta o pacote num ambiente de autoria; o ambiente
/// de produção carrega o pacote do manifesto de deploy, pelos mesmos gates, e a partir daí a versão
/// daquele template só muda pelo manifesto (dono seed).
/// </summary>
public class TemplateSeedTests
{
    private static readonly TemplateKey Key = new(SnapshotFixtures.Organization, "dps", SnapshotFixtures.Operation);

    /// <summary>Pacotes das versões 1 e 2 exportados de um ambiente de autoria.</summary>
    private static async Task<(byte[] V1, byte[] V2)> AuthoredPackagesAsync()
    {
        var authoring = new TestServices();
        await authoring.PublishAsync(Key, SnapshotFixtures.SimpleDps(), SnapshotFixtures.DpsScenarios(), "autor");
        var v1 = (await authoring.Packages.ExportAsync(Key, 1, "autor"))!;
        await authoring.PublishAsync(Key, SnapshotFixtures.SimpleDps(numeroPrefix: "N-"), SnapshotFixtures.ScenariosFor(SnapshotFixtures.SimpleDps(numeroPrefix: "N-")), "autor");
        var v2 = (await authoring.Packages.ExportAsync(Key, 2, "autor"))!;
        return (v1, v2);
    }

    private static SeedItem Item(byte[] package, string source = "dps.traduxpkg", bool takeOver = false) =>
        new(source, package, Key.OrganizationId, TakeOver: takeOver);

    private static string Codes(SeedReport report) =>
        string.Join(", ", report.Items.SelectMany(i => i.Diagnostics).Select(d => $"{d.Code}: {d.Message}"));

    [Fact]
    public async Task Seed_publishes_through_the_gates_and_a_restart_changes_nothing()
    {
        var (v1, _) = await AuthoredPackagesAsync();
        var runtime = new TestServices();

        var first = await runtime.Seeding.ApplyAsync([Item(v1)]);
        Assert.True(first.Success, Codes(first));
        Assert.Equal(SeedStatus.Published, first.Items.Single().Status);
        Assert.Equal(TemplateOwner.Seed, await runtime.Ownership.GetAsync(Key));

        // Restart (ou outra réplica): mesmo manifesto, nenhuma versão nova.
        var restart = await runtime.Seeding.ApplyAsync([Item(v1)]);
        Assert.Equal(SeedStatus.Unchanged, restart.Items.Single().Status);
        Assert.Single(await runtime.Snapshots.ListVersionsAsync(Key));

        // A carga aparece na auditoria com o ator de sistema.
        Assert.Contains(runtime.Audit.Events, e => e.Actor == TemplateOwnership.SeedActor && e.Action == "template.import");
        Assert.Contains(runtime.Audit.Events, e => e.Actor == TemplateOwnership.SeedActor && e.Action == "template.owner");

        // O XML converte com o template carregado.
        var generated = await runtime.Generation.GenerateAsync(new Contracts.GenerateXmlRequest(Key.OrganizationId, Key.TemplateId, Key.Operation, SnapshotFixtures.DpsJson()));
        Assert.True(generated.Success, string.Join(", ", generated.Diagnostics.Select(d => d.Code)));
    }

    [Fact]
    public async Task Template_from_the_manifest_refuses_publication_and_rollback_through_the_api()
    {
        var (v1, v2) = await AuthoredPackagesAsync();
        var runtime = new TestServices();
        Assert.True((await runtime.Seeding.ApplyAsync([Item(v1)])).Success);
        Assert.True((await runtime.Seeding.ApplyAsync([Item(v2)])).Success);

        var publish = await runtime.Publication.PublishAsync(Key, SnapshotFixtures.SimpleDps(numeroPrefix: "X-"), SnapshotFixtures.DpsScenarios(), "autor");
        Assert.False(publish.Success);
        Assert.Equal(TemplateOwnership.ManagedBySeedCode, Assert.Single(publish.Diagnostics).Code);

        var rollback = await runtime.Layered.RollbackAsync(Key, 1, "autor");
        Assert.False(rollback.Success);
        Assert.Equal(TemplateOwnership.ManagedBySeedCode, rollback.Code);

        var import = await runtime.Packages.ImportAsync(v1, Key, "autor");
        Assert.False(import.Success);
        Assert.Contains(import.Diagnostics, d => d.Code == TemplateOwnership.ManagedBySeedCode);
        Assert.Equal(2, await runtime.Snapshots.GetActiveVersionAsync(Key));
    }

    [Fact]
    public async Task Pointing_the_manifest_back_to_an_older_package_reactivates_that_version()
    {
        var (v1, v2) = await AuthoredPackagesAsync();
        var runtime = new TestServices();
        Assert.True((await runtime.Seeding.ApplyAsync([Item(v1)])).Success);
        var upgrade = await runtime.Seeding.ApplyAsync([Item(v2)]);
        Assert.Equal((SeedStatus.Published, 2), (upgrade.Items.Single().Status, upgrade.Items.Single().Version));

        // "git revert" do manifesto: o pacote v1 volta, sem publicar de novo.
        var revert = await runtime.Seeding.ApplyAsync([Item(v1)]);
        Assert.Equal((SeedStatus.Reactivated, 1), (revert.Items.Single().Status, revert.Items.Single().Version));
        Assert.Equal(1, await runtime.Snapshots.GetActiveVersionAsync(Key));
        Assert.Equal(2, (await runtime.Snapshots.ListVersionsAsync(Key)).Count);
    }

    [Fact]
    public async Task Template_published_through_the_api_is_only_taken_over_when_the_manifest_says_so()
    {
        var (v1, _) = await AuthoredPackagesAsync();
        var runtime = new TestServices();
        await runtime.PublishAsync(Key, SnapshotFixtures.SimpleDps(numeroPrefix: "API-"), SnapshotFixtures.ScenariosFor(SnapshotFixtures.SimpleDps(numeroPrefix: "API-")), "autor");

        var refused = await runtime.Seeding.ApplyAsync([Item(v1)]);
        Assert.False(refused.Success);
        Assert.Equal(TemplateSeedService.OwnedByApiCode, refused.Items.Single().Diagnostics.Single().Code);
        Assert.Equal(TemplateOwner.Api, await runtime.Ownership.GetAsync(Key));
        Assert.Single(await runtime.Snapshots.ListVersionsAsync(Key));

        var takenOver = await runtime.Seeding.ApplyAsync([Item(v1, takeOver: true)]);
        Assert.True(takenOver.Success, Codes(takenOver));
        Assert.Equal(TemplateOwner.Seed, await runtime.Ownership.GetAsync(Key));
        Assert.Equal(2, await runtime.Snapshots.GetActiveVersionAsync(Key));

        // Devolver o template à API é uma troca explícita e auditada.
        var owners = new TemplateOwnershipService(runtime.Ownership, runtime.Audit);
        await owners.ChangeAsync(Key, TemplateOwner.Api, "infra");
        Assert.True((await runtime.Layered.RollbackAsync(Key, 1, "autor")).Success);
        Assert.Contains(runtime.Audit.Events, e => e.Actor == "infra" && e.Action == "template.owner");
    }

    [Fact]
    public async Task Duplicate_template_and_invalid_package_fail_with_their_codes()
    {
        var (v1, v2) = await AuthoredPackagesAsync();
        var runtime = new TestServices();

        var duplicate = await runtime.Seeding.ApplyAsync([Item(v1, "a.traduxpkg"), Item(v2, "b.traduxpkg")]);
        Assert.All(duplicate.Items, i => Assert.Equal(TemplateSeedService.DuplicateTemplateCode, i.Diagnostics.Single().Code));
        Assert.Empty(await runtime.Snapshots.ListVersionsAsync(Key));

        var invalid = await runtime.Seeding.ApplyAsync([Item("não é zip"u8.ToArray(), "quebrado.traduxpkg")]);
        Assert.Equal(TemplateSeedService.PackageInvalidCode, invalid.Items.Single().Diagnostics.Single().Code);
    }

    [Fact]
    public async Task Two_replicas_loading_the_same_manifest_publish_one_version()
    {
        var (v1, _) = await AuthoredPackagesAsync();
        var runtime = new TestServices();

        var reports = await Task.WhenAll(
            Task.Run(() => runtime.Seeding.ApplyAsync([Item(v1)])),
            Task.Run(() => runtime.Seeding.ApplyAsync([Item(v1)])));

        Assert.All(reports, r => Assert.True(r.Success, Codes(r)));
        Assert.Single(await runtime.Snapshots.ListVersionsAsync(Key));
    }

    [Fact]
    public void Manifest_needs_package_and_organization_for_every_template()
    {
        var manifest = SeedManifest.Parse("""{ "templates": [ { "pacote": "dps.traduxpkg", "organizacao": "org-a", "assumir": true } ] }""");
        Assert.True(Assert.Single(manifest.Templates!).Assumir);

        Assert.Equal(TemplateSeedService.ManifestInvalidCode, Assert.Throws<CodedArgumentException>(() => SeedManifest.Parse("""{ "templates": [ { "pacote": "x" } ] }""")).Code);
        Assert.Equal(TemplateSeedService.ManifestInvalidCode, Assert.Throws<CodedArgumentException>(() => SeedManifest.Parse("{ nada")).Code);
    }
}
