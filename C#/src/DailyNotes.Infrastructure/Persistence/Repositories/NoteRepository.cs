using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;
using Dapper;

namespace DailyNotes.Infrastructure.Persistence.Repositories;

public sealed class NoteRepository : INoteRepository
{
    private const string FolderColumns = """
        id AS Id,
        user_id AS UserId,
        parent_id AS ParentId,
        name AS Name,
        name_normalized AS NameNormalized,
        ignore_in_search AS IgnoreInSearch,
        created_at AS CreatedAt,
        updated_at AS UpdatedAt
        """;

    private const string NoteFullColumns = """
        n.id AS Id,
        n.user_id AS UserId,
        n.folder_id AS FolderId,
        n.title AS Title,
        n.title_normalized AS TitleNormalized,
        n.content AS Content,
        n.content_normalized AS ContentNormalized,
        n.formatting_json AS FormattingJson,
        n.created_at AS CreatedAt,
        n.updated_at AS UpdatedAt,
        f.name AS FolderName
        """;

    private readonly ISqliteConnectionFactory _connectionFactory;

    public NoteRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<NoteFolder?> GetFolderByIdAsync(long userId, long folderId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<NoteFolder>(new CommandDefinition(
            $"SELECT {FolderColumns} FROM note_folders WHERE user_id = @UserId AND id = @FolderId",
            new { UserId = userId, FolderId = folderId },
            cancellationToken: ct));
    }

    public async Task<IReadOnlyList<NoteFolder>> ListFoldersAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<NoteFolder>(new CommandDefinition(
            $"SELECT {FolderColumns} FROM note_folders WHERE user_id = @UserId ORDER BY name COLLATE NOCASE ASC",
            new { UserId = userId },
            cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<NoteFolder?> GetSiblingFolderByNormalizedNameAsync(
        long userId,
        long? parentId,
        string nameNormalized,
        long? excludeFolderId = null,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        var parentClause = parentId.HasValue ? "parent_id = @ParentId" : "parent_id IS NULL";
        var excludeClause = excludeFolderId.HasValue ? "AND id != @ExcludeId" : string.Empty;

        return await conn.QueryFirstOrDefaultAsync<NoteFolder>(new CommandDefinition(
            $"""
            SELECT {FolderColumns}
            FROM note_folders
            WHERE user_id = @UserId
              AND {parentClause}
              AND name_normalized = @NameNorm
              {excludeClause}
            LIMIT 1
            """,
            new { UserId = userId, ParentId = parentId, NameNorm = nameNormalized, ExcludeId = excludeFolderId },
            cancellationToken: ct));
    }

    public async Task<long> InsertFolderAsync(NoteFolder folder, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO note_folders (user_id, parent_id, name, name_normalized, ignore_in_search, created_at, updated_at)
            VALUES (@UserId, @ParentId, @Name, @NameNormalized, @IgnoreInSearch, @CreatedAt, @UpdatedAt);
            SELECT last_insert_rowid();
            """,
            new
            {
                folder.UserId,
                folder.ParentId,
                folder.Name,
                folder.NameNormalized,
                IgnoreInSearch = folder.IgnoreInSearch ? 1 : 0,
                folder.CreatedAt,
                folder.UpdatedAt
            },
            cancellationToken: ct));
    }

    public async Task UpdateFolderAsync(
        long userId,
        long folderId,
        string name,
        string nameNormalized,
        long? parentId,
        string updatedAt,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE note_folders
            SET name = @Name, name_normalized = @NameNorm, parent_id = @ParentId, updated_at = @UpdatedAt
            WHERE id = @FolderId AND user_id = @UserId
            """,
            new { UserId = userId, FolderId = folderId, Name = name, NameNorm = nameNormalized, ParentId = parentId, UpdatedAt = updatedAt },
            cancellationToken: ct));
    }

    public async Task UpdateFoldersIgnoreInSearchAsync(
        long userId,
        IReadOnlyCollection<long> folderIds,
        bool ignoreInSearch,
        string updatedAt,
        CancellationToken ct = default)
    {
        if (folderIds.Count == 0) return;

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE note_folders
            SET ignore_in_search = @Ignore, updated_at = @UpdatedAt
            WHERE user_id = @UserId AND id IN @Ids
            """,
            new { UserId = userId, Ids = folderIds, Ignore = ignoreInSearch ? 1 : 0, UpdatedAt = updatedAt },
            transaction: tx,
            cancellationToken: ct));
        await tx.CommitAsync(ct);
    }

    public async Task<bool> DeleteFolderAsync(long userId, long folderId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM note_folders WHERE id = @FolderId AND user_id = @UserId",
            new { UserId = userId, FolderId = folderId },
            cancellationToken: ct));
        return affected > 0;
    }

    public async Task<NoteItem?> GetNoteByIdAsync(long userId, long noteId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<NoteItem>(new CommandDefinition(
            $"""
            SELECT {NoteFullColumns}
            FROM notes n
            LEFT JOIN note_folders f ON f.id = n.folder_id
            WHERE n.user_id = @UserId AND n.id = @NoteId
            """,
            new { UserId = userId, NoteId = noteId },
            cancellationToken: ct));
    }

    public async Task<NoteItem?> GetNoteByTitleInFolderAsync(
        long userId,
        long? folderId,
        string titleNormalized,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var folderClause = folderId.HasValue ? "n.folder_id = @FolderId" : "n.folder_id IS NULL";

        return await conn.QueryFirstOrDefaultAsync<NoteItem>(new CommandDefinition(
            $"""
            SELECT {NoteFullColumns}
            FROM notes n
            LEFT JOIN note_folders f ON f.id = n.folder_id
            WHERE n.user_id = @UserId AND {folderClause} AND n.title_normalized = @TitleNorm
            ORDER BY n.updated_at DESC
            LIMIT 1
            """,
            new { UserId = userId, FolderId = folderId, TitleNorm = titleNormalized },
            cancellationToken: ct));
    }

    public async Task<IReadOnlyList<NoteSummaryDto>> ListNoteSummariesAsync(
        long userId,
        long? folderId = null,
        bool filterByFolder = false,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        var whereFolder = filterByFolder
            ? (folderId.HasValue ? "AND n.folder_id = @FolderId" : "AND n.folder_id IS NULL")
            : string.Empty;

        var rows = await conn.QueryAsync<NoteSummaryDto>(new CommandDefinition(
            $"""
            SELECT n.id AS Id,
                   n.user_id AS UserId,
                   n.folder_id AS FolderId,
                   n.title AS Title,
                   n.created_at AS CreatedAt,
                   n.updated_at AS UpdatedAt,
                   f.name AS FolderName
            FROM notes n
            LEFT JOIN note_folders f ON f.id = n.folder_id
            WHERE n.user_id = @UserId {whereFolder}
            ORDER BY n.title COLLATE NOCASE ASC
            """,
            new { UserId = userId, FolderId = folderId },
            cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<IReadOnlyList<NoteSummaryDto>> SearchNoteSummariesByTitleAsync(
        long userId,
        string titleQueryNormalized,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<NoteSummaryDto>(new CommandDefinition(
            """
            SELECT n.id AS Id,
                   n.user_id AS UserId,
                   n.folder_id AS FolderId,
                   n.title AS Title,
                   n.created_at AS CreatedAt,
                   n.updated_at AS UpdatedAt,
                   f.name AS FolderName
            FROM notes n
            LEFT JOIN note_folders f ON f.id = n.folder_id
            WHERE n.user_id = @UserId AND instr(n.title_normalized, @Query) > 0
            ORDER BY n.title COLLATE NOCASE ASC
            """,
            new { UserId = userId, Query = titleQueryNormalized },
            cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<long> InsertNoteAsync(NoteItem note, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO notes (
                user_id, folder_id, title, title_normalized,
                content, content_normalized, formatting_json, created_at, updated_at
            )
            VALUES (
                @UserId, @FolderId, @Title, @TitleNormalized,
                @Content, @ContentNormalized, @FormattingJson, @CreatedAt, @UpdatedAt
            );
            SELECT last_insert_rowid();
            """,
            note,
            cancellationToken: ct));
    }

    public async Task UpdateNoteAsync(NoteItem note, bool preserveExistingFormatting, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        if (preserveExistingFormatting)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE notes
                SET folder_id = @FolderId,
                    title = @Title,
                    title_normalized = @TitleNormalized,
                    content = @Content,
                    content_normalized = @ContentNormalized,
                    updated_at = @UpdatedAt
                WHERE id = @Id AND user_id = @UserId
                """,
                note,
                cancellationToken: ct));
        }
        else
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE notes
                SET folder_id = @FolderId,
                    title = @Title,
                    title_normalized = @TitleNormalized,
                    content = @Content,
                    content_normalized = @ContentNormalized,
                    formatting_json = @FormattingJson,
                    updated_at = @UpdatedAt
                WHERE id = @Id AND user_id = @UserId
                """,
                note,
                cancellationToken: ct));
        }
    }

    public async Task<bool> MoveNoteOnlyAsync(
        long userId,
        long noteId,
        long? targetFolderId,
        string updatedAt,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        if (targetFolderId.HasValue)
        {
            var folderExists = await conn.ExecuteScalarAsync<int?>(new CommandDefinition(
                """
                SELECT 1
                FROM note_folders
                WHERE id = @FolderId AND user_id = @UserId
                LIMIT 1
                """,
                new { UserId = userId, FolderId = targetFolderId.Value },
                transaction: tx,
                cancellationToken: ct));

            if (!folderExists.HasValue)
            {
                await tx.RollbackAsync(ct);
                return false;
            }
        }

        var affected = await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE notes
            SET folder_id = @FolderId, updated_at = @UpdatedAt
            WHERE id = @NoteId AND user_id = @UserId
            """,
            new { UserId = userId, NoteId = noteId, FolderId = targetFolderId, UpdatedAt = updatedAt },
            transaction: tx,
            cancellationToken: ct));

        if (affected != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }

        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<bool> DeleteNoteAsync(long userId, long noteId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM notes WHERE id = @NoteId AND user_id = @UserId",
            new { UserId = userId, NoteId = noteId },
            cancellationToken: ct));
        return affected > 0;
    }
}
