using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Abstractions;

public interface INoteRepository
{
    // Pastas
    Task<NoteFolder?> GetFolderByIdAsync(long userId, long folderId, CancellationToken ct = default);
    Task<IReadOnlyList<NoteFolder>> ListFoldersAsync(long userId, CancellationToken ct = default);
    Task<NoteFolder?> GetSiblingFolderByNormalizedNameAsync(long userId, long? parentId, string nameNormalized, long? excludeFolderId = null, CancellationToken ct = default);
    Task<long> InsertFolderAsync(NoteFolder folder, CancellationToken ct = default);
    Task UpdateFolderAsync(long userId, long folderId, string name, string nameNormalized, long? parentId, string updatedAt, CancellationToken ct = default);
    Task UpdateFoldersIgnoreInSearchAsync(long userId, IReadOnlyCollection<long> folderIds, bool ignoreInSearch, string updatedAt, CancellationToken ct = default);
    Task<bool> DeleteFolderAsync(long userId, long folderId, CancellationToken ct = default);

    // Notas
    Task<NoteItem?> GetNoteByIdAsync(long userId, long noteId, CancellationToken ct = default);
    Task<NoteItem?> GetNoteByTitleInFolderAsync(long userId, long? folderId, string titleNormalized, CancellationToken ct = default);
    Task<IReadOnlyList<NoteSummaryDto>> ListNoteSummariesAsync(long userId, long? folderId = null, bool filterByFolder = false, CancellationToken ct = default);
    Task<IReadOnlyList<NoteSummaryDto>> SearchNoteSummariesByTitleAsync(long userId, string titleQueryNormalized, CancellationToken ct = default);
    Task<long> InsertNoteAsync(NoteItem note, CancellationToken ct = default);
    Task UpdateNoteAsync(NoteItem note, bool preserveExistingFormatting, CancellationToken ct = default);
    Task<bool> MoveNoteOnlyAsync(long userId, long noteId, long? targetFolderId, string updatedAt, CancellationToken ct = default);
    Task<bool> DeleteNoteAsync(long userId, long noteId, CancellationToken ct = default);
}
