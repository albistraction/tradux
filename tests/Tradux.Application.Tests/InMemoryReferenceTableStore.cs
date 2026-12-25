using Tradux.Application.Ports;

namespace Tradux.Application.Tests;

/// <summary>
/// Tabelas de referência em memória, com a mesma semântica do adaptador MongoDB: append-only,
/// versão sequencial por (organização, nome), conteúdo idêntico ao vigente não grava, arquivar
/// só marca. Conta leituras — prova que a geração com cache aquecido não lê tabelas.
/// </summary>
internal sealed class InMemoryReferenceTableStore : IReferenceTableStore
{
    private readonly List<(StoredReferenceTable Table, bool Archived)> _versions = [];
    private int _reads;

    public int Reads => Volatile.Read(ref _reads);

    public Task<StoredReferenceTable?> GetLatestAsync(string organizationId, string name, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _reads);
        lock (_versions)
        {
            var latest = Latest(organizationId, name);
            return Task.FromResult(latest is { Archived: false } found ? found.Table : null);
        }
    }

    public Task<StoredReferenceTable?> GetVersionAsync(string organizationId, string name, int version, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _reads);
        lock (_versions)
        {
            return Task.FromResult(_versions.Select(v => v.Table)
                .FirstOrDefault(t => t.OrganizationId == organizationId && t.Name == name && t.Version == version));
        }
    }

    public Task<IReadOnlyList<ReferenceTableVersionSummary>> ListAsync(string organizationId, CancellationToken cancellationToken = default)
    {
        lock (_versions)
        {
            IReadOnlyList<ReferenceTableVersionSummary> result = _versions
                .Where(v => v.Table.OrganizationId == organizationId)
                .GroupBy(v => v.Table.Name, StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(v => v.Table.Version).First())
                .Where(v => !v.Archived)
                .OrderBy(v => v.Table.Name, StringComparer.Ordinal)
                .Select(v => Summary(v.Table, v.Archived))
                .ToList();
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyList<ReferenceTableVersionSummary>> ListVersionsAsync(string organizationId, string name, CancellationToken cancellationToken = default)
    {
        lock (_versions)
        {
            IReadOnlyList<ReferenceTableVersionSummary> result = _versions
                .Where(v => v.Table.OrganizationId == organizationId && v.Table.Name == name)
                .OrderByDescending(v => v.Table.Version)
                .Select(v => Summary(v.Table, v.Archived))
                .ToList();
            return Task.FromResult(result);
        }
    }

    public Task<ReferenceTableWrite> AddVersionAsync(StoredReferenceTable table, CancellationToken cancellationToken = default)
    {
        lock (_versions)
        {
            var latest = Latest(table.OrganizationId, table.Name);
            if (latest is { Archived: false } current && current.Table.ContentHash == table.ContentHash)
            {
                return Task.FromResult(new ReferenceTableWrite(current.Table, false));
            }

            var stored = table with { Version = (latest?.Table.Version ?? 0) + 1 };
            _versions.Add((stored, false));
            return Task.FromResult(new ReferenceTableWrite(stored, true));
        }
    }

    public Task<bool> ArchiveAsync(string organizationId, string name, CancellationToken cancellationToken = default)
    {
        lock (_versions)
        {
            var changed = false;
            for (var i = 0; i < _versions.Count; i++)
            {
                if (_versions[i].Table.OrganizationId == organizationId && _versions[i].Table.Name == name && !_versions[i].Archived)
                {
                    _versions[i] = (_versions[i].Table, true);
                    changed = true;
                }
            }

            return Task.FromResult(changed);
        }
    }

    private (StoredReferenceTable Table, bool Archived)? Latest(string organizationId, string name) =>
        _versions.Where(v => v.Table.OrganizationId == organizationId && v.Table.Name == name)
            .OrderByDescending(v => v.Table.Version)
            .Select(v => ((StoredReferenceTable, bool)?)v)
            .FirstOrDefault();

    private static ReferenceTableVersionSummary Summary(StoredReferenceTable t, bool archived) =>
        new(t.Name, t.Version, t.ContentHash, t.Columns, t.Rows.Count, t.CreatedAtUtc, t.CreatedBy, t.Source, archived);
}
