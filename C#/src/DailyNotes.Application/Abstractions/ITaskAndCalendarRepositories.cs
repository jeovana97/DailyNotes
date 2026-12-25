using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Abstractions;

public interface ITaskRepository
{
    Task<long> CreateTaskWithHistoryAndRemindersAsync(
        TaskItem task,
        string initialHistoryNote,
        IReadOnlyList<TaskReminderInputDto>? reminders,
        CancellationToken ct = default);

    Task<bool> UpdateTaskWithStatusHistoryAndRemindersAsync(
        TaskItem updatedTask,
        string? statusChangeHistoryNote,
        IReadOnlyList<TaskReminderInputDto>? reminders,
        bool syncRemindersExplicitly,
        CancellationToken ct = default);

    Task<bool> UpdateTaskStatusWithHistoryAsync(
        long taskId,
        long userId,
        string newStatus,
        string? completedAt,
        string historyNote,
        bool remindersShouldBeActive,
        string nowTimestamp,
        CancellationToken ct = default);

    Task<TaskHistoryEntry?> AddProgressUpdateAsync(
        long taskId,
        long userId,
        string note,
        string effectiveStatus,
        string? completedAt,
        bool statusChanged,
        bool remindersShouldBeActive,
        string nowTimestamp,
        CancellationToken ct = default);

    Task<bool> DeleteTaskAsync(long taskId, long userId, CancellationToken ct = default);
    Task<TaskItem?> GetTaskByIdAsync(long taskId, long userId, CancellationToken ct = default);
    Task<TaskItem?> GetTaskByLegacyScheduleIdAsync(long legacyScheduleId, long userId, CancellationToken ct = default);
    Task<IReadOnlyList<TaskItem>> ListTasksAsync(long userId, TaskFilterDto filter, DateTime referenceNow, CancellationToken ct = default);
    Task<TaskSummaryCountsDto> GetSummaryCountsAsync(long userId, DateTime referenceNow, CancellationToken ct = default);
    Task<IReadOnlyList<string>> ListCategoriesAsync(long userId, CancellationToken ct = default);

    // Histórico estritamente append-only (somente leitura)
    Task<IReadOnlyList<TaskHistoryEntry>> ListHistoryAsync(long taskId, bool descending = false, CancellationToken ct = default);

    // Lembretes
    Task<IReadOnlyList<TaskReminder>> ListRemindersAsync(long taskId, CancellationToken ct = default);
    Task<IReadOnlyList<(TaskItem Task, TaskReminder Reminder)>> ListActiveRemindersForOpenTasksAsync(long? userId, CancellationToken ct = default);
    Task ApplyDispatchedReminderUpdatesAsync(IReadOnlyList<ReminderDispatchDbUpdate> updates, CancellationToken ct = default);
    Task<(bool Success, string Message)> SnoozeTaskReminderAsync(long taskId, string newDateIso, string newTimeHm, string nowTimestamp, CancellationToken ct = default);
}

public sealed record ReminderDispatchDbUpdate(
    long ReminderId,
    string? NextRemindDateIso, // != null apenas para custom recorrente
    bool MarkAsSent,
    string LastNotifiedDateIso,
    string NotifiedAtTimestamp);

public interface ICalendarRepository
{
    Task<IReadOnlyList<DiaryEntry>> GetDiariesInRangeAsync(long userId, string startDateIso, string endDateIso, CancellationToken ct = default);
    Task<IReadOnlyList<LegacySchedule>> GetUnmigratedLegacySchedulesInRangeAsync(long userId, string startDateIso, string endDateIso, CancellationToken ct = default);
    Task<IReadOnlyList<(TaskItem Task, string FirstReminderTime)>> GetTasksInRangeAsync(long userId, string startDateIso, string endDateIso, CancellationToken ct = default);
    Task<IReadOnlyList<(TaskItem Task, string RemindDate, string RemindTime)>> GetCustomTaskRemindersInRangeAsync(long userId, string startDateIso, string endDateIso, CancellationToken ct = default);
}
