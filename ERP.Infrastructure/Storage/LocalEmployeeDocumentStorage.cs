using ERP.Shared.Abstractions;

namespace ERP.Infrastructure.Storage;

/// <summary>Local-disk employee document store; reuses the project store's tenant-safe path handling.</summary>
public sealed class LocalEmployeeDocumentStorage : IEmployeeDocumentStorage
{
    private readonly LocalProjectDocumentStorage _inner;

    public LocalEmployeeDocumentStorage(string root) => _inner = new LocalProjectDocumentStorage(root);

    public Task<string> SaveAsync(Guid tenantId, Guid documentId, string fileName, byte[] content, CancellationToken ct = default)
        => _inner.SaveAsync(tenantId, documentId, fileName, content, ct);

    public Task<byte[]?> ReadAsync(Guid tenantId, string relativePath, CancellationToken ct = default)
        => _inner.ReadAsync(tenantId, relativePath, ct);

    public Task DeleteAsync(Guid tenantId, string relativePath, CancellationToken ct = default)
        => _inner.DeleteAsync(tenantId, relativePath, ct);
}
