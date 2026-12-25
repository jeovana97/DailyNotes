using System.Globalization;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.RichEditor;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.Services;

public interface ICalendarService
{
    Task<Dictionary<string, List<CalendarEventDto>>> GetEventsForRangeAsync(
        long userId,
        string startDateIso,
        string endDateIso,
        string eventFilter = "all",
        DateTime? now = null,
        CancellationToken ct = default);

    Task<Dictionary<string, List<CalendarEventDto>>> GetEventsForMonthAsync(
        long userId,
        int year,
        int month,
        string eventFilter = "all",
        DateTime? now = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<CalendarEventDto>> GetEventsForDateAsync(
        long userId,
        string dateIso,
        string eventFilter = "all",
        DateTime? now = null,
        CancellationToken ct = default);

    CalendarMonthSummaryDto SummarizeEvents(
        IReadOnlyDictionary<string, List<CalendarEventDto>> eventsByDate,
        string? monthPrefix = null);
}

public sealed class CalendarService : ICalendarService
{
    private readonly ICalendarRepository _repo;

    public CalendarService(ICalendarRepository repo)
    {
        _repo = repo;
    }

    /// <summary>
    /// Classificação oficial do Calendário: um registro de <c>tarefas</c> aparece como Agendamento
    /// quando possui horário marcado, lembrete ativo ou origem em agendamento legado.
    /// </summary>
    public static bool IsTaskClassifiedAsSchedule(TaskItem task) =>
        task.LegacyScheduleId.HasValue ||
        !string.IsNullOrWhiteSpace(task.DueTime) ||
        task.ReminderEnabled ||
        task.ActiveRemindersCount > 0;

    public async Task<Dictionary<string, List<CalendarEventDto>>> GetEventsForRangeAsync(
        long userId,
        string startDateIso,
        string endDateIso,
        string eventFilter = "all",
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var refNow = now ?? DateTime.Now;
        var filt = (eventFilter ?? "all").Trim().ToLowerInvariant();
        var byDate = new Dictionary<string, List<CalendarEventDto>>(StringComparer.Ordinal);

        void AddEvent(CalendarEventDto ev)
        {
            if (string.IsNullOrWhiteSpace(ev.DateIso)) return;
            if (filt != "all" && !string.Equals(ev.EventType, filt, StringComparison.Ordinal)) return;

            if (!byDate.TryGetValue(ev.DateIso, out var list))
            {
                list = [];
                byDate[ev.DateIso] = list;
            }
            list.Add(ev);
        }

        // Executa consultas necessárias em paralelo (SQLite WAL suporta leituras concorrentes)
        var diariesTask = filt is "all" or "note"
            ? _repo.GetDiariesInRangeAsync(userId, startDateIso, endDateIso, ct)
            : Task.FromResult<IReadOnlyList<DiaryEntry>>([]);

        var legacySchedulesTask = filt is "all" or "schedule"
            ? _repo.GetUnmigratedLegacySchedulesInRangeAsync(userId, startDateIso, endDateIso, ct)
            : Task.FromResult<IReadOnlyList<LegacySchedule>>([]);

        var tasksTask = filt is "all" or "schedule" or "task"
            ? _repo.GetTasksInRangeAsync(userId, startDateIso, endDateIso, ct)
            : Task.FromResult<IReadOnlyList<(TaskItem, string)>>([]);

        var customRemTask = filt is "all" or "schedule"
            ? _repo.GetCustomTaskRemindersInRangeAsync(userId, startDateIso, endDateIso, ct)
            : Task.FromResult<IReadOnlyList<(TaskItem, string, string)>>([]);

        await Task.WhenAll(diariesTask, legacySchedulesTask, tasksTask, customRemTask);

        // 1. Notas do Diário
        foreach (var entry in diariesTask.Result)
        {
            var ev = BuildNoteEvent(entry);
            if (ev is not null) AddEvent(ev);
        }

        // 2. Schedules legados ainda não migrados (sem duplicar registros já em tarefas)
        foreach (var sched in legacySchedulesTask.Result)
        {
            AddEvent(BuildLegacyScheduleEvent(sched, refNow));
        }

        // 3. Tarefas e Agendamentos da tabela tarefas
        var taskPrimaryDates = new Dictionary<long, string>();
        foreach (var (task, firstRemTime) in tasksTask.Result)
        {
            var targetDate = !string.IsNullOrWhiteSpace(task.DueDate) ? task.DueDate.Trim() : task.StartDate.Trim();
            if (string.IsNullOrEmpty(targetDate)) continue;

            taskPrimaryDates[task.Id] = targetDate;
            var evTime = task.DueTime.Trim();
            if (string.IsNullOrEmpty(evTime) && IsTaskClassifiedAsSchedule(task))
            {
                evTime = firstRemTime.Trim();
            }

            AddEvent(BuildTaskEvent(task, targetDate, refNow, overrideType: null, overrideTime: evTime, source: "task"));
        }

        // 4. Lembretes customizados cuja data difere da data principal da tarefa
        var seenRemKeys = new HashSet<(long TaskId, string Date, string Time)>();
        foreach (var (task, remDate, remTime) in customRemTask.Result)
        {
            var cleanDate = remDate.Trim();
            var cleanTime = remTime.Trim();
            if (string.IsNullOrEmpty(cleanDate)) continue;

            var primaryDate = taskPrimaryDates.TryGetValue(task.Id, out var pd)
                ? pd
                : (!string.IsNullOrWhiteSpace(task.DueDate) ? task.DueDate.Trim() : task.StartDate.Trim());

            if (string.Equals(cleanDate, primaryDate, StringComparison.Ordinal)) continue;
            if (!seenRemKeys.Add((task.Id, cleanDate, cleanTime))) continue;

            var subtitle = !string.IsNullOrWhiteSpace(task.DueDate)
                ? $"Lembrete agendado (prazo: {DateFormatterBr.FormatDateBr(task.DueDate)})"
                : "Lembrete agendado da tarefa";

            AddEvent(BuildTaskEvent(
                task,
                cleanDate,
                refNow,
                overrideType: "schedule",
                overrideTime: cleanTime,
                source: "task_reminder",
                extraSubtitle: subtitle));
        }

        // Ordena eventos de cada dia: Agendamentos (por hora) → Tarefas (por urgência) → Notas
        foreach (var key in byDate.Keys.ToList())
        {
            byDate[key] = SortDayEvents(byDate[key]);
        }

        return byDate;
    }

    public Task<Dictionary<string, List<CalendarEventDto>>> GetEventsForMonthAsync(
        long userId,
        int year,
        int month,
        string eventFilter = "all",
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var lastDay = DateTime.DaysInMonth(year, month);
        var startIso = $"{year:0000}-{month:00}-01";
        var endIso = $"{year:0000}-{month:00}-{lastDay:00}";
        return GetEventsForRangeAsync(userId, startIso, endIso, eventFilter, now, ct);
    }

    public async Task<IReadOnlyList<CalendarEventDto>> GetEventsForDateAsync(
        long userId,
        string dateIso,
        string eventFilter = "all",
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var dict = await GetEventsForRangeAsync(userId, dateIso, dateIso, eventFilter, now, ct);
        return dict.TryGetValue(dateIso, out var list) ? list : [];
    }

    public CalendarMonthSummaryDto SummarizeEvents(
        IReadOnlyDictionary<string, List<CalendarEventDto>> eventsByDate,
        string? monthPrefix = null)
    {
        int total = 0, notes = 0, schedules = 0, tasks = 0, days = 0;

        foreach (var (dateIso, list) in eventsByDate)
        {
            if (!string.IsNullOrEmpty(monthPrefix) && !dateIso.StartsWith(monthPrefix, StringComparison.Ordinal))
            {
                continue;
            }
            if (list.Count > 0) days++;
            foreach (var ev in list)
            {
                total++;
                switch (ev.EventType)
                {
                    case "note": notes++; break;
                    case "schedule": schedules++; break;
                    case "task": tasks++; break;
                }
            }
        }

        return new CalendarMonthSummaryDto(total, notes, schedules, tasks, days);
    }

    private static CalendarEventDto? BuildNoteEvent(DiaryEntry entry)
    {
        var content = entry.Content ?? string.Empty;
        var imgCount = RichFormattingCodec.ExtractImagePaths(entry.FormattingJson).Count;
        if (string.IsNullOrWhiteSpace(content) && imgCount == 0) return null;

        var words = string.IsNullOrWhiteSpace(content)
            ? 0
            : content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

        var firstLine = content.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => !string.IsNullOrEmpty(l)) ?? string.Empty;

        var title = !string.IsNullOrEmpty(firstLine)
            ? (firstLine.Length > 60 ? firstLine[..60] + "..." : firstLine)
            : $"Anotação com {imgCount} {(imgCount == 1 ? "imagem" : "imagens")}";

        var subParts = new List<string>();
        if (words > 0) subParts.Add($"{words} {(words == 1 ? "palavra" : "palavras")}");
        if (imgCount > 0) subParts.Add($"🖼️ {imgCount} {(imgCount == 1 ? "imagem" : "imagens")}");
        if (!string.IsNullOrWhiteSpace(entry.UpdatedAt)) subParts.Add($"Alterado: {DateFormatterBr.FormatTimestampBr(entry.UpdatedAt)}");

        return new CalendarEventDto(
            EventType: "note",
            DateIso: entry.EntryDate,
            Title: title,
            Source: "diary",
            ItemId: entry.Id,
            Subtitle: string.Join(" | ", subParts),
            ImageCount: imgCount,
            WordCount: words,
            DiaryObj: entry);
    }

    private static CalendarEventDto BuildLegacyScheduleEvent(LegacySchedule sched, DateTime now)
    {
        var todayIso = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var nowHm = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        var st = (sched.Status ?? "pendente").Trim().ToLowerInvariant();
        var isCompleted = st is "concluido" or "concluida";
        var isCanceled = st is "cancelado" or "cancelada";
        var isOverdue = st == "pendente" && !string.IsNullOrWhiteSpace(sched.ScheduleDate) &&
                        (string.CompareOrdinal(sched.ScheduleDate, todayIso) < 0 ||
                         (sched.ScheduleDate == todayIso && !string.IsNullOrWhiteSpace(sched.ScheduleTime) &&
                          string.CompareOrdinal(sched.ScheduleTime, nowHm) < 0));

        var preview = string.Join(' ', (sched.Content ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (preview.Length > 120) preview = preview[..117] + "...";

        return new CalendarEventDto(
            EventType: "schedule",
            DateIso: sched.ScheduleDate,
            Title: sched.Title,
            Source: "schedule",
            ItemId: sched.Id,
            TimeStr: (sched.ScheduleTime ?? string.Empty).Trim(),
            Status: st,
            Priority: DomainEnumParser.NormalizeTaskPriority(sched.Priority),
            Subtitle: preview,
            IsOverdue: isOverdue,
            IsCompleted: isCompleted,
            IsCanceled: isCanceled,
            ScheduleObj: sched);
    }

    private static CalendarEventDto BuildTaskEvent(
        TaskItem task,
        string targetDate,
        DateTime now,
        string? overrideType = null,
        string? overrideTime = null,
        string source = "task",
        string extraSubtitle = "")
    {
        var evType = overrideType ?? (IsTaskClassifiedAsSchedule(task) ? "schedule" : "task");
        var timeStr = (overrideTime ?? task.DueTime ?? string.Empty).Trim();

        var subtitle = extraSubtitle;
        if (string.IsNullOrEmpty(subtitle))
        {
            if (!string.IsNullOrWhiteSpace(task.LastUpdateNote))
            {
                var cleanLast = string.Join(' ', task.LastUpdateNote.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                subtitle = "Último andamento: " + (cleanLast.Length > 110 ? cleanLast[..107] + "..." : cleanLast);
            }
            else if (!string.IsNullOrWhiteSpace(task.Description))
            {
                var cleanDesc = string.Join(' ', task.Description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                subtitle = cleanDesc.Length > 110 ? cleanDesc[..107] + "..." : cleanDesc;
            }
        }

        return new CalendarEventDto(
            EventType: evType,
            DateIso: targetDate,
            Title: task.Title,
            Source: source,
            ItemId: task.Id,
            TimeStr: timeStr,
            Status: task.Status,
            Priority: task.Priority,
            Subtitle: subtitle,
            IsOverdue: TaskPresentationHelper.IsOverdue(task, now),
            IsCompleted: task.Status == "concluida",
            IsCanceled: task.Status == "cancelada",
            Category: task.Category,
            HistoryCount: task.HistoryCount,
            TaskObj: task);
    }

    private static List<CalendarEventDto> SortDayEvents(List<CalendarEventDto> events)
    {
        static int TypeRank(string t) => t switch
        {
            "schedule" => 0,
            "task" => 1,
            "note" => 2,
            _ => 9
        };

        return events
            .OrderBy(e => TypeRank(e.EventType))
            .ThenBy(e => (e.IsCompleted || e.IsCanceled) ? 1 : 0)
            .ThenBy(e => e.IsOverdue ? 0 : 1)
            .ThenBy(e => string.IsNullOrEmpty(e.TimeStr) ? "99:99" : e.TimeStr, StringComparer.Ordinal)
            .ThenByDescending(e => !string.IsNullOrEmpty(e.Priority) ? TaskPresentationHelper.GetPriorityWeight(e.Priority) : 0)
            .ThenBy(e => (e.Title ?? string.Empty).ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(e => e.ItemId ?? 0)
            .ToList();
    }
}
