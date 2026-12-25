using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.DTOs;

public sealed record CalendarEventDto(
    string EventType, // "note" | "schedule" | "task"
    string DateIso,
    string Title,
    string Source,    // "diary" | "schedule" | "task" | "task_reminder"
    long? ItemId,
    string TimeStr = "",
    string Status = "",
    string Priority = "",
    string Subtitle = "",
    bool IsOverdue = false,
    bool IsCompleted = false,
    bool IsCanceled = false,
    string Category = "",
    int HistoryCount = 0,
    int ImageCount = 0,
    int WordCount = 0,
    DiaryEntry? DiaryObj = null,
    TaskItem? TaskObj = null,
    LegacySchedule? ScheduleObj = null)
{
    public string Icon => EventType switch
    {
        "note" => "📝",
        "schedule" => IsCompleted ? "✔️" : (IsOverdue ? "🚨" : "⏰"),
        _ => IsCompleted ? "✅" : (IsCanceled ? "🚫" : (IsOverdue ? "🚨" : (Status == "em_andamento" ? "🚀" : "☑️")))
    };

    public string TypeLabel => EventType switch
    {
        "note" => "Nota",
        "schedule" => "Agendamento",
        "task" => "Tarefa",
        _ => EventType
    };

    public string StatusLabel => string.IsNullOrWhiteSpace(Status) ? string.Empty : TaskPresentationHelper.GetStatusLabel(Status);
    public string PriorityLabel => string.IsNullOrWhiteSpace(Priority) ? string.Empty : TaskPresentationHelper.GetPriorityLabel(Priority);
    public string DisplayDateBr => DateFormatterBr.FormatDateBr(DateIso);

    public string ChipText
    {
        get
        {
            var cleanTitle = string.Join(' ', (Title ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return string.IsNullOrWhiteSpace(TimeStr)
                ? $"{Icon} {cleanTitle}"
                : $"{Icon} {TimeStr} {cleanTitle}";
        }
    }

    public string AccentHex => EventType switch
    {
        "note" => "#2563EB",
        "schedule" => IsOverdue ? "#DC2626" : (IsCompleted ? "#059669" : "#7C3AED"),
        _ => IsOverdue ? "#DC2626" : (IsCompleted ? "#059669" : (IsCanceled ? "#64748B" : "#D97706"))
    };
}

public sealed record CalendarMonthSummaryDto(
    int Total,
    int Notes,
    int Schedules,
    int Tasks,
    int DaysWithEvents);
