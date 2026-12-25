using MongoDB.Bson;
using MongoDB.Driver;
using Tradux.Application.Ports;

namespace Tradux.Infrastructure.MongoDb;

/// <summary>
/// Tabelas de referência (ADR-0027), coleção <c>referenceTables</c>: um documento por versão,
/// append-only — o conteúdo de uma versão nunca é alterado; arquivar só marca
/// <c>archived</c>. Toda consulta filtra pela organização (isolamento multiempresa). As linhas
/// ficam em JSON canônico (<c>rowsJson</c>): valores nulos e texto exato, sem conversão BSON.
/// </summary>
public sealed class MongoReferenceTableStore : IReferenceTableStore
{
    private const string Organization = "organizationId";
    private const string Name = "name";
    private const string Version = "version";
    private const string Archived = "archived";
    private const string RowsJson = "rowsJson";

    private readonly IMongoCollection<BsonDocument> _tables;
    private readonly IndexGuard _indexes = new();

    public MongoReferenceTableStore(IMongoClient client, MongoDbOptions options)
    {
        _tables = client.GetDatabase(options.DatabaseName).GetCollection<BsonDocument>("referenceTables");
    }

    private Task CreateIndexesAsync(CancellationToken cancellationToken) =>
        _tables.Indexes.CreateManyAsync(
        [
            // Versão única por (organização, nome); também serve a "última versão" e o histórico.
            new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending(Organization).Ascending(Name).Descending(Version),
                new CreateIndexOptions { Name = "ux_org_name_version", Unique = true }),
        ], cancellationToken);

    public async Task<StoredReferenceTable?> GetLatestAsync(string organizationId, string name, CancellationToken cancellationToken = default)
    {
        var document = await _tables.Find(Filter(organizationId, name)).Sort(Builders<BsonDocument>.Sort.Descending(Version))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return document is null || document[Archived].AsBoolean ? null : ToTable(document);
    }

    public async Task<StoredReferenceTable?> GetVersionAsync(string organizationId, string name, int version, CancellationToken cancellationToken = default)
    {
        var document = await _tables.Find(Filter(organizationId, name) & Builders<BsonDocument>.Filter.Eq(Version, version))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return document is null ? null : ToTable(document);
    }

    public async Task<IReadOnlyList<ReferenceTableVersionSummary>> ListAsync(string organizationId, CancellationToken cancellationToken = default)
    {
        var documents = await _tables.Find(Builders<BsonDocument>.Filter.Eq(Organization, organizationId))
            .Project(Builders<BsonDocument>.Projection.Exclude(RowsJson))
            .Sort(Builders<BsonDocument>.Sort.Ascending(Name).Descending(Version))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents
            .GroupBy(d => d[Name].AsString, StringComparer.Ordinal)
            .Select(g => g.First())
            .Where(d => !d[Archived].AsBoolean)
            .Select(ToSummary)
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<ReferenceTableVersionSummary>> ListVersionsAsync(string organizationId, string name, CancellationToken cancellationToken = default)
    {
        var documents = await _tables.Find(Filter(organizationId, name))
            .Project(Builders<BsonDocument>.Projection.Exclude(RowsJson))
            .Sort(Builders<BsonDocument>.Sort.Descending(Version))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents.Select(ToSummary).ToList();
    }

    public async Task<ReferenceTableWrite> AddVersionAsync(StoredReferenceTable table, CancellationToken cancellationToken = default)
    {
        await _indexes.EnsureAsync(CreateIndexesAsync, cancellationToken).ConfigureAwait(false);

        // Versão = última + 1; duas gravações concorrentes batem no índice único e a perdedora relê.
        return await DuplicateKey.RetryAsync(async ct =>
        {
            var latest = await _tables.Find(Filter(table.OrganizationId, table.Name))
                .Project(Builders<BsonDocument>.Projection.Exclude(RowsJson))
                .Sort(Builders<BsonDocument>.Sort.Descending(Version))
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (latest is not null && !latest[Archived].AsBoolean && latest["contentHash"].AsString == table.ContentHash)
            {
                var existing = await GetVersionAsync(table.OrganizationId, table.Name, latest[Version].AsInt32, ct).ConfigureAwait(false);
                return new ReferenceTableWrite(existing!, Created: false);
            }

            var stored = table with { Version = (latest?[Version].AsInt32 ?? 0) + 1 };
            await _tables.InsertOneAsync(ToDocument(stored), cancellationToken: ct).ConfigureAwait(false);
            return new ReferenceTableWrite(stored, Created: true);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> ArchiveAsync(string organizationId, string name, CancellationToken cancellationToken = default)
    {
        var result = await _tables.UpdateManyAsync(
            Filter(organizationId, name) & Builders<BsonDocument>.Filter.Eq(Archived, false),
            Builders<BsonDocument>.Update.Set(Archived, true),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.ModifiedCount > 0;
    }

    private static FilterDefinition<BsonDocument> Filter(string organizationId, string name) =>
        Builders<BsonDocument>.Filter.Eq(Organization, organizationId) & Builders<BsonDocument>.Filter.Eq(Name, name);

    private static BsonDocument ToDocument(StoredReferenceTable table) => new()
    {
        { Organization, table.OrganizationId },
        { Name, table.Name },
        { Version, table.Version },
        { "contentHash", table.ContentHash },
        { "columns", new BsonArray(table.Columns) },
        { "rowCount", table.Rows.Count },
        { RowsJson, JsonPayload.Write(table.Rows) },
        { "createdAtUtc", table.CreatedAtUtc.UtcDateTime },
        { "createdBy", table.CreatedBy },
        { "source", table.Source },
        { Archived, false },
    };

    private static StoredReferenceTable ToTable(BsonDocument d) => new(
        d[Organization].AsString,
        d[Name].AsString,
        d[Version].AsInt32,
        d["contentHash"].AsString,
        Columns(d),
        JsonPayload.Read<List<List<string?>>>(d[RowsJson]).Select(r => (IReadOnlyList<string?>)r).ToList(),
        new DateTimeOffset(d["createdAtUtc"].ToUniversalTime(), TimeSpan.Zero),
        d["createdBy"].AsString,
        d["source"].AsString);

    private static ReferenceTableVersionSummary ToSummary(BsonDocument d) => new(
        d[Name].AsString,
        d[Version].AsInt32,
        d["contentHash"].AsString,
        Columns(d),
        d["rowCount"].AsInt32,
        new DateTimeOffset(d["createdAtUtc"].ToUniversalTime(), TimeSpan.Zero),
        d["createdBy"].AsString,
        d["source"].AsString,
        d[Archived].AsBoolean);

    private static List<string> Columns(BsonDocument d) => d["columns"].AsBsonArray.Select(c => c.AsString).ToList();
}
