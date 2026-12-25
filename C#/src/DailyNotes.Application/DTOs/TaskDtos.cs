using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.DTOs;

public sealed record TaskReminderInputDto(
    string ReminderType = "custom",
    string RemindDate = "",
    string RemindTime = "09:00",
    int AdvanceMinutes = 0,
    string RepeatInterval = "none",
    bool IsActive = true);

public sealed record TaskCreateOrUpdateDto(
    string Title,
    string Description = "",
    string StartDate = "",
    string DueDate = "",
    string DueTime = "",
    string Priority = "media",
    string Status = "pendente",
    string Category = "",
    bool ReminderEnabled = false,
    IReadOnlyList<TaskReminderInputDto>? Reminders = null);

public sealed record TaskFilterDto(
    string Tab = "todas",
    string SearchQuery = "",
    string? StatusFilter = null,
    string? PriorityFilter = null,
    string? CategoryFilter = null,
    string? DateFromIso = null,
    string? DateToIso = null,
    string SortBy = "due_date",
    bool SortDesc = false);

public sealed record TaskSummaryCountsDto(
    int Total,
    int Pendentes,
    int EmAndamento,
    int Concluidas,
    int Canceladas,
    int Atrasadas,
    int Hoje,
    int ProximosDias)
{
    public int Abertas => Pendentes + EmAndamento;
}

public sealed record TaskDetailDto(
    TaskItem Task,
    IReadOnlyList<TaskHistoryEntry> History,
    IReadOnlyList<TaskReminder> Reminders);

public sealed record DispatchedReminderDto(
    TaskItem Task,
    TaskReminder Reminder,
    string Title,
    string Message,
    string Reason);

public sealed record ToastActionCommand(
    string Action, // "open_task" | "snooze_task" | "open" | "snooze"
    long? TaskId,
    int Minutes = 10);

public static class TaskPresentationHelper
{
    public static int GetPriorityWeight(string? priority) => (priority ?? "media").Trim().ToLowerInvariant() switch
    {
        "baixa" => 1,
        "media" or "média" or "normal" => 2,
        "alta" => 3,
        "urgente" => 4,
        _ => 2
    };

    public static string GetStatusLabel(string? status) => (status ?? "pendente").Trim().ToLowerInvariant() switch
    {
        "pendente" => "Pendente",
        "em_andamento" => "Em andamento",
        "concluida" or "concluido" => "Concluída",
        "cancelada" or "cancelado" => "Cancelada",
        "notificado" => "Notificado",
        _ => "Pendente"
    };

    public static string GetStatusIcon(string? status) => (status ?? "pendente").Trim().ToLowerInvariant() switch
    {
        "pendente" => "🕒",
        "em_andamento" => "🚀",
        "concluida" or "concluido" => "✅",
        "cancelada" or "cancelado" => "🚫",
        _ => "🕒"
    };

    public static string GetStatusColorHex(string? status) => (status ?? "pendente").Trim().ToLowerInvariant() switch
    {
        "pendente" => "#D97706",
        "em_andamento" => "#2563EB",
        "concluida" or "concluido" => "#059669",
        "cancelada" or "cancelado" => "#64748B",
        _ => "#D97706"
    };

    public static string GetPriorityLabel(string? priority) => (priority ?? "media").Trim().ToLowerInvariant() switch
    {
        "baixa" => "Baixa",
        "media" or "média" or "normal" => "Média",
        "alta" => "Alta",
        "urgente" => "Urgente",
        _ => "Média"
    };

    public static string GetPriorityIcon(string? priority) => (priority ?? "media").Trim().ToLowerInvariant() switch
    {
        "baixa" => "🟢",
        "media" or "média" or "normal" => "🔵",
        "alta" => "🟠",
        "urgente" => "🔴",
        _ => "🔵"
    };

    public static string GetPriorityColorHex(string? priority) => (priority ?? "media").Trim().ToLowerInvariant() switch
    {
        "baixa" => "#10B981",
        "media" or "média" or "normal" => "#3B82F6",
        "alta" => "#F59E0B",
        "urgente" => "#EF4444",
        _ => "#3B82F6"
    };

    public static string GetReminderTypeLabel(string? reminderType) => (reminderType ?? "custom").Trim().ToLowerInvariant() switch
    {
        "custom" => "Data/Hora específica",
        "due_day" => "No dia do vencimento",
        "advance" => "Aviso antecipado",
        "overdue" => "Aviso diário de atraso",
        _ => reminderType ?? "Personalizado"
    };

    public static string GetRepeatLabel(string? repeat) => (repeat ?? "none").Trim().ToLowerInvariant() switch
    {
        "daily" => "Diário",
        "weekly" => "Semanal",
        "monthly" => "Mensal",
        _ => "Não repetir"
    };

    public static string FormatAdvanceLabel(int minutes)
    {
        if (minutes <= 0) return "60 min antes";
        if (minutes % 1440 == 0)
        {
            var days = minutes / 1440;
            return days == 1 ? "1 dia antes" : $"{days} dias antes";
        }
        if (minutes % 60 == 0)
        {
            var hrs = minutes / 60;
            return hrs == 1 ? "1 hora antes" : $"{hrs} horas antes";
        }
        return $"{minutes} min antes";
    }

    public static bool IsOverdue(TaskItem task, DateTime? now = null)
    {
        if (task.Status is not ("pendente" or "em_andamento")) return false;
        if (string.IsNullOrWhiteSpace(task.DueDate)) return false;

        var refNow = now ?? DateTime.Now;
        var todayIso = refNow.ToString("yyyy-MM-dd");
        var nowHm = refNow.ToString("HH:mm");

        var cmp = string.CompareOrdinal(task.DueDate, todayIso);
        if (cmp < 0) return true;
        if (cmp == 0 && !string.IsNullOrWhiteSpace(task.DueTime))
        {
            return string.CompareOrdinal(task.DueTime, nowHm) < 0;
        }
        return false;
    }

    public static string FormatDueDisplay(TaskItem task)
    {
        if (string.IsNullOrWhiteSpace(task.DueDate)) return "Sem prazo";
        var br = DateFormatterBr.FormatDateBr(task.DueDate);
        return string.IsNullOrWhiteSpace(task.DueTime) ? br : $"{br} às {task.DueTime}";
    }

    public static string DescribeReminder(TaskReminder reminder)
    {
        var type = reminder.ReminderType;
        var status = !reminder.IsActive
            ? "Inativo"
            : (reminder.IsSent && type != "overdue" ? "Enviado" : "Ativo");

        return type switch
        {
            "custom" => $"⏰ {DateFormatterBr.FormatDateBr(reminder.RemindDate)} às {reminder.RemindTime}" +
                        (reminder.RepeatInterval != "none" ? $" ({GetRepeatLabel(reminder.RepeatInterval)})" : string.Empty) +
                        $" [{status}]",
            "due_day" => $"📅 No dia do vencimento às {reminder.RemindTime} [{status}]",
            "advance" => $"⏳ {FormatAdvanceLabel(reminder.AdvanceMinutes)} do prazo [{status}]",
            "overdue" => $"🚨 Aviso diário de atraso às {reminder.RemindTime} [{status}]",
            _ => $"🔔 Lembrete [{status}]"
        };
    }
}
