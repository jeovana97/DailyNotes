using System.Globalization;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Application.Services;

public interface ITaskReminderService
{
    Task<IReadOnlyList<DispatchedReminderDto>> CheckAndNotifyDueRemindersAsync(
        long? userId = null,
        DateTime? now = null,
        Func<DispatchedReminderDto, Task>? customDispatcher = null,
        CancellationToken ct = default);

    Task<OperationResult> SnoozeTaskReminderAsync(
        long taskId,
        int minutes = 10,
        DateTime? now = null,
        CancellationToken ct = default);
}

public sealed class TaskReminderService : ITaskReminderService
{
    private readonly ITaskRepository _taskRepo;
    private readonly IWindowsNotificationService _notificationService;
    private readonly ILogger<TaskReminderService> _logger;

    public TaskReminderService(
        ITaskRepository taskRepo,
        IWindowsNotificationService notificationService,
        ILogger<TaskReminderService> logger)
    {
        _taskRepo = taskRepo;
        _notificationService = notificationService;
        _logger = logger;
    }

    public static string AdvanceRepeatDate(string dateIso, string repeatInterval)
    {
        if (!DateFormatterBr.TryParseIsoDate(dateIso, out var dt)) return dateIso;

        var next = (repeatInterval ?? "none").Trim().ToLowerInvariant() switch
        {
            "daily" => dt.AddDays(1),
            "weekly" => dt.AddDays(7),
            "monthly" => AddOneMonthClamped(dt),
            _ => dt
        };

        return next.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static DateOnly AddOneMonthClamped(DateOnly dt)
    {
        var month = dt.Month + 1;
        var year = dt.Year;
        if (month > 12)
        {
            month = 1;
            year++;
        }

        var maxDay = DateTime.DaysInMonth(year, month);
        return new DateOnly(year, month, Math.Min(dt.Day, maxDay));
    }

    public static (bool IsDue, string Reason) EvaluateIsDue(TaskReminder reminder, TaskItem task, DateTime nowDt)
    {
        var todayIso = nowDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var nowHm = nowDt.ToString("HH:mm", CultureInfo.InvariantCulture);
        var nowTs = nowDt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        var type = (reminder.ReminderType ?? "custom").Trim().ToLowerInvariant();
        var remindTime = string.IsNullOrWhiteSpace(reminder.RemindTime) ? "09:00" : reminder.RemindTime.Trim();

        if (type == "custom")
        {
            if (reminder.IsSent || string.IsNullOrWhiteSpace(reminder.RemindDate)) return (false, string.Empty);
            var dueTs = $"{reminder.RemindDate} {remindTime}:00";
            if (string.CompareOrdinal(dueTs, nowTs) <= 0)
            {
                return (true, $"Lembrete agendado para {DateFormatterBr.FormatDateBr(reminder.RemindDate)} às {remindTime}");
            }
            return (false, string.Empty);
        }

        if (type == "due_day")
        {
            if (reminder.IsSent || string.IsNullOrWhiteSpace(task.DueDate)) return (false, string.Empty);
            var targetTime = !string.IsNullOrWhiteSpace(reminder.RemindTime)
                ? reminder.RemindTime.Trim()
                : (!string.IsNullOrWhiteSpace(task.DueTime) ? task.DueTime.Trim() : "09:00");
            var dueTs = $"{task.DueDate} {targetTime}:00";
            if (string.CompareOrdinal(dueTs, nowTs) <= 0)
            {
                return (true, $"Vence hoje ({DateFormatterBr.FormatDateBr(task.DueDate)})");
            }
            return (false, string.Empty);
        }

        if (type == "advance")
        {
            if (reminder.IsSent || string.IsNullOrWhiteSpace(task.DueDate)) return (false, string.Empty);
            var baseTime = !string.IsNullOrWhiteSpace(task.DueTime)
                ? task.DueTime.Trim()
                : remindTime;
            if (!DateTime.TryParseExact(
                    $"{task.DueDate} {baseTime}",
                    "yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var baseDt))
            {
                return (false, string.Empty);
            }

            var triggerDt = baseDt.AddMinutes(-Math.Max(1, reminder.AdvanceMinutes <= 0 ? 60 : reminder.AdvanceMinutes));
            if (nowDt >= triggerDt)
            {
                var advLabel = TaskPresentationHelper.FormatAdvanceLabel(reminder.AdvanceMinutes);
                return (true, $"Aviso antecipado ({advLabel}) — Prazo: {TaskPresentationHelper.FormatDueDisplay(task)}");
            }
            return (false, string.Empty);
        }

        if (type == "overdue")
        {
            if (!TaskPresentationHelper.IsOverdue(task, nowDt)) return (false, string.Empty);
            // Regra anti-repetição diária para tarefas atrasadas
            if (string.Equals(reminder.LastNotifiedDate, todayIso, StringComparison.Ordinal))
            {
                return (false, string.Empty);
            }
            if (string.CompareOrdinal(nowHm, remindTime) >= 0)
            {
                return (true, $"Tarefa atrasada! Prazo era {TaskPresentationHelper.FormatDueDisplay(task)}");
            }
            return (false, string.Empty);
        }

        return (false, string.Empty);
    }

    public async Task<IReadOnlyList<DispatchedReminderDto>> CheckAndNotifyDueRemindersAsync(
        long? userId = null,
        DateTime? now = null,
        Func<DispatchedReminderDto, Task>? customDispatcher = null,
        CancellationToken ct = default)
    {
        var nowDt = now ?? DateTime.Now;
        var todayIso = nowDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var nowTs = nowDt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        var activeRows = await _taskRepo.ListActiveRemindersForOpenTasksAsync(userId, ct);
        if (activeRows.Count == 0) return [];

        var dueByTask = new Dictionary<long, List<(TaskItem Task, TaskReminder Reminder, string Reason)>>();
        foreach (var (task, reminder) in activeRows)
        {
            var (isDue, reason) = EvaluateIsDue(reminder, task, nowDt);
            if (isDue)
            {
                if (!dueByTask.TryGetValue(task.Id, out var list))
                {
                    list = [];
                    dueByTask[task.Id] = list;
                }
                list.Add((task, reminder, reason));
            }
        }

        if (dueByTask.Count == 0) return [];

        var dbUpdates = new List<ReminderDispatchDbUpdate>();
        var dispatched = new List<DispatchedReminderDto>(dueByTask.Count);

        static int TypeRank(string rType) => rType switch
        {
            "overdue" => 1,
            "custom" => 2,
            "due_day" => 3,
            "advance" => 4,
            _ => 9
        };

        foreach (var (_, items) in dueByTask)
        {
            foreach (var (_, reminder, _) in items)
            {
                if (reminder.ReminderType == "custom" && reminder.RepeatInterval is "daily" or "weekly" or "monthly")
                {
                    var nextDate = AdvanceRepeatDate(reminder.RemindDate, reminder.RepeatInterval);
                    var guard = 0;
                    var remTime = string.IsNullOrWhiteSpace(reminder.RemindTime) ? "09:00" : reminder.RemindTime;
                    while (string.CompareOrdinal($"{nextDate} {remTime}:00", nowTs) <= 0 && guard < 400)
                    {
                        nextDate = AdvanceRepeatDate(nextDate, reminder.RepeatInterval);
                        guard++;
                    }
                    dbUpdates.Add(new ReminderDispatchDbUpdate(reminder.Id, nextDate, MarkAsSent: false, todayIso, nowTs));
                }
                else if (reminder.ReminderType == "overdue")
                {
                    dbUpdates.Add(new ReminderDispatchDbUpdate(reminder.Id, NextRemindDateIso: null, MarkAsSent: false, todayIso, nowTs));
                }
                else
                {
                    dbUpdates.Add(new ReminderDispatchDbUpdate(reminder.Id, NextRemindDateIso: null, MarkAsSent: true, todayIso, nowTs));
                }
            }

            // Escolhe a notificação principal mais relevante para disparar apenas 1 Toast limpo por tarefa
            items.Sort((a, b) => TypeRank(a.Reminder.ReminderType).CompareTo(TypeRank(b.Reminder.ReminderType)));
            var (primaryTask, primaryRem, primaryReason) = items[0];

            var prefix = primaryRem.ReminderType == "overdue"
                ? "🚨 Tarefa Atrasada"
                : "⏰ Tarefa — Anotações Inteligente";
            var toastTitle = $"{prefix}: {primaryTask.Title}";

            var descPreview = string.IsNullOrWhiteSpace(primaryTask.Description)
                ? string.Empty
                : primaryTask.Description.Replace("\r\n", " ").Replace('\n', ' ').Trim();
            if (descPreview.Length > 120) descPreview = descPreview[..117] + "...";

            var toastMsg = $"{primaryReason}\nPrioridade: {TaskPresentationHelper.GetPriorityLabel(primaryTask.Priority)}";
            if (!string.IsNullOrEmpty(descPreview)) toastMsg += $"\n{descPreview}";

            dispatched.Add(new DispatchedReminderDto(primaryTask, primaryRem, toastTitle, toastMsg, primaryReason));
        }

        // Persiste estado no SQLite ANTES de disparar o Toast (evita duplicação em caso de falha ou reentrada)
        await _taskRepo.ApplyDispatchedReminderUpdatesAsync(dbUpdates, ct);

        foreach (var item in dispatched)
        {
            try
            {
                if (customDispatcher is not null)
                {
                    await customDispatcher(item);
                }
                else
                {
                    await _notificationService.SendTaskNotificationAsync(item.Title, item.Message, item.Task.Id, playSound: true, ct);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Falha ao disparar notificação Toast da tarefa {TaskId}.", item.Task.Id);
            }
        }

        return dispatched;
    }

    public async Task<OperationResult> SnoozeTaskReminderAsync(
        long taskId,
        int minutes = 10,
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var mins = Math.Max(1, minutes);
        var refDt = now ?? DateTime.Now;
        var targetDt = refDt.AddMinutes(mins);
        var (ok, msg) = await _taskRepo.SnoozeTaskReminderAsync(
            taskId,
            targetDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            targetDt.ToString("HH:mm", CultureInfo.InvariantCulture),
            refDt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ct);

        return ok ? OperationResult.Ok(msg) : OperationResult.Fail(msg);
    }

    public static ToastActionCommand? ParseToastProtocolUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return null;
        var clean = rawUrl.Trim();
        if (!clean.StartsWith("dailynotes://", StringComparison.OrdinalIgnoreCase) &&
            !clean.StartsWith("dailynotes-dev://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!Uri.TryCreate(clean, UriKind.Absolute, out var uri)) return null;

        var actionPath = $"{uri.Host}{uri.AbsolutePath}".Trim('/').ToLowerInvariant();
        var query = ParseQueryString(uri.Query);

        long? id = query.TryGetValue("id", out var idStr) && long.TryParse(idStr, out var parsedId)
            ? parsedId
            : null;
        var minutes = query.TryGetValue("minutes", out var minStr) && int.TryParse(minStr, out var parsedMin)
            ? Math.Max(1, parsedMin)
            : 10;

        return actionPath switch
        {
            "task/open" => new ToastActionCommand("open_task", id),
            "task/snooze" => new ToastActionCommand("snooze_task", id, minutes),
            "schedule/open" or "open" => new ToastActionCommand("open", id),
            "schedule/snooze" or "snooze" => new ToastActionCommand("snooze", id, minutes),
            _ => null
        };
    }

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query)) return dict;

        var trimmed = query.TrimStart('?');
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2)
            {
                dict[Uri.UnescapeDataString(kv[0])] = Uri.UnescapeDataString(kv[1]);
            }
        }
        return dict;
    }
}
