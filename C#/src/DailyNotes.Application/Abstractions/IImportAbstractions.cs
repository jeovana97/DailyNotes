using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Abstractions;

public interface IDocumentReader
{
    Task<DocumentReadResultDto> ReadDocumentAsync(string filePath, CancellationToken ct = default);
}

public interface IImportHistoryRepository
{
    Task RecordImportAsync(ImportHistoryEntry entry, CancellationToken ct = default);
    Task<ImportHistoryEntry?> GetLastImportAsync(long userId, CancellationToken ct = default);
    Task<int> CountImportsAsync(long userId, CancellationToken ct = default);
}
