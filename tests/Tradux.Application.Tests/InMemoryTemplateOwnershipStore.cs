using System.Collections.Concurrent;
using Tradux.Application.Ports;

namespace Tradux.Application.Tests;

/// <summary>Dono de cada template em memória (ADR-0031); ausência = api, como no MongoDB.</summary>
public sealed class InMemoryTemplateOwnershipStore : ITemplateOwnershipStore
{
    private readonly ConcurrentDictionary<string, TemplateOwner> _owners = new(StringComparer.Ordinal);

    public Task<TemplateOwner> GetAsync(TemplateKey key, CancellationToken cancellationToken = default) =>
        Task.FromResult(_owners.TryGetValue(key.ToString(), out var owner) ? owner : TemplateOwner.Api);

    public Task SetAsync(TemplateKey key, TemplateOwner owner, string actor, CancellationToken cancellationToken = default)
    {
        _owners[key.ToString()] = owner;
        return Task.CompletedTask;
    }
}
