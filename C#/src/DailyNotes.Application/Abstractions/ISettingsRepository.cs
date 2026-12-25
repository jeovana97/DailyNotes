using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Abstractions;

public interface ISettingsRepository
{
    Task<AppSettings?> GetByUserIdAsync(long userId, CancellationToken ct = default);
    Task<AppSettings?> GetLastSavedAsync(CancellationToken ct = default);
    Task UpsertAsync(AppSettings settings, CancellationToken ct = default);
    Task SaveSidebarCollapsedAsync(long userId, bool collapsed, string updatedAt, CancellationToken ct = default);
}
