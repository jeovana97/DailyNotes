using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Abstractions;

public interface IDiaryRepository
{
    Task<DiaryEntry?> GetByDateAsync(long userId, string entryDateIso, CancellationToken ct = default);

    Task<DiaryEntry> UpsertAsync(
        long userId,
        string entryDateIso,
        string content,
        string contentNormalized,
        string? formattingJson,
        string nowTimestamp,
        CancellationToken ct = default);

    Task<bool> DeleteAsync(long userId, string entryDateIso, CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetDatesWithNotesAsync(
        long userId,
        int? year = null,
        int? month = null,
        CancellationToken ct = default);

    Task<(string? PreviousDate, string? NextDate)> GetAdjacentDatesAsync(
        long userId,
        string currentDateIso,
        CancellationToken ct = default);
}
