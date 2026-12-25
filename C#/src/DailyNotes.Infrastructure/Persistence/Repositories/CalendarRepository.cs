using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using Dapper;

namespace DailyNotes.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositório otimizado com CTEs para o Calendário Unificado (Diário + Schedules legados não migrados + Tarefas + Lembretes).
/// </summary>
public sealed class CalendarRepository : ICalendarRepository
{
    private readonly ISqliteConnectionFactory _connectionFactory;

    public CalendarRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<IReadOnlyList<DiaryEntry>> GetDiariesInRangeAsync(
        long userId,
        string startDateIso,
        string endDateIso,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<DiaryEntry>(new CommandDefinition(
            """
            SELECT d.id AS Id,
                   d.user_id AS UserId,
                   d.entry_date AS EntryDate,
                   COALESCE(d.content, '') AS Content,
                   COALESCE(d.content_normalized, '') AS ContentNormalized,
                   COALESCE(d.formatting_json, '') AS FormattingJson,
                   COALESCE(d.created_at, '') AS CreatedAt,
                   COALESCE(d.updated_at, '') AS UpdatedAt,
                   COALESCE(u.full_name, '') AS AuthorName,
                   COALESCE(u.username, '') AS AuthorUsername
            FROM diaries d
            LEFT JOIN users u ON u.id = d.user_id
            WHERE d.user_id = @UserId
              AND d.entry_date >= @StartDate
              AND d.entry_date <= @EndDate
            ORDER BY d.entry_date ASC
            """,
            new { UserId = userId, StartDate = startDateIso, EndDate = endDateIso },
            cancellationToken: ct));

        return rows.ToList();
    }

    public async Task<IReadOnlyList<LegacySchedule>> GetUnmigratedLegacySchedulesInRangeAsync(
        long userId,
        string startDateIso,
        string endDateIso,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<LegacySchedule>(new CommandDefinition(
            """
            SELECT s.id AS Id,
                   s.user_id AS UserId,
                   COALESCE(s.title, '') AS Title,
                   COALESCE(s.title_normalized, '') AS TitleNormalized,
                   COALESCE(s.content, '') AS Content,
                   COALESCE(s.schedule_date, '') AS ScheduleDate,
                   COALESCE(s.schedule_time, '09:00') AS ScheduleTime,
                   COALESCE(s.status, 'pendente') AS Status,
                   COALESCE(s.priority, 'normal') AS Priority,
                   COALESCE(s.repeat_interval, 'none') AS RepeatInterval,
                   s.notified_at AS NotifiedAt,
                   COALESCE(s.created_at, '') AS CreatedAt,
                   COALESCE(s.updated_at, '') AS UpdatedAt
            FROM schedules s
            LEFT JOIN tarefas t ON t.legacy_schedule_id = s.id AND t.user_id = s.user_id
            WHERE s.user_id = @UserId
              AND t.id IS NULL
              AND s.schedule_date >= @StartDate
              AND s.schedule_date <= @EndDate
            ORDER BY s.schedule_date ASC, s.schedule_time ASC
            """,
            new { UserId = userId, StartDate = startDateIso, EndDate = endDateIso },
            cancellationToken: ct));

        return rows.ToList();
    }

    private sealed class CalendarTaskRow
    {
        public long Id { get; set; }
        public long UserId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string StartDate { get; set; } = string.Empty;
        public string DueDate { get; set; } = string.Empty;
        public string DueTime { get; set; } = string.Empty;
        public string Priority { get; set; } = "media";
        public string Status { get; set; } = "pendente";
        public string Category { get; set; } = string.Empty;
        public bool ReminderEnabled { get; set; }
        public string? CompletedAt { get; set; }
        public long? LegacyScheduleId { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
        public string UpdatedAt { get; set; } = string.Empty;
        public string LastUpdateNote { get; set; } = string.Empty;
        public string LastUpdateAt { get; set; } = string.Empty;
        public int HistoryCount { get; set; }
        public int ActiveRemindersCount { get; set; }
        public string FirstReminderTime { get; set; } = string.Empty;
        public string RemindDate { get; set; } = string.Empty;
        public string RemindTime { get; set; } = string.Empty;

        public TaskItem ToTaskItem() => new()
        {
            Id = Id,
            UserId = UserId,
            Title = Title,
            Description = Description,
            StartDate = StartDate,
            DueDate = DueDate,
            DueTime = DueTime,
            Priority = DomainEnumParser.NormalizeTaskPriority(Priority),
            Status = DomainEnumParser.NormalizeTaskStatus(Status),
            Category = Category,
            ReminderEnabled = ReminderEnabled,
            CompletedAt = CompletedAt,
            LegacyScheduleId = LegacyScheduleId,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            LastUpdateNote = LastUpdateNote,
            LastUpdateAt = LastUpdateAt,
            HistoryCount = HistoryCount,
            ActiveRemindersCount = ActiveRemindersCount
        };
    }

    public async Task<IReadOnlyList<(TaskItem Task, string FirstReminderTime)>> GetTasksInRangeAsync(
        long userId,
        string startDateIso,
        string endDateIso,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<CalendarTaskRow>(new CommandDefinition(
            """
            WITH LatestHistory AS (
                SELECT task_id, note, created_at
                FROM (
                    SELECT task_id, note, created_at,
                           ROW_NUMBER() OVER (PARTITION BY task_id ORDER BY created_at DESC, id DESC) AS rn
                    FROM historico_tarefas
                )
                WHERE rn = 1
            ),
            HistoryStats AS (
                SELECT task_id, COUNT(*) AS history_count
                FROM historico_tarefas
                GROUP BY task_id
            ),
            ReminderStats AS (
                SELECT task_id,
                       COUNT(*) AS active_reminders_count,
                       MIN(CASE WHEN remind_time != '' THEN remind_time ELSE NULL END) AS first_reminder_time
                FROM lembretes_tarefas
                WHERE is_active = 1
                GROUP BY task_id
            )
            SELECT t.id AS Id,
                   t.user_id AS UserId,
                   COALESCE(t.title, '') AS Title,
                   COALESCE(t.description, '') AS Description,
                   COALESCE(t.start_date, '') AS StartDate,
                   COALESCE(t.due_date, '') AS DueDate,
                   COALESCE(t.due_time, '') AS DueTime,
                   COALESCE(t.priority, 'media') AS Priority,
                   COALESCE(t.status, 'pendente') AS Status,
                   COALESCE(t.category, '') AS Category,
                   t.reminder_enabled AS ReminderEnabled,
                   t.completed_at AS CompletedAt,
                   t.legacy_schedule_id AS LegacyScheduleId,
                   COALESCE(t.created_at, '') AS CreatedAt,
                   COALESCE(t.updated_at, '') AS UpdatedAt,
                   COALESCE(lh.note, '') AS LastUpdateNote,
                   COALESCE(lh.created_at, '') AS LastUpdateAt,
                   COALESCE(hs.history_count, 0) AS HistoryCount,
                   COALESCE(rs.active_reminders_count, 0) AS ActiveRemindersCount,
                   COALESCE(rs.first_reminder_time, '') AS FirstReminderTime
            FROM tarefas t
            LEFT JOIN LatestHistory lh ON lh.task_id = t.id
            LEFT JOIN HistoryStats hs ON hs.task_id = t.id
            LEFT JOIN ReminderStats rs ON rs.task_id = t.id
            WHERE t.user_id = @UserId
              AND COALESCE(NULLIF(t.due_date, ''), NULLIF(t.start_date, '')) >= @StartDate
              AND COALESCE(NULLIF(t.due_date, ''), NULLIF(t.start_date, '')) <= @EndDate
            ORDER BY COALESCE(NULLIF(t.due_date, ''), NULLIF(t.start_date, '')) ASC, t.due_time ASC, t.id ASC
            """,
            new { UserId = userId, StartDate = startDateIso, EndDate = endDateIso },
            cancellationToken: ct));

        return rows.Select(r => (r.ToTaskItem(), r.FirstReminderTime)).ToList();
    }

    public async Task<IReadOnlyList<(TaskItem Task, string RemindDate, string RemindTime)>> GetCustomTaskRemindersInRangeAsync(
        long userId,
        string startDateIso,
        string endDateIso,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<CalendarTaskRow>(new CommandDefinition(
            """
            WITH LatestHistory AS (
                SELECT task_id, note, created_at
                FROM (
                    SELECT task_id, note, created_at,
                           ROW_NUMBER() OVER (PARTITION BY task_id ORDER BY created_at DESC, id DESC) AS rn
                    FROM historico_tarefas
                )
                WHERE rn = 1
            ),
            HistoryStats AS (
                SELECT task_id, COUNT(*) AS history_count
                FROM historico_tarefas
                GROUP BY task_id
            ),
            ReminderStats AS (
                SELECT task_id, COUNT(*) AS active_reminders_count
                FROM lembretes_tarefas
                WHERE is_active = 1
                GROUP BY task_id
            )
            SELECT r.remind_date AS RemindDate,
                   COALESCE(r.remind_time, '') AS RemindTime,
                   t.id AS Id,
                   t.user_id AS UserId,
                   COALESCE(t.title, '') AS Title,
                   COALESCE(t.description, '') AS Description,
                   COALESCE(t.start_date, '') AS StartDate,
                   COALESCE(t.due_date, '') AS DueDate,
                   COALESCE(t.due_time, '') AS DueTime,
                   COALESCE(t.priority, 'media') AS Priority,
                   COALESCE(t.status, 'pendente') AS Status,
                   COALESCE(t.category, '') AS Category,
                   t.reminder_enabled AS ReminderEnabled,
                   t.completed_at AS CompletedAt,
                   t.legacy_schedule_id AS LegacyScheduleId,
                   COALESCE(t.created_at, '') AS CreatedAt,
                   COALESCE(t.updated_at, '') AS UpdatedAt,
                   COALESCE(lh.note, '') AS LastUpdateNote,
                   COALESCE(lh.created_at, '') AS LastUpdateAt,
                   COALESCE(hs.history_count, 0) AS HistoryCount,
                   COALESCE(rs.active_reminders_count, 0) AS ActiveRemindersCount
            FROM lembretes_tarefas r
            INNER JOIN tarefas t ON t.id = r.task_id
            LEFT JOIN LatestHistory lh ON lh.task_id = t.id
            LEFT JOIN HistoryStats hs ON hs.task_id = t.id
            LEFT JOIN ReminderStats rs ON rs.task_id = t.id
            WHERE t.user_id = @UserId
              AND r.reminder_type = 'custom'
              AND r.is_active = 1
              AND r.remind_date >= @StartDate
              AND r.remind_date <= @EndDate
            ORDER BY r.remind_date ASC, r.remind_time ASC
            """,
            new { UserId = userId, StartDate = startDateIso, EndDate = endDateIso },
            cancellationToken: ct));

        return rows.Select(r => (r.ToTaskItem(), r.RemindDate, r.RemindTime)).ToList();
    }
}
