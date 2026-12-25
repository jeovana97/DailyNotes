using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Application.Services;

public interface ITaskService
{
    Task<OperationResult<TaskDetailDto>> CreateTaskAsync(long userId, TaskCreateOrUpdateDto input, DateTime? now = null, CancellationToken ct = default);
    Task<OperationResult<TaskDetailDto>> UpdateTaskAsync(long userId, long taskId, TaskCreateOrUpdateDto input, DateTime? now = null, CancellationToken ct = default);
    Task<OperationResult> ChangeStatusAsync(long userId, long taskId, string newStatus, string note = "", DateTime? now = null, CancellationToken ct = default);
    Task<OperationResult> CompleteTaskAsync(long userId, long taskId, string note = "", DateTime? now = null, CancellationToken ct = default);
    Task<OperationResult> ReopenTaskAsync(long userId, long taskId, string targetStatus = "pendente", string note = "", DateTime? now = null, CancellationToken ct = default);
    Task<OperationResult<TaskHistoryEntry>> AddProgressUpdateAsync(long userId, long taskId, string note, string? newStatus = null, DateTime? now = null, CancellationToken ct = default);
    Task<OperationResult> DeleteTaskAsync(long userId, long taskId, CancellationToken ct = default);

    Task<TaskDetailDto?> GetTaskDetailAsync(long userId, long taskId, CancellationToken ct = default);
    Task<TaskDetailDto?> GetTaskByLegacyScheduleIdAsync(long userId, long legacyScheduleId, CancellationToken ct = default);
    Task<IReadOnlyList<TaskItem>> ListTasksAsync(long userId, TaskFilterDto? filter = null, DateTime? now = null, CancellationToken ct = default);
    Task<TaskSummaryCountsDto> GetSummaryCountsAsync(long userId, DateTime? now = null, CancellationToken ct = default);
    Task<IReadOnlyList<string>> ListCategoriesAsync(long userId, CancellationToken ct = default);
    Task<IReadOnlyList<TaskHistoryEntry>> ListHistoryAsync(long taskId, bool descending = false, CancellationToken ct = default);
    Task<IReadOnlyList<TaskReminder>> ListRemindersAsync(long taskId, CancellationToken ct = default);
}

public sealed class TaskService : ITaskService
{
    private readonly ITaskRepository _repo;
    private readonly ILogger<TaskService> _logger;

    public TaskService(ITaskRepository repo, ILogger<TaskService> logger)
    {
        _repo = repo;
        _logger = logger;
    }

    public static (bool Ok, string ValueOrError) ValidateOptionalDateIso(string? dateIso, string fieldLabel)
    {
        var raw = (dateIso ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw)) return (true, string.Empty);

        if (DateFormatterBr.TryParseIsoDate(raw, out var d))
        {
            return (true, d.ToString("yyyy-MM-dd"));
        }

        if (DateFormatterBr.TryParseBrDate(raw, out var br))
        {
            return (true, br.ToString("yyyy-MM-dd"));
        }

        return (false, $"{fieldLabel} inválida. Use o formato DD/MM/AAAA.");
    }

    public static (bool Ok, string ValueOrError) ValidateOptionalTimeHm(string? timeStr, string defaultIfEmpty = "")
    {
        var raw = (timeStr ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw)) return (true, defaultIfEmpty);

        var parts = raw.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m))
        {
            return (false, "Horário inválido. Use o formato HH:MM (ex: 14:30).");
        }

        if (h is < 0 or > 23 || m is < 0 or > 59)
        {
            return (false, "Horário inválido. A hora deve estar entre 00 e 23 e os minutos entre 00 e 59.");
        }

        return (true, $"{h:00}:{m:00}");
    }

    public static (bool Ok, IReadOnlyList<TaskReminderInputDto> Normalized, string Error) ValidateReminders(
        IReadOnlyList<TaskReminderInputDto>? reminders)
    {
        if (reminders is null) return (true, [], string.Empty);

        var validTypes = new HashSet<string>(StringComparer.Ordinal) { "custom", "due_day", "advance", "overdue" };
        var result = new List<TaskReminderInputDto>(reminders.Count);

        foreach (var raw in reminders)
        {
            var type = (raw.ReminderType ?? "custom").Trim().ToLowerInvariant();
            if (!validTypes.Contains(type))
            {
                return (false, [], $"Tipo de lembrete inválido: {type}");
            }

            var (okT, normTime) = ValidateOptionalTimeHm(raw.RemindTime, "09:00");
            if (!okT) return (false, [], normTime);

            var date = string.Empty;
            if (type == "custom")
            {
                var (okD, normDate) = ValidateOptionalDateIso(raw.RemindDate, "Data do lembrete");
                if (!okD || string.IsNullOrEmpty(normDate))
                {
                    return (false, [], string.IsNullOrEmpty(normDate) ? "Informe a data do lembrete personalizado." : normDate);
                }
                date = normDate;
            }

            var adv = type == "advance" ? Math.Max(1, raw.AdvanceMinutes <= 0 ? 60 : raw.AdvanceMinutes) : 0;
            var rep = type == "custom" ? DomainEnumParser.NormalizeRepeatInterval(raw.RepeatInterval) : "none";

            result.Add(new TaskReminderInputDto(type, date, normTime, adv, rep, raw.IsActive));
        }

        return (true, result, string.Empty);
    }

    public async Task<OperationResult<TaskDetailDto>> CreateTaskAsync(
        long userId,
        TaskCreateOrUpdateDto input,
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var cleanTitle = (input.Title ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanTitle))
        {
            return OperationResult<TaskDetailDto>.Fail("Informe um título para a tarefa.");
        }

        var (okStart, normStart) = ValidateOptionalDateIso(input.StartDate, "Data de início");
        if (!okStart) return OperationResult<TaskDetailDto>.Fail(normStart);

        var (okDue, normDue) = ValidateOptionalDateIso(input.DueDate, "Data prevista");
        if (!okDue) return OperationResult<TaskDetailDto>.Fail(normDue);

        var (okTime, normTime) = ValidateOptionalTimeHm(input.DueTime);
        if (!okTime) return OperationResult<TaskDetailDto>.Fail(normTime);

        var refDt = now ?? DateTime.Now;
        var nowTs = refDt.ToString("yyyy-MM-dd HH:mm:ss");
        if (string.IsNullOrEmpty(normStart)) normStart = refDt.ToString("yyyy-MM-dd");

        var normPriority = DomainEnumParser.NormalizeTaskPriority(input.Priority);
        var normStatus = DomainEnumParser.NormalizeTaskStatus(input.Status);
        var cleanDesc = (input.Description ?? string.Empty).Trim();
        var cleanCat = (input.Category ?? string.Empty).Trim();
        var completedAt = normStatus == "concluida" ? nowTs : null;

        IReadOnlyList<TaskReminderInputDto> effectiveReminders;
        if (input.Reminders is not null)
        {
            var (okRem, validatedRems, remErr) = ValidateReminders(input.Reminders);
            if (!okRem) return OperationResult<TaskDetailDto>.Fail(remErr);
            effectiveReminders = validatedRems;
        }
        else if (input.ReminderEnabled && !string.IsNullOrEmpty(normDue))
        {
            effectiveReminders =
            [
                new TaskReminderInputDto(
                    ReminderType: "custom",
                    RemindDate: normDue,
                    RemindTime: string.IsNullOrEmpty(normTime) ? "09:00" : normTime,
                    RepeatInterval: "none",
                    IsActive: true)
            ];
        }
        else
        {
            effectiveReminders = [];
        }

        var hasActiveReminder = input.ReminderEnabled && effectiveReminders.Count > 0;

        var entity = new TaskItem
        {
            UserId = userId,
            Title = cleanTitle,
            TitleNormalized = TextNormalizer.NormalizeText(cleanTitle),
            Description = cleanDesc,
            DescriptionNormalized = TextNormalizer.NormalizeText(cleanDesc),
            StartDate = normStart,
            DueDate = normDue,
            DueTime = normTime,
            Priority = normPriority,
            Status = normStatus,
            Category = cleanCat,
            CategoryNormalized = TextNormalizer.NormalizeText(cleanCat),
            ReminderEnabled = hasActiveReminder,
            CompletedAt = completedAt,
            CreatedAt = nowTs,
            UpdatedAt = nowTs
        };

        var newId = await _repo.CreateTaskWithHistoryAndRemindersAsync(
            entity,
            "Tarefa cadastrada.",
            hasActiveReminder ? effectiveReminders : [],
            ct);

        _logger.LogInformation("Tarefa criada: Id={TaskId}, UserId={UserId}, Status={Status}", newId, userId, normStatus);

        var detail = await GetTaskDetailAsync(userId, newId, ct);
        return detail is not null
            ? OperationResult<TaskDetailDto>.Ok(detail, "Tarefa cadastrada com sucesso!")
            : OperationResult<TaskDetailDto>.Fail("Não foi possível carregar a tarefa recém-criada.");
    }

    public async Task<OperationResult<TaskDetailDto>> UpdateTaskAsync(
        long userId,
        long taskId,
        TaskCreateOrUpdateDto input,
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var cleanTitle = (input.Title ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanTitle))
        {
            return OperationResult<TaskDetailDto>.Fail("Informe um título para a tarefa.");
        }

        var (okStart, normStart) = ValidateOptionalDateIso(input.StartDate, "Data de início");
        if (!okStart) return OperationResult<TaskDetailDto>.Fail(normStart);

        var (okDue, normDue) = ValidateOptionalDateIso(input.DueDate, "Data prevista");
        if (!okDue) return OperationResult<TaskDetailDto>.Fail(normDue);

        var (okTime, normTime) = ValidateOptionalTimeHm(input.DueTime);
        if (!okTime) return OperationResult<TaskDetailDto>.Fail(normTime);

        var existing = await _repo.GetTaskByIdAsync(taskId, userId, ct);
        if (existing is null)
        {
            return OperationResult<TaskDetailDto>.Fail("Tarefa não encontrada.");
        }

        IReadOnlyList<TaskReminderInputDto>? validatedReminders = null;
        if (input.Reminders is not null)
        {
            var (okRem, normRems, remErr) = ValidateReminders(input.Reminders);
            if (!okRem) return OperationResult<TaskDetailDto>.Fail(remErr);
            validatedReminders = normRems;
        }

        var refDt = now ?? DateTime.Now;
        var nowTs = refDt.ToString("yyyy-MM-dd HH:mm:ss");
        var oldStatus = DomainEnumParser.NormalizeTaskStatus(existing.Status);
        var normStatus = DomainEnumParser.NormalizeTaskStatus(input.Status);
        var normPriority = DomainEnumParser.NormalizeTaskPriority(input.Priority);
        var cleanDesc = (input.Description ?? string.Empty).Trim();
        var cleanCat = (input.Category ?? string.Empty).Trim();

        var completedAt = existing.CompletedAt;
        if (normStatus == "concluida" && oldStatus != "concluida")
        {
            completedAt = nowTs;
        }
        else if (normStatus != "concluida" && oldStatus == "concluida")
        {
            completedAt = null;
        }

        if (string.IsNullOrEmpty(normStart))
        {
            normStart = !string.IsNullOrEmpty(existing.StartDate)
                ? existing.StartDate
                : (existing.CreatedAt.Length >= 10 ? existing.CreatedAt[..10] : refDt.ToString("yyyy-MM-dd"));
        }

        var remFlag = input.ReminderEnabled && (validatedReminders is null || validatedReminders.Count > 0);

        string? statusHistNote = null;
        if (normStatus != oldStatus)
        {
            statusHistNote = normStatus == "concluida"
                ? "Tarefa marcada como concluída."
                : oldStatus is "concluida" or "cancelada" && normStatus is "pendente" or "em_andamento"
                    ? $"Tarefa reaberta com status {TaskPresentationHelper.GetStatusLabel(normStatus)}."
                    : $"Status alterado de {TaskPresentationHelper.GetStatusLabel(oldStatus)} para {TaskPresentationHelper.GetStatusLabel(normStatus)}.";
        }

        var updated = new TaskItem
        {
            Id = taskId,
            UserId = userId,
            Title = cleanTitle,
            TitleNormalized = TextNormalizer.NormalizeText(cleanTitle),
            Description = cleanDesc,
            DescriptionNormalized = TextNormalizer.NormalizeText(cleanDesc),
            StartDate = normStart,
            DueDate = normDue,
            DueTime = normTime,
            Priority = normPriority,
            Status = normStatus,
            Category = cleanCat,
            CategoryNormalized = TextNormalizer.NormalizeText(cleanCat),
            ReminderEnabled = remFlag,
            CompletedAt = completedAt,
            UpdatedAt = nowTs
        };

        var ok = await _repo.UpdateTaskWithStatusHistoryAndRemindersAsync(
            updated,
            statusHistNote,
            validatedReminders,
            syncRemindersExplicitly: input.Reminders is not null,
            ct);

        if (!ok) return OperationResult<TaskDetailDto>.Fail("Tarefa não encontrada.");

        var detail = await GetTaskDetailAsync(userId, taskId, ct);
        return detail is not null
            ? OperationResult<TaskDetailDto>.Ok(detail, "Tarefa atualizada com sucesso!")
            : OperationResult<TaskDetailDto>.Fail("Não foi possível recarregar a tarefa.");
    }

    public async Task<OperationResult> ChangeStatusAsync(
        long userId,
        long taskId,
        string newStatus,
        string note = "",
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var existing = await _repo.GetTaskByIdAsync(taskId, userId, ct);
        if (existing is null) return OperationResult.Fail("Tarefa não encontrada.");

        var oldStatus = DomainEnumParser.NormalizeTaskStatus(existing.Status);
        var normStatus = DomainEnumParser.NormalizeTaskStatus(newStatus);
        var customNote = (note ?? string.Empty).Trim();

        if (oldStatus == normStatus && string.IsNullOrEmpty(customNote))
        {
            return OperationResult.Ok($"A tarefa já está com status {TaskPresentationHelper.GetStatusLabel(normStatus)}.");
        }

        var refDt = now ?? DateTime.Now;
        var nowTs = refDt.ToString("yyyy-MM-dd HH:mm:ss");

        var completedAt = existing.CompletedAt;
        if (normStatus == "concluida") completedAt = nowTs;
        else if (oldStatus == "concluida") completedAt = null;

        var histNote = !string.IsNullOrEmpty(customNote)
            ? customNote
            : normStatus == "concluida"
                ? "Tarefa concluída."
                : oldStatus is "concluida" or "cancelada" && normStatus is "pendente" or "em_andamento"
                    ? $"Tarefa reaberta ({TaskPresentationHelper.GetStatusLabel(normStatus)})."
                    : normStatus == "cancelada"
                        ? "Tarefa cancelada."
                        : $"Status alterado de {TaskPresentationHelper.GetStatusLabel(oldStatus)} para {TaskPresentationHelper.GetStatusLabel(normStatus)}.";

        var remindersActive = existing.ReminderEnabled && normStatus is "pendente" or "em_andamento";
        var ok = await _repo.UpdateTaskStatusWithHistoryAsync(
            taskId, userId, normStatus, completedAt, histNote, remindersActive, nowTs, ct);

        return ok
            ? OperationResult.Ok($"Status atualizado para {TaskPresentationHelper.GetStatusLabel(normStatus)}.")
            : OperationResult.Fail("Tarefa não encontrada.");
    }

    public Task<OperationResult> CompleteTaskAsync(long userId, long taskId, string note = "", DateTime? now = null, CancellationToken ct = default) =>
        ChangeStatusAsync(userId, taskId, "concluida", note, now, ct);

    public Task<OperationResult> ReopenTaskAsync(long userId, long taskId, string targetStatus = "pendente", string note = "", DateTime? now = null, CancellationToken ct = default)
    {
        var dest = DomainEnumParser.NormalizeTaskStatus(targetStatus);
        if (dest is not ("pendente" or "em_andamento")) dest = "pendente";
        return ChangeStatusAsync(userId, taskId, dest, note, now, ct);
    }

    public async Task<OperationResult<TaskHistoryEntry>> AddProgressUpdateAsync(
        long userId,
        long taskId,
        string note,
        string? newStatus = null,
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var cleanNote = (note ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanNote))
        {
            return OperationResult<TaskHistoryEntry>.Fail("Digite uma informação ou observação de andamento.");
        }

        var existing = await _repo.GetTaskByIdAsync(taskId, userId, ct);
        if (existing is null) return OperationResult<TaskHistoryEntry>.Fail("Tarefa não encontrada.");

        var refDt = now ?? DateTime.Now;
        var nowTs = refDt.ToString("yyyy-MM-dd HH:mm:ss");

        var oldStatus = DomainEnumParser.NormalizeTaskStatus(existing.Status);
        var effectiveStatus = !string.IsNullOrWhiteSpace(newStatus)
            ? DomainEnumParser.NormalizeTaskStatus(newStatus)
            : oldStatus;

        var completedAt = existing.CompletedAt;
        var statusChanged = effectiveStatus != oldStatus;
        if (statusChanged)
        {
            if (effectiveStatus == "concluida") completedAt = nowTs;
            else if (oldStatus == "concluida") completedAt = null;
        }

        var remindersActive = existing.ReminderEnabled && effectiveStatus is "pendente" or "em_andamento";
        var entry = await _repo.AddProgressUpdateAsync(
            taskId, userId, cleanNote, effectiveStatus, completedAt, statusChanged, remindersActive, nowTs, ct);

        return entry is not null
            ? OperationResult<TaskHistoryEntry>.Ok(entry, "Atualização registrada no histórico.")
            : OperationResult<TaskHistoryEntry>.Fail("Não foi possível registrar a atualização.");
    }

    public async Task<OperationResult> DeleteTaskAsync(long userId, long taskId, CancellationToken ct = default)
    {
        var ok = await _repo.DeleteTaskAsync(taskId, userId, ct);
        return ok
            ? OperationResult.Ok("Tarefa excluída com sucesso.")
            : OperationResult.Fail("Tarefa não encontrada.");
    }

    public async Task<TaskDetailDto?> GetTaskDetailAsync(long userId, long taskId, CancellationToken ct = default)
    {
        var task = await _repo.GetTaskByIdAsync(taskId, userId, ct);
        if (task is null) return null;

        var history = await _repo.ListHistoryAsync(taskId, descending: false, ct);
        var reminders = await _repo.ListRemindersAsync(taskId, ct);
        return new TaskDetailDto(task, history, reminders);
    }

    public async Task<TaskDetailDto?> GetTaskByLegacyScheduleIdAsync(long userId, long legacyScheduleId, CancellationToken ct = default)
    {
        var task = await _repo.GetTaskByLegacyScheduleIdAsync(legacyScheduleId, userId, ct);
        if (task is null) return null;

        var history = await _repo.ListHistoryAsync(task.Id, descending: false, ct);
        var reminders = await _repo.ListRemindersAsync(task.Id, ct);
        return new TaskDetailDto(task, history, reminders);
    }

    public async Task<IReadOnlyList<TaskItem>> ListTasksAsync(
        long userId,
        TaskFilterDto? filter = null,
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var effFilter = filter ?? new TaskFilterDto();
        var items = await _repo.ListTasksAsync(userId, effFilter, now ?? DateTime.Now, ct);
        return SortTasks(items, effFilter.SortBy, effFilter.SortDesc);
    }

    public Task<TaskSummaryCountsDto> GetSummaryCountsAsync(long userId, DateTime? now = null, CancellationToken ct = default) =>
        _repo.GetSummaryCountsAsync(userId, now ?? DateTime.Now, ct);

    public Task<IReadOnlyList<string>> ListCategoriesAsync(long userId, CancellationToken ct = default) =>
        _repo.ListCategoriesAsync(userId, ct);

    public Task<IReadOnlyList<TaskHistoryEntry>> ListHistoryAsync(long taskId, bool descending = false, CancellationToken ct = default) =>
        _repo.ListHistoryAsync(taskId, descending, ct);

    public Task<IReadOnlyList<TaskReminder>> ListRemindersAsync(long taskId, CancellationToken ct = default) =>
        _repo.ListRemindersAsync(taskId, ct);

    public static IReadOnlyList<TaskItem> SortTasks(IReadOnlyList<TaskItem> tasks, string sortBy, bool sortDesc)
    {
        var key = (sortBy ?? "due_date").Trim().ToLowerInvariant();

        if (key == "priority")
        {
            return sortDesc
                ? tasks.OrderBy(t => TaskPresentationHelper.GetPriorityWeight(t.Priority))
                       .ThenBy(t => string.IsNullOrEmpty(t.DueDate) ? 1 : 0)
                       .ThenBy(t => string.IsNullOrEmpty(t.DueDate) ? "9999-99-99" : t.DueDate, StringComparer.Ordinal)
                       .ThenBy(t => string.IsNullOrEmpty(t.DueTime) ? "99:99" : t.DueTime, StringComparer.Ordinal)
                       .ThenBy(t => t.Id)
                       .ToList()
                : tasks.OrderByDescending(t => TaskPresentationHelper.GetPriorityWeight(t.Priority))
                       .ThenBy(t => string.IsNullOrEmpty(t.DueDate) ? 1 : 0)
                       .ThenBy(t => string.IsNullOrEmpty(t.DueDate) ? "9999-99-99" : t.DueDate, StringComparer.Ordinal)
                       .ThenBy(t => string.IsNullOrEmpty(t.DueTime) ? "99:99" : t.DueTime, StringComparer.Ordinal)
                       .ThenByDescending(t => t.Id)
                       .ToList();
        }

        if (key == "created_at")
        {
            return sortDesc
                ? tasks.OrderByDescending(t => t.CreatedAt, StringComparer.Ordinal).ThenByDescending(t => t.Id).ToList()
                : tasks.OrderBy(t => t.CreatedAt, StringComparer.Ordinal).ThenBy(t => t.Id).ToList();
        }

        if (key == "updated_at")
        {
            static string EffUpdated(TaskItem t) =>
                !string.IsNullOrEmpty(t.LastUpdateAt) ? t.LastUpdateAt : (!string.IsNullOrEmpty(t.UpdatedAt) ? t.UpdatedAt : t.CreatedAt);

            return sortDesc
                ? tasks.OrderByDescending(EffUpdated, StringComparer.Ordinal).ThenByDescending(t => t.Id).ToList()
                : tasks.OrderBy(EffUpdated, StringComparer.Ordinal).ThenBy(t => t.Id).ToList();
        }

        // Padrão: due_date mantendo tarefas sem prazo sempre no final
        var withDue = tasks.Where(t => !string.IsNullOrEmpty(t.DueDate)).ToList();
        var withoutDue = tasks.Where(t => string.IsNullOrEmpty(t.DueDate))
            .OrderByDescending(t => TaskPresentationHelper.GetPriorityWeight(t.Priority))
            .ThenBy(t => t.Id)
            .ToList();

        var orderedWithDue = sortDesc
            ? withDue.OrderByDescending(t => t.DueDate, StringComparer.Ordinal)
                     .ThenByDescending(t => string.IsNullOrEmpty(t.DueTime) ? "00:00" : t.DueTime, StringComparer.Ordinal)
                     .ThenByDescending(t => TaskPresentationHelper.GetPriorityWeight(t.Priority))
                     .ThenByDescending(t => t.Id)
                     .ToList()
            : withDue.OrderBy(t => t.DueDate, StringComparer.Ordinal)
                     .ThenBy(t => string.IsNullOrEmpty(t.DueTime) ? "99:99" : t.DueTime, StringComparer.Ordinal)
                     .ThenByDescending(t => TaskPresentationHelper.GetPriorityWeight(t.Priority))
                     .ThenBy(t => t.Id)
                     .ToList();

        orderedWithDue.AddRange(withoutDue);
        return orderedWithDue;
    }
}
