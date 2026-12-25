using System.Data.Common;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;
using Dapper;
using Microsoft.Data.Sqlite;

namespace DailyNotes.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositório SQLite/Dapper para <c>tarefas</c>, <c>historico_tarefas</c> (append-only)
/// e <c>lembretes_tarefas</c>, usando CTEs agregadas no lugar de subqueries correlacionadas.
/// </summary>
public sealed class TaskRepository : ITaskRepository
{
    private readonly ISqliteConnectionFactory _connectionFactory;

    private const string TaskWithStatsCte = """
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
        SELECT t.id AS Id,
               t.user_id AS UserId,
               t.title AS Title,
               t.title_normalized AS TitleNormalized,
               COALESCE(t.description, '') AS Description,
               COALESCE(t.description_normalized, '') AS DescriptionNormalized,
               COALESCE(t.start_date, '') AS StartDate,
               COALESCE(t.due_date, '') AS DueDate,
               COALESCE(t.due_time, '') AS DueTime,
               COALESCE(t.priority, 'media') AS Priority,
               COALESCE(t.status, 'pendente') AS Status,
               COALESCE(t.category, '') AS Category,
               COALESCE(t.category_normalized, '') AS CategoryNormalized,
               t.reminder_enabled AS ReminderEnabled,
               t.completed_at AS CompletedAt,
               t.legacy_schedule_id AS LegacyScheduleId,
               COALESCE(t.created_at, '') AS CreatedAt,
               COALESCE(t.updated_at, '') AS UpdatedAt,
               COALESCE(lh.note, '') AS LastUpdateNote,
               COALESCE(lh.created_at, '') AS LastUpdateAt,
               COALESCE(hs.history_count, 0) AS HistoryCount,
               COALESCE(rs.active_reminders_count, 0) AS ActiveRemindersCount
        FROM tarefas t
        LEFT JOIN LatestHistory lh ON lh.task_id = t.id
        LEFT JOIN HistoryStats hs ON hs.task_id = t.id
        LEFT JOIN ReminderStats rs ON rs.task_id = t.id
        """;

    public TaskRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<long> CreateTaskWithHistoryAndRemindersAsync(
        TaskItem task,
        string initialHistoryNote,
        IReadOnlyList<TaskReminderInputDto>? reminders,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var taskId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO tarefas (
                user_id, title, title_normalized, description, description_normalized,
                start_date, due_date, due_time, priority, status,
                category, category_normalized, reminder_enabled,
                completed_at, legacy_schedule_id, created_at, updated_at
            )
            VALUES (
                @UserId, @Title, @TitleNormalized, @Description, @DescriptionNormalized,
                @StartDate, @DueDate, @DueTime, @Priority, @Status,
                @Category, @CategoryNormalized, @ReminderEnabled,
                @CompletedAt, NULL, @CreatedAt, @UpdatedAt
            );
            SELECT last_insert_rowid();
            """,
            new
            {
                task.UserId,
                task.Title,
                task.TitleNormalized,
                task.Description,
                task.DescriptionNormalized,
                task.StartDate,
                task.DueDate,
                task.DueTime,
                task.Priority,
                task.Status,
                task.Category,
                task.CategoryNormalized,
                ReminderEnabled = task.ReminderEnabled ? 1 : 0,
                task.CompletedAt,
                task.CreatedAt,
                task.UpdatedAt
            },
            transaction: tx,
            cancellationToken: ct));

        await InsertHistoryEntryInternalAsync(conn, tx, taskId, task.Status, initialHistoryNote, task.CreatedAt, ct);

        if (reminders is not null)
        {
            await SyncRemindersInternalAsync(
                conn,
                tx,
                taskId,
                task.ReminderEnabled ? reminders : [],
                task.Status,
                task.CreatedAt,
                ct);
        }

        await tx.CommitAsync(ct);
        return taskId;
    }

    public async Task<bool> UpdateTaskWithStatusHistoryAndRemindersAsync(
        TaskItem updatedTask,
        string? statusChangeHistoryNote,
        IReadOnlyList<TaskReminderInputDto>? reminders,
        bool syncRemindersExplicitly,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var affected = await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tarefas
            SET title = @Title,
                title_normalized = @TitleNormalized,
                description = @Description,
                description_normalized = @DescriptionNormalized,
                start_date = @StartDate,
                due_date = @DueDate,
                due_time = @DueTime,
                priority = @Priority,
                status = @Status,
                category = @Category,
                category_normalized = @CategoryNormalized,
                reminder_enabled = @ReminderEnabled,
                completed_at = @CompletedAt,
                updated_at = @UpdatedAt
            WHERE id = @Id AND user_id = @UserId
            """,
            new
            {
                updatedTask.Id,
                updatedTask.UserId,
                updatedTask.Title,
                updatedTask.TitleNormalized,
                updatedTask.Description,
                updatedTask.DescriptionNormalized,
                updatedTask.StartDate,
                updatedTask.DueDate,
                updatedTask.DueTime,
                updatedTask.Priority,
                updatedTask.Status,
                updatedTask.Category,
                updatedTask.CategoryNormalized,
                ReminderEnabled = updatedTask.ReminderEnabled ? 1 : 0,
                updatedTask.CompletedAt,
                updatedTask.UpdatedAt
            },
            transaction: tx,
            cancellationToken: ct));

        if (affected == 0)
        {
            await tx.RollbackAsync(ct);
            return false;
        }

        if (!string.IsNullOrWhiteSpace(statusChangeHistoryNote))
        {
            await InsertHistoryEntryInternalAsync(
                conn, tx, updatedTask.Id, updatedTask.Status, statusChangeHistoryNote, updatedTask.UpdatedAt, ct);
        }

        if (syncRemindersExplicitly)
        {
            await SyncRemindersInternalAsync(
                conn,
                tx,
                updatedTask.Id,
                updatedTask.ReminderEnabled ? (reminders ?? []) : [],
                updatedTask.Status,
                updatedTask.UpdatedAt,
                ct);
        }
        else
        {
            var activeFlag = updatedTask.ReminderEnabled && updatedTask.Status is "pendente" or "em_andamento" ? 1 : 0;
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE lembretes_tarefas SET is_active = @Active, updated_at = @Now WHERE task_id = @TaskId",
                new { Active = activeFlag, Now = updatedTask.UpdatedAt, TaskId = updatedTask.Id },
                transaction: tx,
                cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<bool> UpdateTaskStatusWithHistoryAsync(
        long taskId,
        long userId,
        string newStatus,
        string? completedAt,
        string historyNote,
        bool remindersShouldBeActive,
        string nowTimestamp,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var affected = await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tarefas
            SET status = @Status, completed_at = @CompletedAt, updated_at = @Now
            WHERE id = @TaskId AND user_id = @UserId
            """,
            new { Status = newStatus, CompletedAt = completedAt, Now = nowTimestamp, TaskId = taskId, UserId = userId },
            transaction: tx,
            cancellationToken: ct));

        if (affected == 0)
        {
            await tx.RollbackAsync(ct);
            return false;
        }

        await InsertHistoryEntryInternalAsync(conn, tx, taskId, newStatus, historyNote, nowTimestamp, ct);

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE lembretes_tarefas SET is_active = @Active, updated_at = @Now WHERE task_id = @TaskId",
            new { Active = remindersShouldBeActive ? 1 : 0, Now = nowTimestamp, TaskId = taskId },
            transaction: tx,
            cancellationToken: ct));

        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<TaskHistoryEntry?> AddProgressUpdateAsync(
        long taskId,
        long userId,
        string note,
        string effectiveStatus,
        string? completedAt,
        bool statusChanged,
        bool remindersShouldBeActive,
        string nowTimestamp,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var affected = await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tarefas
            SET status = @Status, completed_at = @CompletedAt, updated_at = @Now
            WHERE id = @TaskId AND user_id = @UserId
            """,
            new { Status = effectiveStatus, CompletedAt = completedAt, Now = nowTimestamp, TaskId = taskId, UserId = userId },
            transaction: tx,
            cancellationToken: ct));

        if (affected == 0)
        {
            await tx.RollbackAsync(ct);
            return null;
        }

        var entry = await InsertHistoryEntryInternalAsync(conn, tx, taskId, effectiveStatus, note, nowTimestamp, ct);

        if (statusChanged)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE lembretes_tarefas SET is_active = @Active, updated_at = @Now WHERE task_id = @TaskId",
                new { Active = remindersShouldBeActive ? 1 : 0, Now = nowTimestamp, TaskId = taskId },
                transaction: tx,
                cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
        return entry;
    }

    public async Task<bool> DeleteTaskAsync(long taskId, long userId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM tarefas WHERE id = @TaskId AND user_id = @UserId",
            new { TaskId = taskId, UserId = userId },
            cancellationToken: ct));
        return affected > 0;
    }

    public async Task<TaskItem?> GetTaskByIdAsync(long taskId, long userId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var sql = $"{TaskWithStatsCte}\nWHERE t.id = @TaskId AND t.user_id = @UserId";
        var item = await conn.QuerySingleOrDefaultAsync<TaskItem>(new CommandDefinition(
            sql, new { TaskId = taskId, UserId = userId }, cancellationToken: ct));

        if (item is not null)
        {
            item.Priority = DomainEnumParser.NormalizeTaskPriority(item.Priority);
            item.Status = DomainEnumParser.NormalizeTaskStatus(item.Status);
        }
        return item;
    }

    public async Task<TaskItem?> GetTaskByLegacyScheduleIdAsync(long legacyScheduleId, long userId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var taskId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT id FROM tarefas WHERE legacy_schedule_id = @LegacyId AND user_id = @UserId LIMIT 1",
            new { LegacyId = legacyScheduleId, UserId = userId },
            cancellationToken: ct));

        return taskId.HasValue ? await GetTaskByIdAsync(taskId.Value, userId, ct) : null;
    }

    public async Task<IReadOnlyList<TaskItem>> ListTasksAsync(
        long userId,
        TaskFilterDto filter,
        DateTime referenceNow,
        CancellationToken ct = default)
    {
        var todayIso = referenceNow.ToString("yyyy-MM-dd");
        var nowHm = referenceNow.ToString("HH:mm");

        var where = new List<string> { "t.user_id = @UserId" };
        var p = new DynamicParameters();
        p.Add("UserId", userId);

        var tab = (filter.Tab ?? "todas").Trim().ToLowerInvariant();
        switch (tab)
        {
            case "abertas":
            case "em_aberto":
                where.Add("t.status IN ('pendente', 'em_andamento')");
                break;
            case "pendentes":
                where.Add("t.status = 'pendente'");
                break;
            case "em_andamento":
                where.Add("t.status = 'em_andamento'");
                break;
            case "concluidas":
                where.Add("t.status = 'concluida'");
                break;
            case "canceladas":
                where.Add("t.status = 'cancelada'");
                break;
            case "hoje":
                where.Add("t.status IN ('pendente', 'em_andamento') AND t.due_date = @TodayIso");
                p.Add("TodayIso", todayIso);
                break;
            case "proximos_dias":
                where.Add("t.status IN ('pendente', 'em_andamento') AND t.due_date != '' AND t.due_date > @TodayIso");
                p.Add("TodayIso", todayIso);
                break;
            case "atrasadas":
                where.Add("t.status IN ('pendente', 'em_andamento') AND t.due_date != '' AND (t.due_date < @TodayIso OR (t.due_date = @TodayIso AND t.due_time != '' AND t.due_time < @NowHm))");
                p.Add("TodayIso", todayIso);
                p.Add("NowHm", nowHm);
                break;
        }

        if (!string.IsNullOrWhiteSpace(filter.StatusFilter) &&
            filter.StatusFilter.Trim().ToLowerInvariant() is not ("todos" or "todas"))
        {
            where.Add("t.status = @StatusFilter");
            p.Add("StatusFilter", DomainEnumParser.NormalizeTaskStatus(filter.StatusFilter));
        }

        if (!string.IsNullOrWhiteSpace(filter.PriorityFilter) &&
            filter.PriorityFilter.Trim().ToLowerInvariant() is not ("todos" or "todas"))
        {
            where.Add("t.priority = @PriorityFilter");
            p.Add("PriorityFilter", DomainEnumParser.NormalizeTaskPriority(filter.PriorityFilter));
        }

        if (!string.IsNullOrWhiteSpace(filter.CategoryFilter) &&
            !string.Equals(filter.CategoryFilter.Trim(), "todas", StringComparison.OrdinalIgnoreCase))
        {
            where.Add("t.category_normalized = @CatFilter");
            p.Add("CatFilter", TextNormalizer.NormalizeText(filter.CategoryFilter));
        }

        if (!string.IsNullOrWhiteSpace(filter.DateFromIso))
        {
            where.Add("t.due_date != '' AND t.due_date >= @DateFrom");
            p.Add("DateFrom", filter.DateFromIso.Trim());
        }

        if (!string.IsNullOrWhiteSpace(filter.DateToIso))
        {
            where.Add("t.due_date != '' AND t.due_date <= @DateTo");
            p.Add("DateTo", filter.DateToIso.Trim());
        }

        var normSearch = TextNormalizer.NormalizeText(filter.SearchQuery);
        if (!string.IsNullOrEmpty(normSearch))
        {
            where.Add(
                """
                (
                    instr(t.title_normalized, @Q) > 0
                    OR instr(t.description_normalized, @Q) > 0
                    OR instr(t.category_normalized, @Q) > 0
                    OR EXISTS (
                        SELECT 1 FROM historico_tarefas h
                        WHERE h.task_id = t.id AND instr(h.note_normalized, @Q) > 0
                    )
                )
                """);
            p.Add("Q", normSearch);
        }

        var sql = $"{TaskWithStatsCte}\nWHERE {string.Join(" AND ", where)}";

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var list = (await conn.QueryAsync<TaskItem>(new CommandDefinition(sql, p, cancellationToken: ct))).ToList();
        foreach (var item in list)
        {
            item.Priority = DomainEnumParser.NormalizeTaskPriority(item.Priority);
            item.Status = DomainEnumParser.NormalizeTaskStatus(item.Status);
        }
        return list;
    }

    public async Task<TaskSummaryCountsDto> GetSummaryCountsAsync(
        long userId,
        DateTime referenceNow,
        CancellationToken ct = default)
    {
        var todayIso = referenceNow.ToString("yyyy-MM-dd");
        var nowHm = referenceNow.ToString("HH:mm");

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<(string Status, string DueDate, string DueTime)>(new CommandDefinition(
            "SELECT COALESCE(status, 'pendente'), COALESCE(due_date, ''), COALESCE(due_time, '') FROM tarefas WHERE user_id = @UserId",
            new { UserId = userId },
            cancellationToken: ct));

        int total = 0, pend = 0, prog = 0, done = 0, canc = 0, over = 0, today = 0, upcoming = 0;

        foreach (var (rawStatus, dueDate, dueTime) in rows)
        {
            total++;
            var st = DomainEnumParser.NormalizeTaskStatus(rawStatus);
            switch (st)
            {
                case "pendente": pend++; break;
                case "em_andamento": prog++; break;
                case "concluida": done++; break;
                case "cancelada": canc++; break;
            }

            if (st is "pendente" or "em_andamento" && !string.IsNullOrEmpty(dueDate))
            {
                var cmp = string.CompareOrdinal(dueDate, todayIso);
                if (cmp < 0 || (cmp == 0 && !string.IsNullOrEmpty(dueTime) && string.CompareOrdinal(dueTime, nowHm) < 0))
                {
                    over++;
                }

                if (cmp == 0) today++;
                else if (cmp > 0) upcoming++;
            }
        }

        return new TaskSummaryCountsDto(total, pend, prog, done, canc, over, today, upcoming);
    }

    public async Task<IReadOnlyList<string>> ListCategoriesAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var cats = await conn.QueryAsync<string>(new CommandDefinition(
            """
            SELECT DISTINCT category
            FROM tarefas
            WHERE user_id = @UserId AND category != ''
            ORDER BY category COLLATE NOCASE ASC
            """,
            new { UserId = userId },
            cancellationToken: ct));

        return cats.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
    }

    public async Task<IReadOnlyList<TaskHistoryEntry>> ListHistoryAsync(
        long taskId,
        bool descending = false,
        CancellationToken ct = default)
    {
        var dir = descending ? "DESC" : "ASC";
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<TaskHistoryEntry>(new CommandDefinition(
            $"""
            SELECT id AS Id,
                   task_id AS TaskId,
                   COALESCE(status_at_time, 'pendente') AS StatusAtTime,
                   COALESCE(note, '') AS Note,
                   COALESCE(note_normalized, '') AS NoteNormalized,
                   COALESCE(created_at, '') AS CreatedAt
            FROM historico_tarefas
            WHERE task_id = @TaskId
            ORDER BY created_at {dir}, id {dir}
            """,
            new { TaskId = taskId },
            cancellationToken: ct));

        return rows.ToList();
    }

    public async Task<IReadOnlyList<TaskReminder>> ListRemindersAsync(long taskId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<TaskReminder>(new CommandDefinition(
            """
            SELECT id AS Id,
                   task_id AS TaskId,
                   COALESCE(reminder_type, 'custom') AS ReminderType,
                   COALESCE(remind_date, '') AS RemindDate,
                   COALESCE(remind_time, '09:00') AS RemindTime,
                   COALESCE(advance_minutes, 0) AS AdvanceMinutes,
                   COALESCE(repeat_interval, 'none') AS RepeatInterval,
                   is_active AS IsActive,
                   is_sent AS IsSent,
                   last_notified_date AS LastNotifiedDate,
                   notified_at AS NotifiedAt,
                   COALESCE(created_at, '') AS CreatedAt,
                   COALESCE(updated_at, '') AS UpdatedAt
            FROM lembretes_tarefas
            WHERE task_id = @TaskId
            ORDER BY
                CASE reminder_type
                    WHEN 'custom' THEN 1
                    WHEN 'due_day' THEN 2
                    WHEN 'advance' THEN 3
                    WHEN 'overdue' THEN 4
                    ELSE 5
                END,
                remind_date ASC,
                remind_time ASC,
                id ASC
            """,
            new { TaskId = taskId },
            cancellationToken: ct));

        return rows.ToList();
    }

    private sealed class ActiveReminderJoinRow
    {
        public long RId { get; set; }
        public long RTaskId { get; set; }
        public string RType { get; set; } = "custom";
        public string RDate { get; set; } = string.Empty;
        public string RTime { get; set; } = "09:00";
        public int RAdv { get; set; }
        public string RRepeat { get; set; } = "none";
        public bool RActive { get; set; }
        public bool RSent { get; set; }
        public string? RLastDate { get; set; }
        public string? RNotifiedAt { get; set; }
        public string RCreatedAt { get; set; } = string.Empty;
        public string RUpdatedAt { get; set; } = string.Empty;

        public long TId { get; set; }
        public long TUserId { get; set; }
        public string TTitle { get; set; } = string.Empty;
        public string TDescription { get; set; } = string.Empty;
        public string TStartDate { get; set; } = string.Empty;
        public string TDueDate { get; set; } = string.Empty;
        public string TDueTime { get; set; } = string.Empty;
        public string TPriority { get; set; } = "media";
        public string TStatus { get; set; } = "pendente";
        public string TCategory { get; set; } = string.Empty;
        public bool TReminderEnabled { get; set; }
        public string? TCompletedAt { get; set; }
        public long? TLegacyId { get; set; }
        public string TCreatedAt { get; set; } = string.Empty;
        public string TUpdatedAt { get; set; } = string.Empty;
    }

    public async Task<IReadOnlyList<(TaskItem Task, TaskReminder Reminder)>> ListActiveRemindersForOpenTasksAsync(
        long? userId,
        CancellationToken ct = default)
    {
        var sql = """
            SELECT r.id AS RId, r.task_id AS RTaskId, COALESCE(r.reminder_type, 'custom') AS RType,
                   COALESCE(r.remind_date, '') AS RDate, COALESCE(r.remind_time, '09:00') AS RTime,
                   COALESCE(r.advance_minutes, 0) AS RAdv, COALESCE(r.repeat_interval, 'none') AS RRepeat,
                   r.is_active AS RActive, r.is_sent AS RSent,
                   r.last_notified_date AS RLastDate, r.notified_at AS RNotifiedAt,
                   COALESCE(r.created_at, '') AS RCreatedAt, COALESCE(r.updated_at, '') AS RUpdatedAt,
                   t.id AS TId, t.user_id AS TUserId, COALESCE(t.title, '') AS TTitle,
                   COALESCE(t.description, '') AS TDescription, COALESCE(t.start_date, '') AS TStartDate,
                   COALESCE(t.due_date, '') AS TDueDate, COALESCE(t.due_time, '') AS TDueTime,
                   COALESCE(t.priority, 'media') AS TPriority, COALESCE(t.status, 'pendente') AS TStatus,
                   COALESCE(t.category, '') AS TCategory, t.reminder_enabled AS TReminderEnabled,
                   t.completed_at AS TCompletedAt, t.legacy_schedule_id AS TLegacyId,
                   COALESCE(t.created_at, '') AS TCreatedAt, COALESCE(t.updated_at, '') AS TUpdatedAt
            FROM lembretes_tarefas r
            INNER JOIN tarefas t ON t.id = r.task_id
            WHERE r.is_active = 1
              AND t.reminder_enabled = 1
              AND t.status IN ('pendente', 'em_andamento')
            """;

        var p = new DynamicParameters();
        if (userId.HasValue)
        {
            sql += " AND t.user_id = @UserId";
            p.Add("UserId", userId.Value);
        }
        sql += " ORDER BY t.id ASC, r.id ASC";

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<ActiveReminderJoinRow>(new CommandDefinition(sql, p, cancellationToken: ct));

        return rows.Select(r => (
            new TaskItem
            {
                Id = r.TId,
                UserId = r.TUserId,
                Title = r.TTitle,
                Description = r.TDescription,
                StartDate = r.TStartDate,
                DueDate = r.TDueDate,
                DueTime = r.TDueTime,
                Priority = DomainEnumParser.NormalizeTaskPriority(r.TPriority),
                Status = DomainEnumParser.NormalizeTaskStatus(r.TStatus),
                Category = r.TCategory,
                ReminderEnabled = r.TReminderEnabled,
                CompletedAt = r.TCompletedAt,
                LegacyScheduleId = r.TLegacyId,
                CreatedAt = r.TCreatedAt,
                UpdatedAt = r.TUpdatedAt
            },
            new TaskReminder
            {
                Id = r.RId,
                TaskId = r.RTaskId,
                ReminderType = r.RType,
                RemindDate = r.RDate,
                RemindTime = r.RTime,
                AdvanceMinutes = r.RAdv,
                RepeatInterval = r.RRepeat,
                IsActive = r.RActive,
                IsSent = r.RSent,
                LastNotifiedDate = r.RLastDate,
                NotifiedAt = r.RNotifiedAt,
                CreatedAt = r.RCreatedAt,
                UpdatedAt = r.RUpdatedAt
            })).ToList();
    }

    public async Task ApplyDispatchedReminderUpdatesAsync(
        IReadOnlyList<ReminderDispatchDbUpdate> updates,
        CancellationToken ct = default)
    {
        if (updates.Count == 0) return;

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        foreach (var u in updates)
        {
            if (!string.IsNullOrEmpty(u.NextRemindDateIso))
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    UPDATE lembretes_tarefas
                    SET remind_date = @NextDate, is_sent = 0, last_notified_date = @LastDate,
                        notified_at = @Now, updated_at = @Now
                    WHERE id = @Id
                    """,
                    new { NextDate = u.NextRemindDateIso, LastDate = u.LastNotifiedDateIso, Now = u.NotifiedAtTimestamp, Id = u.ReminderId },
                    transaction: tx,
                    cancellationToken: ct));
            }
            else if (u.MarkAsSent)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    UPDATE lembretes_tarefas
                    SET is_sent = 1, last_notified_date = @LastDate,
                        notified_at = @Now, updated_at = @Now
                    WHERE id = @Id
                    """,
                    new { LastDate = u.LastNotifiedDateIso, Now = u.NotifiedAtTimestamp, Id = u.ReminderId },
                    transaction: tx,
                    cancellationToken: ct));
            }
            else
            {
                // overdue: mantém is_sent=0 e grava last_notified_date para não repetir no mesmo dia
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    UPDATE lembretes_tarefas
                    SET last_notified_date = @LastDate, notified_at = @Now, updated_at = @Now
                    WHERE id = @Id
                    """,
                    new { LastDate = u.LastNotifiedDateIso, Now = u.NotifiedAtTimestamp, Id = u.ReminderId },
                    transaction: tx,
                    cancellationToken: ct));
            }
        }

        await tx.CommitAsync(ct);
    }

    public async Task<(bool Success, string Message)> SnoozeTaskReminderAsync(
        long taskId,
        string newDateIso,
        string newTimeHm,
        string nowTimestamp,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var status = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT status FROM tarefas WHERE id = @TaskId",
            new { TaskId = taskId },
            cancellationToken: ct));

        if (status is null) return (false, "Tarefa não encontrada.");
        var normStatus = DomainEnumParser.NormalizeTaskStatus(status);
        if (normStatus is "concluida" or "cancelada")
        {
            return (false, "Não é possível adiar lembrete de tarefa concluída ou cancelada.");
        }

        await using var tx = await conn.BeginTransactionAsync(ct);

        var existingCustomId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT id FROM lembretes_tarefas WHERE task_id = @TaskId AND reminder_type = 'custom' ORDER BY id ASC LIMIT 1",
            new { TaskId = taskId },
            transaction: tx,
            cancellationToken: ct));

        if (existingCustomId.HasValue)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE lembretes_tarefas
                SET remind_date = @NewDate, remind_time = @NewTime,
                    is_active = 1, is_sent = 0, notified_at = NULL, updated_at = @Now
                WHERE id = @Id
                """,
                new { NewDate = newDateIso, NewTime = newTimeHm, Now = nowTimestamp, Id = existingCustomId.Value },
                transaction: tx,
                cancellationToken: ct));
        }
        else
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO lembretes_tarefas (
                    task_id, reminder_type, remind_date, remind_time,
                    advance_minutes, repeat_interval, is_active, is_sent,
                    last_notified_date, notified_at, created_at, updated_at
                )
                VALUES (@TaskId, 'custom', @NewDate, @NewTime, 0, 'none', 1, 0, NULL, NULL, @Now, @Now)
                """,
                new { TaskId = taskId, NewDate = newDateIso, NewTime = newTimeHm, Now = nowTimestamp },
                transaction: tx,
                cancellationToken: ct));
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE tarefas SET reminder_enabled = 1, updated_at = @Now WHERE id = @TaskId",
            new { Now = nowTimestamp, TaskId = taskId },
            transaction: tx,
            cancellationToken: ct));

        await tx.CommitAsync(ct);
        return (true, $"Lembrete adiado para {DateFormatterBr.FormatDateBr(newDateIso)} às {newTimeHm}.");
    }

    private static async Task<TaskHistoryEntry> InsertHistoryEntryInternalAsync(
        SqliteConnection conn,
        DbTransaction tx,
        long taskId,
        string statusAtTime,
        string note,
        string timestamp,
        CancellationToken ct)
    {
        var normNote = TextNormalizer.NormalizeText(note);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO historico_tarefas (task_id, status_at_time, note, note_normalized, created_at)
            VALUES (@TaskId, @Status, @Note, @NoteNorm, @CreatedAt);
            SELECT last_insert_rowid();
            """,
            new { TaskId = taskId, Status = statusAtTime, Note = note, NoteNorm = normNote, CreatedAt = timestamp },
            transaction: tx,
            cancellationToken: ct));

        return new TaskHistoryEntry
        {
            Id = id,
            TaskId = taskId,
            StatusAtTime = statusAtTime,
            Note = note,
            NoteNormalized = normNote,
            CreatedAt = timestamp
        };
    }

    private static async Task SyncRemindersInternalAsync(
        SqliteConnection conn,
        DbTransaction tx,
        long taskId,
        IReadOnlyList<TaskReminderInputDto> reminders,
        string taskStatus,
        string nowTimestamp,
        CancellationToken ct)
    {
        var taskIsOpen = taskStatus is "pendente" or "em_andamento";

        var existing = (await conn.QueryAsync<TaskReminder>(new CommandDefinition(
            """
            SELECT id AS Id, task_id AS TaskId, COALESCE(reminder_type, 'custom') AS ReminderType,
                   COALESCE(remind_date, '') AS RemindDate, COALESCE(remind_time, '09:00') AS RemindTime,
                   COALESCE(advance_minutes, 0) AS AdvanceMinutes, COALESCE(repeat_interval, 'none') AS RepeatInterval,
                   is_active AS IsActive, is_sent AS IsSent
            FROM lembretes_tarefas
            WHERE task_id = @TaskId
            """,
            new { TaskId = taskId },
            transaction: tx,
            cancellationToken: ct))).ToList();

        static string Signature(string type, string date, string time, int adv, string repeat) =>
            $"{type}|{date}|{time}|{adv}|{repeat}";

        var existingBySig = new Dictionary<string, TaskReminder>(StringComparer.Ordinal);
        foreach (var er in existing)
        {
            existingBySig[Signature(er.ReminderType, er.RemindDate, er.RemindTime, er.AdvanceMinutes, er.RepeatInterval)] = er;
        }

        var keepIds = new HashSet<long>();
        var seenSigs = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in reminders)
        {
            var type = (raw.ReminderType ?? "custom").Trim().ToLowerInvariant();
            var date = type == "custom" ? (raw.RemindDate ?? string.Empty).Trim() : string.Empty;
            var time = string.IsNullOrWhiteSpace(raw.RemindTime) ? "09:00" : raw.RemindTime.Trim();
            var adv = type == "advance" ? Math.Max(1, raw.AdvanceMinutes <= 0 ? 60 : raw.AdvanceMinutes) : 0;
            var rep = type == "custom" ? DomainEnumParser.NormalizeRepeatInterval(raw.RepeatInterval) : "none";
            var isActive = raw.IsActive && taskIsOpen ? 1 : 0;

            var sig = Signature(type, date, time, adv, rep);
            if (!seenSigs.Add(sig)) continue;

            if (existingBySig.TryGetValue(sig, out var matched))
            {
                // Preserva is_sent, notified_at e last_notified_date dos lembretes inalterados!
                keepIds.Add(matched.Id);
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE lembretes_tarefas SET is_active = @Active, updated_at = @Now WHERE id = @Id",
                    new { Active = isActive, Now = nowTimestamp, Id = matched.Id },
                    transaction: tx,
                    cancellationToken: ct));
            }
            else
            {
                var newId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
                    """
                    INSERT INTO lembretes_tarefas (
                        task_id, reminder_type, remind_date, remind_time,
                        advance_minutes, repeat_interval, is_active, is_sent,
                        last_notified_date, notified_at, created_at, updated_at
                    )
                    VALUES (@TaskId, @Type, @Date, @Time, @Adv, @Rep, @Active, 0, NULL, NULL, @Now, @Now);
                    SELECT last_insert_rowid();
                    """,
                    new { TaskId = taskId, Type = type, Date = date, Time = time, Adv = adv, Rep = rep, Active = isActive, Now = nowTimestamp },
                    transaction: tx,
                    cancellationToken: ct));
                keepIds.Add(newId);
            }
        }

        foreach (var er in existing)
        {
            if (!keepIds.Contains(er.Id))
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "DELETE FROM lembretes_tarefas WHERE id = @Id",
                    new { er.Id },
                    transaction: tx,
                    cancellationToken: ct));
            }
        }
    }
}
