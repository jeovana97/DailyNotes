using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Entities;
using Dapper;

namespace DailyNotes.Infrastructure.Persistence.Repositories;

public sealed class ImportHistoryRepository : IImportHistoryRepository
{
    private readonly ISqliteConnectionFactory _connectionFactory;

    public ImportHistoryRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task RecordImportAsync(ImportHistoryEntry entry, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO import_history (
                user_id, filename, file_path, entry_date,
                target_type, folder_id, folder_name, note_id, imported_at
            )
            VALUES (
                @UserId, @Filename, @FilePath, @EntryDate,
                @TargetType, @FolderId, @FolderName, @NoteId, @ImportedAt
            )
            """,
            entry,
            cancellationToken: ct));
    }

    public async Task<ImportHistoryEntry?> GetLastImportAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ImportHistoryEntry>(new CommandDefinition(
            """
            SELECT id AS Id,
                   user_id AS UserId,
                   COALESCE(filename, '') AS Filename,
                   COALESCE(file_path, '') AS FilePath,
                   COALESCE(entry_date, '') AS EntryDate,
                   COALESCE(target_type, 'note') AS TargetType,
                   folder_id AS FolderId,
                   COALESCE(folder_name, '') AS FolderName,
                   note_id AS NoteId,
                   COALESCE(imported_at, '') AS ImportedAt
            FROM import_history
            WHERE user_id = @UserId
            ORDER BY id DESC
            LIMIT 1
            """,
            new { UserId = userId },
            cancellationToken: ct));
    }

    public async Task<int> CountImportsAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM import_history WHERE user_id = @UserId",
            new { UserId = userId },
            cancellationToken: ct));
    }
}
