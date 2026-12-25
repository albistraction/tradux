using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Tradux.Application.Snapshots;
using Tradux.Application.Testing;
using Tradux.Contracts.ReferenceData;
using Tradux.Domain.Mapping;
using Tradux.Tests.Shared;

namespace Tradux.Application.Tests;

/// <summary>
/// Tabelas de referência da organização (ADR-0027): versionamento com deduplicação, isolamento por
/// organização, fixação no snapshot (hash estável para conteúdos sem tabela), geração sem ler a
/// coleção, republicação pelos gates (inclusive simulação) e pacote portátil.
/// </summary>
public sealed class ReferenceTableServiceTests
{
    private const string OrgA = "org-a";
    private static readonly TemplateKey Key = new(OrgA, "dps-erp", "default");

    private static ReferenceTableBody Services(string description, string column = "descricao") =>
        new(["codigo", column], [["01.02.03", description], ["07.02.01", "Outro serviço"]]);

    /// <summary>ERP → DPS com a discriminação lida da tabela de referência "servicos".</summary>
    private static SnapshotContent WithServiceTable() => SnapshotFixtures.ErpToDps() with
    {
        Mapping = new MappingTemplate
        {
            Fields =
            [
                .. SnapshotFixtures.ErpToDps().Mapping.Fields.Where(f => f.DestinationElementName != "discriminacaoServico"),
                new FieldMapping("discriminacaoServico", OperatorNode.Of(
                    "lookupColumn", new FieldReferenceNode("Servico.Codigo"), new LiteralNode("servicos"), new LiteralNode("descricao"))),
            ],
        },
    };

    private static IReadOnlyList<FunctionalScenario> ExpectingDescription(string description) =>
    [
        SnapshotFixtures.ErpScenarios()[0] with
        {
            Assertions = [.. SnapshotFixtures.ErpScenarios()[0].Assertions!, new StructuralAssertion("/DPS/discriminacaoServico", AssertionKind.Equals, description)],
        },
    ];

    private static async Task<string> DiscriminacaoAsync(TestServices services, TemplateKey? key = null)
    {
        var result = await services.Generation.TransformAsync(key ?? Key, Encoding.UTF8.GetBytes(SnapshotFixtures.ErpSourceXml()));
        Assert.True(result.Success, string.Join(", ", result.Diagnostics.Select(d => $"{d.Code}: {d.Message}")));
        return XDocument.Parse(result.Xml!).Root!.Elements().Single(e => e.Name.LocalName == "discriminacaoServico").Value;
    }

    [Fact]
    public async Task Identical_content_does_not_create_a_version_and_history_is_append_only()
    {
        var services = new TestServices();
        var first = await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("v1"), "autor");
        var same = await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("v1"), "autor");
        var second = await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("v2"), "autor");

        Assert.True(first.Created);
        Assert.False(same.Created);
        Assert.Equal(1, same.Table.Version);
        Assert.Equal(first.Table.ContentHash, same.Table.ContentHash);
        Assert.Equal(2, second.Table.Version);

        var versions = await services.ReferenceTables.ListVersionsAsync(OrgA, "servicos");
        Assert.Equal([2, 1], versions!.Select(v => v.Version));
        Assert.Equal("v1", (await services.ReferenceTables.GetAsync(OrgA, "servicos", version: 1))!.Rows[0][1]);
        Assert.Equal("v2", (await services.ReferenceTables.GetAsync(OrgA, "servicos"))!.Rows[0][1]);
        Assert.Equal(["servicos"], (await services.ReferenceTables.ListAsync(OrgA)).Select(t => t.Name));

        var writes = services.Audit.Events.Where(e => e.Action == "reference-table.write").ToList();
        Assert.Equal(3, writes.Count);
        Assert.Equal("false", writes[1].Details["created"]);
    }

    [Fact]
    public async Task Csv_import_creates_a_version_and_invalid_content_is_rejected_and_audited()
    {
        var services = new TestServices();
        var csv = Encoding.UTF8.GetBytes("codigo;descricao\n01.02.03;\"Consultoria; sistemas\"\n");
        var imported = await services.ReferenceTables.ImportAsync(OrgA, "servicos", csv, "csv", null, "autor");
        Assert.True(imported.Created);
        Assert.Equal("csv", imported.Table.Source);

        var duplicate = Encoding.UTF8.GetBytes("codigo;descricao\n1;a\n1;b\n");
        Assert.Contains("repetida", (await Assert.ThrowsAsync<ArgumentException>(() =>
            services.ReferenceTables.ImportAsync(OrgA, "servicos", duplicate, "csv", null, "autor"))).Message);
        Assert.Contains("vazia", (await Assert.ThrowsAsync<ArgumentException>(() =>
            services.ReferenceTables.SaveAsync(OrgA, "servicos", new(["codigo"], [[""]]), "autor"))).Message);
        Assert.Contains("1 valor(es) para 2", (await Assert.ThrowsAsync<ArgumentException>(() =>
            services.ReferenceTables.SaveAsync(OrgA, "servicos", new(["codigo", "x"], [["1"]]), "autor"))).Message);
        await Assert.ThrowsAsync<ArgumentException>(() => services.ReferenceTables.SaveAsync(OrgA, "../x", Services("v1"), "autor"));

        Assert.Equal(1, (await services.ReferenceTables.GetAsync(OrgA, "servicos"))!.Version);
        Assert.Contains(services.Audit.Events, e => e.Action == "reference-table.write" && e.Outcome == Ports.AuditTrail.Rejected && e.Details.Count == 1);
    }

    [Fact]
    public async Task Another_organization_never_sees_the_table()
    {
        var services = new TestServices();
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("v1"), "autor");

        Assert.Null(await services.ReferenceTables.GetAsync("org-b", "servicos"));
        Assert.Null(await services.ReferenceTables.GetAsync("org-b", "servicos", version: 1));
        Assert.Null(await services.ReferenceTables.ListVersionsAsync("org-b", "servicos"));
        Assert.Empty(await services.ReferenceTables.ListAsync("org-b"));
        Assert.Null(await services.ReferenceTables.RepublishAsync("org-b", "servicos", "autor"));
        Assert.False((await services.ReferenceTables.ArchiveAsync("org-b", "servicos", "autor")).Found);

        // Template da org-b com o mesmo nome de tabela: a da org-a não é fixada — compilação reprova.
        var result = await services.Publication.PublishAsync(new TemplateKey("org-b", Key.TemplateId, Key.Operation), WithServiceTable(), SnapshotFixtures.ErpScenarios(), "autor");
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("servicos", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Publication_pins_the_current_version_and_generation_never_reads_the_table_store()
    {
        var services = new TestServices();
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v1"), "autor");
        await services.PublishAsync(Key, WithServiceTable(), ExpectingDescription("Consultoria v1"));

        var snapshot = await services.Repository.GetActiveAsync(Key);
        var pinned = Assert.Single(snapshot!.Content.ReferenceTables);
        Assert.Equal("servicos", pinned.Key);
        Assert.Equal(1, pinned.Value.Version);

        Assert.Equal("Consultoria v1", await DiscriminacaoAsync(services));

        // Tabela nova não muda o template até a republicação; geração (fria ou quente) não lê a coleção.
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v2"), "autor");
        var reads = services.ReferenceTableStore.Reads;
        Assert.Equal("Consultoria v1", await DiscriminacaoAsync(services));
        Assert.Equal(reads, services.ReferenceTableStore.Reads);

        // Outra instância (cache frio, sem tabela nenhuma no seu repositório): recompila só do snapshot.
        var cold = new TestServices(services.Repository);
        Assert.Equal("Consultoria v1", await DiscriminacaoAsync(cold));
        Assert.Equal(0, cold.ReferenceTableStore.Reads);

        var table = await services.ReferenceTables.GetAsync(OrgA, "servicos");
        var dependent = Assert.Single(table!.Dependents);
        Assert.False(dependent.UpToDate);
        Assert.Equal(1, table.OutdatedDependents);
    }

    [Fact]
    public async Task Republish_runs_the_gates_and_a_failing_gate_keeps_the_active_version()
    {
        var services = new TestServices();
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v1"), "autor");
        await services.PublishAsync(Key, WithServiceTable(), ExpectingDescription("Consultoria v1"));
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v2"), "autor");

        // O cenário do autor espera "v1": a versão nova reprova no gate funcional.
        var dryRun = await services.ReferenceTables.RepublishAsync(OrgA, "servicos", "autor", dryRun: true);
        Assert.Equal(RepublishOutcome.WouldFail, Assert.Single(dryRun!.Templates).Outcome);

        var result = await services.ReferenceTables.RepublishAsync(OrgA, "servicos", "autor");
        var outcome = Assert.Single(result!.Templates);
        Assert.Equal(RepublishOutcome.Failed, outcome.Outcome);
        Assert.Contains(outcome.Diagnostics, d => d.Code == Publishing.FunctionalScenarioGate.ScenarioFailedCode);
        Assert.Equal(1, await services.Repository.GetActiveVersionAsync(Key));
        Assert.Equal("Consultoria v1", await DiscriminacaoAsync(services));
    }

    [Fact]
    public async Task Republish_never_overwrites_a_publication_that_happened_after_it_read_the_active_version()
    {
        // Revisão da Fase 23: a republicação grava condicionada à versão ativa que ela leu.
        var services = new TestServices();
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v1"), "autor");
        await services.PublishAsync(Key, WithServiceTable(), SnapshotFixtures.ErpScenarios());
        var stale = (await services.Repository.GetActiveAsync(Key))!;

        // Outro autor publica a v2 entre a leitura e a gravação da republicação.
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v2"), "autor");
        await services.PublishAsync(Key, WithServiceTable(), ExpectingDescription("Consultoria v2"));
        Assert.Equal(2, await services.Repository.GetActiveVersionAsync(Key));

        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v3"), "autor");
        var result = await services.Publication.PublishAsync(
            Key, stale.Content, stale.Scenarios, "republicacao", expectedActiveVersion: stale.Version);

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == Publishing.PublicationResult.ConcurrentChangeCode);
        Assert.Equal(2, await services.Repository.GetActiveVersionAsync(Key));
    }

    [Fact]
    public async Task Pinned_tables_above_the_snapshot_budget_fail_publication_instead_of_the_database_write()
    {
        // Revisão da Fase 23: cada tabela respeita o seu limite, mas a soma embutida no snapshot também tem teto.
        var services = new TestServices();
        var noStore = new Publishing.ContentPublicationService(services.Snapshots, services.Compiler, services.Audit); // não refixa: testa o teto
        var cell = new string('x', 4_000);
        var rows = Enumerable.Range(0, 2_200).Select(i => (IReadOnlyList<string?>)[i.ToString(System.Globalization.CultureInfo.InvariantCulture), cell]).ToList();
        var content = WithServiceTable() with
        {
            ReferenceTables = new Dictionary<string, PinnedReferenceTable> { ["servicos"] = new(1, "x", ["codigo", "descricao"], rows) },
        };

        var result = await noStore.PublishAsync(Key, content, SnapshotFixtures.ErpScenarios(), "autor");

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == Publishing.SnapshotPublisher.PinnedReferenceTablesTooLargeCode);
        Assert.Null(await services.Repository.GetActiveVersionAsync(Key));
        Assert.Contains(services.Audit.Events, e => e.Action == "template.publish" && e.Outcome == Ports.AuditTrail.Rejected);
    }

    [Fact]
    public async Task Republish_publishes_dependents_on_an_older_version_and_dry_run_writes_nothing()
    {
        var services = new TestServices();
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v1"), "autor");
        await services.PublishAsync(Key, WithServiceTable(), SnapshotFixtures.ErpScenarios());
        var other = new TemplateKey(OrgA, "sem-tabela", "default");
        await services.PublishAsync(other, SnapshotFixtures.ErpToDps(), SnapshotFixtures.ErpScenarios());

        var upToDate = await services.ReferenceTables.RepublishAsync(OrgA, "servicos", "autor");
        Assert.Equal(RepublishOutcome.UpToDate, Assert.Single(upToDate!.Templates).Outcome);

        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v2"), "autor");
        var audited = services.Audit.Events.Count;
        var dryRun = await services.ReferenceTables.RepublishAsync(OrgA, "servicos", "autor", dryRun: true);
        Assert.Equal(RepublishOutcome.WouldRepublish, Assert.Single(dryRun!.Templates).Outcome);
        Assert.Equal(1, await services.Repository.GetActiveVersionAsync(Key));
        Assert.Equal(audited, services.Audit.Events.Count); // simulação não grava nem audita

        var result = await services.ReferenceTables.RepublishAsync(OrgA, "servicos", "autor");
        var outcome = Assert.Single(result!.Templates); // o template sem a tabela não entra
        Assert.Equal(RepublishOutcome.Republished, outcome.Outcome);
        Assert.Equal(1, outcome.ActiveVersion);
        Assert.Equal(2, outcome.NewVersion);
        Assert.Equal("Consultoria v2", await DiscriminacaoAsync(services));
        Assert.Equal(2, (await services.Repository.GetActiveAsync(Key))!.Content.ReferenceTables["servicos"].Version);
        Assert.Contains(services.Audit.Events, e => e.Action == "reference-table.republish" && e.Details["republished"] == "1");

        // Rollback volta ao snapshot que fixou a v1 — autocontido.
        await services.Layered.RollbackAsync(Key, 1, "autor");
        Assert.Equal("Consultoria v1", await DiscriminacaoAsync(services));
    }

    [Fact]
    public async Task Archive_is_refused_while_an_active_template_uses_the_table()
    {
        var services = new TestServices();
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("v1"), "autor");
        await services.ReferenceTables.SaveAsync(OrgA, "livre", Services("v1"), "autor");
        await services.PublishAsync(Key, WithServiceTable(), SnapshotFixtures.ErpScenarios());

        var refused = await services.ReferenceTables.ArchiveAsync(OrgA, "servicos", "autor");
        Assert.True(refused.Found);
        Assert.False(refused.Archived);
        Assert.Equal("dps-erp", Assert.Single(refused.UsedBy).TemplateId);

        var archived = await services.ReferenceTables.ArchiveAsync(OrgA, "livre", "autor");
        Assert.True(archived.Archived);
        Assert.Null(await services.ReferenceTables.GetAsync(OrgA, "livre"));
        Assert.True((await services.ReferenceTables.GetAsync(OrgA, "livre", version: 1))!.Archived);
        Assert.Equal(["servicos"], (await services.ReferenceTables.ListAsync(OrgA)).Select(t => t.Name));

        // Recriar continua a numeração.
        Assert.Equal(2, (await services.ReferenceTables.SaveAsync(OrgA, "livre", Services("v1"), "autor")).Table.Version);
    }

    [Fact]
    public void Content_hash_without_reference_tables_is_unchanged_and_pins_are_part_of_it()
    {
        var compiler = new SnapshotCompiler();
        var content = SnapshotJson.Rehydrate(SnapshotFixtures.ErpToDps());
        var (xsdHash, _) = compiler.CompileContent(content);

        // Fórmula anterior à ADR-0027, reproduzida: o hash de conteúdos sem tabela não pode mudar.
        var mappingJson = JsonSerializer.Serialize(content.Mapping, SnapshotJson.Options);
        var lookupsJson = JsonSerializer.Serialize(Array.Empty<KeyValuePair<string, KeyValuePair<string, string>[]>>(), SnapshotJson.Options);
        var canonical = string.Join('\n', xsdHash, content.RootElementName ?? "", mappingJson, lookupsJson) + "\nsource:" + content.SourceSchema!.Hash();
        var legacy = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        Assert.Equal(legacy, SnapshotCompiler.ComputeContentHash(xsdHash, content));

        var table = Services("v1");
        var hash = ReferenceTableHashing.Compute(table.Columns!, table.Rows!);
        var pinned = content with { ReferenceTables = new Dictionary<string, PinnedReferenceTable> { ["servicos"] = new(1, hash, table.Columns!, table.Rows!) } };
        var withTable = SnapshotCompiler.ComputeContentHash(xsdHash, pinned);
        Assert.NotEqual(legacy, withTable);

        // A versão é metadado: mesmo conteúdo sob outra versão = mesmo snapshot.
        var renumbered = pinned with { ReferenceTables = new Dictionary<string, PinnedReferenceTable> { ["servicos"] = new(7, hash, table.Columns!, table.Rows!) } };
        Assert.Equal(withTable, SnapshotCompiler.ComputeContentHash(xsdHash, renumbered));

        // Linhas editadas com o hash antigo: a compilação recusa.
        var tampered = content with
        {
            Mapping = WithServiceTable().Mapping,
            ReferenceTables = new Dictionary<string, PinnedReferenceTable> { ["servicos"] = new(1, hash, table.Columns!, [["01.02.03", "editado"]]) },
        };
        Assert.Throws<SnapshotCompilationException>(() => compiler.CompileContent(tampered));
    }

    [Fact]
    public void Referenced_table_names_come_from_operator_metadata_and_skip_inline_tables()
    {
        var mapping = new MappingTemplate
        {
            Fields =
            [
                new FieldMapping("a", OperatorNode.Of("lookup", new FieldReferenceNode("x"), new LiteralNode("inline"))),
                new FieldMapping("b", OperatorNode.Of("trim", OperatorNode.Of("lookupColumn", new FieldReferenceNode("x"), new LiteralNode("municipios"), new LiteralNode("uf"))),
                    Condition: OperatorNode.Of("inTable", new FieldReferenceNode("x"), new LiteralNode("validos"))),
            ],
            Collections =
            [
                new CollectionMapping
                {
                    DestinationElementName = "itens",
                    SourceCollectionPath = "Itens",
                    Filter = OperatorNode.Of("inTable", new FieldReferenceNode("c"), new LiteralNode("filtro")),
                    ItemContent = new MappingTemplate { Fields = [new FieldMapping("d", OperatorNode.Of("lookup", new FieldReferenceNode("d"), new LiteralNode("item")))] },
                },
            ],
        };
        var inline = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["inline"] = new Dictionary<string, string>() };

        Assert.Equal(["filtro", "item", "municipios", "validos"], new SnapshotCompiler().ReferencedTableNames(mapping, inline));
    }

    [Fact]
    public async Task Missing_reference_table_fails_publication_with_a_clear_compile_error()
    {
        var services = new TestServices();
        var result = await services.Publication.PublishAsync(Key, WithServiceTable(), SnapshotFixtures.ErpScenarios(), "autor");

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Tabela 'servicos' não existe", StringComparison.Ordinal));
        Assert.Null(await services.Repository.GetActiveAsync(Key));
    }

    [Fact]
    public async Task Package_carries_the_pinned_tables_to_an_organization_without_them()
    {
        var services = new TestServices();
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Consultoria v1"), "autor");
        await services.PublishAsync(Key, WithServiceTable(), SnapshotFixtures.ErpScenarios());
        var package = await services.Packages.ExportAsync(Key, null, "autor");

        var target = new TemplateKey("org-b", "importado", "default");
        var imported = await services.Packages.ImportAsync(package!, target, "autor");

        Assert.True(imported.Success, string.Join(", ", imported.Diagnostics.Select(d => $"{d.Code}: {d.Message}")));
        Assert.True(imported.HashPreserved);
        Assert.Equal("Consultoria v1", await DiscriminacaoAsync(services, target));
        Assert.Equal(1, (await services.Repository.GetActiveAsync(target))!.Content.ReferenceTables["servicos"].Version);
    }

    [Fact]
    public async Task Draft_test_uses_the_current_table_of_the_caller_organization()
    {
        var services = new TestServices();
        await services.ReferenceTables.SaveAsync(OrgA, "servicos", Services("Rascunho"), "autor");
        var design = new Design.DraftDesignService(audit: services.Audit, referenceTables: services.ReferenceTableStore);
        var content = WithServiceTable();
        var request = new Contracts.Design.DraftTestRequest(
            SchemaUploads.Encode(content.SchemaFiles, content.SchemaEntryPoint, content.RootElementName), content.Mapping, default)
        {
            SourceSchema = SchemaUploads.Encode(content.SourceSchema!.Files, content.SourceSchema.EntryPoint, content.SourceSchema.RootElementName),
            SourceXml = SnapshotFixtures.ErpSourceXml(),
        };

        var own = await design.TestAsync(request, new Security.AccessPrincipal(OrgA, "autor", new HashSet<string>()));
        Assert.True(own.Publishable, string.Join(", ", own.CompileDiagnostics.Select(d => d.Message)));
        Assert.Contains("<discriminacaoServico>Rascunho</discriminacaoServico>", own.Generation!.Xml, StringComparison.Ordinal);

        var foreign = await design.TestAsync(request, new Security.AccessPrincipal("org-b", "autor", new HashSet<string>()));
        Assert.False(foreign.Publishable);
    }
}
