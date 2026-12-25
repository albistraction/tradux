using MongoDB.Bson;
using MongoDB.Driver;
using Tradux.Application;
using Tradux.Application.Ports;

namespace Tradux.Infrastructure.MongoDb;

/// <summary>
/// Dono de cada template (ADR-0031), coleção <c>templateOwners</c>: um documento por chave
/// (<c>_id</c> = organização + template + operação), gravado por upsert — duas réplicas gravando o
/// mesmo dono não criam duplicata. Sem documento = dono <see cref="TemplateOwner.Api"/>.
/// </summary>
public sealed class MongoTemplateOwnershipStore : ITemplateOwnershipStore
{
    private readonly IMongoCollection<BsonDocument> _owners;

    public MongoTemplateOwnershipStore(IMongoClient client, MongoDbOptions options)
    {
        _owners = client.GetDatabase(options.DatabaseName).GetCollection<BsonDocument>("templateOwners");
    }

    public async Task<TemplateOwner> GetAsync(TemplateKey key, CancellationToken cancellationToken = default)
    {
        var document = await _owners.Find(Builders<BsonDocument>.Filter.Eq("_id", Id(key))).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return document is not null && document["owner"].AsString == "seed" ? TemplateOwner.Seed : TemplateOwner.Api;
    }

    public Task SetAsync(TemplateKey key, TemplateOwner owner, string actor, CancellationToken cancellationToken = default) =>
        _owners.UpdateOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", Id(key)),
            Builders<BsonDocument>.Update
                .Set("organizationId", key.OrganizationId)
                .Set("templateId", key.TemplateId)
                .Set("operation", key.Operation)
                .Set("owner", owner == TemplateOwner.Seed ? "seed" : "api")
                .Set("actor", actor)
                .Set("updatedAtUtc", DateTime.UtcNow),
            new UpdateOptions { IsUpsert = true },
            cancellationToken);

    // _id composto: os três campos exatos (nenhum separador que um nome possa conter).
    private static BsonDocument Id(TemplateKey key) =>
        new() { ["organizationId"] = key.OrganizationId, ["templateId"] = key.TemplateId, ["operation"] = key.Operation };
}
