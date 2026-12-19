namespace ERP.Shared.Abstractions;

/// <summary>Tenant-scoped binary store for employee document files (kept apart from project files).</summary>
public interface IEmployeeDocumentStorage : IProjectDocumentStorage
{
}
