using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.Abstractions;

public interface ISearchRepository
{
    Task<IReadOnlyList<SearchResultItemDto>> SearchDiariesAsync(
        long? filterUserId,
        ParsedSearchQuery parsedQuery,
        string? startDateIso,
        string? endDateIso,
        string? exactDateIso,
        bool orderDesc,
        int limit,
        CancellationToken ct = default);

    Task<IReadOnlyList<SearchResultItemDto>> SearchNotesAsync(
        long? filterUserId,
        ParsedSearchQuery parsedQuery,
        string? startDateIso,
        string? endDateIso,
        string? exactDateIso,
        bool orderDesc,
        int limit,
        IReadOnlyCollection<long>? allowedFolderIds = null,
        bool onlyRootFolder = false,
        CancellationToken ct = default);
}
