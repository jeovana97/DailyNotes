using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.ViewModels;

public sealed partial class CalendarDayCellViewModel : ObservableObject
{
    public string DateIso { get; init; } = string.Empty;
    public int DayNumber { get; init; }
    public bool IsCurrentMonth { get; init; }
    public bool IsToday { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    public IReadOnlyList<CalendarEventDto> Events { get; init; } = [];
    public IReadOnlyList<CalendarEventDto> VisibleChips { get; init; } = [];
    public int OverflowCount => Math.Max(0, Events.Count - VisibleChips.Count);
    public bool HasOverflow => OverflowCount > 0;
    public string OverflowLabel => $"+{OverflowCount} mais";
    public bool HasEvents => Events.Count > 0;
    public double CellOpacity => IsCurrentMonth ? 1.0 : 0.45;
}

public sealed partial class HistoryViewModel : ViewModelBase
{
    private static readonly string[] MonthsPt =
    [
        string.Empty, "Janeiro", "Fevereiro", "Março", "Abril", "Maio", "Junho",
        "Julho", "Agosto", "Setembro", "Outubro", "Novembro", "Dezembro"
    ];

    private readonly ICalendarService _calendarService;
    private readonly IDiaryService _diaryService;
    private readonly IThemeManager _themeManager;
    private readonly IDialogService _dialogService;
    private readonly IAppPaths _paths;

    public IImageService ImageService { get; }
    public IRichClipboardService ClipboardService { get; }
    public ISpellCheckService SpellCheckService { get; }
    public ImageThumbnailCache ThumbnailCache { get; }

    private User? _currentUser;
    private Dictionary<string, List<CalendarEventDto>> _monthEvents = new(StringComparer.Ordinal);
    private CancellationTokenSource? _loadCts;
    private string _lastPreviewPlain = string.Empty;
    private string _lastPreviewFormatting = string.Empty;

    public (string PlainText, string FormattingJson) GetLastPreviewDraft() => (_lastPreviewPlain, _lastPreviewFormatting);

    public event Action<string, string?>? NavigationRequested;
    public event Action<string, string>? DiaryPreviewReloadRequested;

    public ObservableCollection<CalendarDayCellViewModel> DayCells { get; } = [];
    public ObservableCollection<CalendarEventDto> SelectedDayEvents { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MonthYearLabel))]
    private int _currentYear = DateTime.Today.Year;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MonthYearLabel))]
    private int _currentMonth = DateTime.Today.Month;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedDateLongLabel))]
    private string _selectedDateIso = DateFormatterBr.TodayIso();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterNote))]
    [NotifyPropertyChangedFor(nameof(IsFilterSchedule))]
    [NotifyPropertyChangedFor(nameof(IsFilterTask))]
    private string _activeFilter = "all";

    [ObservableProperty] private string _monthSummaryLabel = "Carregando calendário...";
    [ObservableProperty] private string _jumpDateBr = string.Empty;
    [ObservableProperty] private string _jumpError = string.Empty;
    [ObservableProperty] private bool _hasSelectedDayEvents;
    [ObservableProperty] private bool _hasSelectedDayDiaryNote;
    [ObservableProperty] private string _diaryPreviewHeader = "📝 Preview da Anotação do Diário";

    public string MonthYearLabel => $"{MonthsPt[Math.Clamp(CurrentMonth, 1, 12)]} de {CurrentYear}";
    public string SelectedDateLongLabel => DateFormatterBr.FormatDateLongBr(SelectedDateIso);

    public bool IsFilterAll => ActiveFilter == "all";
    public bool IsFilterNote => ActiveFilter == "note";
    public bool IsFilterSchedule => ActiveFilter == "schedule";
    public bool IsFilterTask => ActiveFilter == "task";

    public string DefaultNoteFontFamily => _themeManager.CurrentSettings.FonteAnotacao;
    public int DefaultNoteFontSize => _themeManager.CurrentSettings.TamanhoFonteAnotacao;
    public bool IsDarkTheme => string.Equals(_themeManager.CurrentSettings.AppearanceMode, "dark", StringComparison.OrdinalIgnoreCase);
    public string ImagesRootDirectory => _paths.ImagesDirectory;

    public HistoryViewModel(
        ICalendarService calendarService,
        IDiaryService diaryService,
        IThemeManager themeManager,
        IDialogService dialogService,
        IAppPaths paths,
        IImageService imageService,
        IRichClipboardService clipboardService,
        ISpellCheckService spellCheckService,
        ImageThumbnailCache thumbnailCache)
    {
        _calendarService = calendarService;
        _diaryService = diaryService;
        _themeManager = themeManager;
        _dialogService = dialogService;
        _paths = paths;
        ImageService = imageService;
        ClipboardService = clipboardService;
        SpellCheckService = spellCheckService;
        ThumbnailCache = thumbnailCache;
    }

    public async Task ActivateAsync(User currentUser, string? targetDateIso = null)
    {
        _currentUser = currentUser;

        if (!string.IsNullOrWhiteSpace(targetDateIso) && DateFormatterBr.TryParseIsoDate(targetDateIso, out var dt))
        {
            CurrentYear = dt.Year;
            CurrentMonth = dt.Month;
            SelectedDateIso = dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        await RefreshMonthAsync();
    }

    [RelayCommand]
    public async Task RefreshMonthAsync()
    {
        if (_currentUser is null) return;

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        try
        {
            // Calcula grade 7x6 (42 células) começando no Domingo anterior/igual ao dia 1 do mês
            var firstOfMonth = new DateOnly(CurrentYear, CurrentMonth, 1);
            var startOffset = (int)firstOfMonth.DayOfWeek; // Sunday = 0
            var gridStart = firstOfMonth.AddDays(-startOffset);
            var gridEnd = gridStart.AddDays(41);

            var startIso = gridStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var endIso = gridEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var now = DateTime.Now;

            var eventsByDate = await _calendarService.GetEventsForRangeAsync(
                _currentUser.Id, startIso, endIso, ActiveFilter, now, ct);

            if (ct.IsCancellationRequested) return;
            _monthEvents = eventsByDate;

            var monthPrefix = $"{CurrentYear:0000}-{CurrentMonth:00}";
            var summary = _calendarService.SummarizeEvents(eventsByDate, monthPrefix);
            MonthSummaryLabel =
                $"{summary.DaysWithEvents} dia(s) com registros  •  📝 {summary.Notes} nota(s)  •  ⏰ {summary.Schedules} agendamento(s)  •  ✅ {summary.Tasks} tarefa(s)";

            var todayIso = DateFormatterBr.TodayIso();
            DayCells.Clear();

            for (var i = 0; i < 42; i++)
            {
                var d = gridStart.AddDays(i);
                var dIso = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var dayEvents = eventsByDate.TryGetValue(dIso, out var list) ? list : [];

                DayCells.Add(new CalendarDayCellViewModel
                {
                    DateIso = dIso,
                    DayNumber = d.Day,
                    IsCurrentMonth = d.Month == CurrentMonth && d.Year == CurrentYear,
                    IsToday = string.Equals(dIso, todayIso, StringComparison.Ordinal),
                    IsSelected = string.Equals(dIso, SelectedDateIso, StringComparison.Ordinal),
                    Events = dayEvents,
                    VisibleChips = dayEvents.Take(3).ToList()
                });
            }

            await RefreshSelectedDayPanelAsync(ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    private async Task SelectDayAsync(CalendarDayCellViewModel? cell)
    {
        if (cell is null) return;

        SelectedDateIso = cell.DateIso;
        if (!cell.IsCurrentMonth && DateFormatterBr.TryParseIsoDate(cell.DateIso, out var d))
        {
            CurrentYear = d.Year;
            CurrentMonth = d.Month;
            await RefreshMonthAsync();
            return;
        }

        foreach (var c in DayCells)
        {
            c.IsSelected = string.Equals(c.DateIso, SelectedDateIso, StringComparison.Ordinal);
        }

        await RefreshSelectedDayPanelAsync(CancellationToken.None);
    }

    private async Task RefreshSelectedDayPanelAsync(CancellationToken ct)
    {
        SelectedDayEvents.Clear();

        if (_monthEvents.TryGetValue(SelectedDateIso, out var list))
        {
            foreach (var ev in list)
            {
                SelectedDayEvents.Add(ev);
            }
        }

        HasSelectedDayEvents = SelectedDayEvents.Count > 0;

        if (_currentUser is null) return;

        // Carrega o preview rico da nota do Diário do dia selecionado
        var diaryEvent = SelectedDayEvents.FirstOrDefault(e => e.Source == "diary" && e.DiaryObj is not null);
        var entry = diaryEvent?.DiaryObj ?? await _diaryService.GetEntryByDateAsync(_currentUser, _currentUser.Id, SelectedDateIso, ct);

        if (ct.IsCancellationRequested) return;

        if (entry is not null && (!string.IsNullOrWhiteSpace(entry.Content) || !string.IsNullOrWhiteSpace(entry.FormattingJson)))
        {
            HasSelectedDayDiaryNote = true;
            var (words, chars, images) = _diaryService.ComputeMetrics(entry.Content, entry.FormattingJson);
            DiaryPreviewHeader = images > 0
                ? $"📝 Anotação do Diário ({words} palavras • 🖼️ {images} imagem(ns))"
                : $"📝 Anotação do Diário ({words} palavras • {chars} caracteres)";
            _lastPreviewPlain = entry.Content;
            _lastPreviewFormatting = entry.FormattingJson;
            DiaryPreviewReloadRequested?.Invoke(entry.Content, entry.FormattingJson);
        }
        else
        {
            HasSelectedDayDiaryNote = false;
            DiaryPreviewHeader = "📝 Sem anotação do Diário neste dia";
            _lastPreviewPlain = string.Empty;
            _lastPreviewFormatting = string.Empty;
            DiaryPreviewReloadRequested?.Invoke(string.Empty, string.Empty);
        }
    }

    [RelayCommand]
    private async Task PreviousMonthAsync()
    {
        var prev = new DateOnly(CurrentYear, CurrentMonth, 1).AddMonths(-1);
        CurrentYear = prev.Year;
        CurrentMonth = prev.Month;
        await RefreshMonthAsync();
    }

    [RelayCommand]
    private async Task NextMonthAsync()
    {
        var next = new DateOnly(CurrentYear, CurrentMonth, 1).AddMonths(1);
        CurrentYear = next.Year;
        CurrentMonth = next.Month;
        await RefreshMonthAsync();
    }

    [RelayCommand]
    private async Task GoToTodayAsync()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        CurrentYear = today.Year;
        CurrentMonth = today.Month;
        SelectedDateIso = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await RefreshMonthAsync();
    }

    [RelayCommand]
    private async Task JumpToDateAsync()
    {
        JumpError = string.Empty;
        var clean = (JumpDateBr ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return;

        if (!DateFormatterBr.TryParseBrDate(clean, out var d))
        {
            JumpError = "Data inválida (use DD/MM/AAAA).";
            return;
        }

        CurrentYear = d.Year;
        CurrentMonth = d.Month;
        SelectedDateIso = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        JumpDateBr = string.Empty;
        await RefreshMonthAsync();
    }

    [RelayCommand]
    private async Task SelectFilterAsync(string filterKey)
    {
        var clean = (filterKey ?? "all").Trim().ToLowerInvariant();
        if (clean is not ("all" or "note" or "schedule" or "task")) clean = "all";
        ActiveFilter = clean;
        await RefreshMonthAsync();
    }

    [RelayCommand]
    private void OpenSelectedDayInDiary()
    {
        NavigationRequested?.Invoke("diary", SelectedDateIso);
    }

    [RelayCommand]
    private async Task CreateTaskForSelectedDayAsync()
    {
        if (_currentUser is null) return;
        var saved = _dialogService.ShowTaskFormDialog(_currentUser.Id, editingDetail: null, initialDueDateIso: SelectedDateIso);
        if (saved is not null)
        {
            await RefreshMonthAsync();
        }
    }

    [RelayCommand]
    private async Task OpenCalendarEventAsync(CalendarEventDto? ev)
    {
        if (_currentUser is null || ev is null) return;

        if (ev.Source == "diary" && ev.DiaryObj is not null)
        {
            var dto = new SearchResultItemDto(
                SourceType: "diary",
                ItemId: ev.DiaryObj.Id,
                UserId: ev.DiaryObj.UserId,
                AuthorName: ev.DiaryObj.AuthorName ?? _currentUser.FullName,
                AuthorUsername: ev.DiaryObj.AuthorUsername ?? _currentUser.Username,
                EntryDateIso: ev.DiaryObj.EntryDate,
                UpdatedAt: ev.DiaryObj.UpdatedAt,
                Title: $"Diário — {DateFormatterBr.FormatDateBr(ev.DiaryObj.EntryDate)}",
                FolderPath: "Diário",
                FolderId: null,
                Snippet: ev.Subtitle,
                FullContent: ev.DiaryObj.Content);

            var outcome = _dialogService.ShowNoteReaderDialog(_currentUser, dto, string.Empty);
            if (!string.IsNullOrWhiteSpace(outcome.NavigateSectionKey))
            {
                NavigationRequested?.Invoke(outcome.NavigateSectionKey, outcome.NavigateSubSection);
                return;
            }
            if (outcome.WasEdited)
            {
                await RefreshMonthAsync();
            }
            return;
        }

        if (ev.Source is "task" or "task_reminder" && ev.ItemId.HasValue)
        {
            if (_dialogService.ShowTaskDetailDialog(_currentUser.Id, ev.ItemId.Value))
            {
                await RefreshMonthAsync();
            }
            return;
        }

        if (ev.Source == "schedule" && ev.ScheduleObj is not null)
        {
            _dialogService.ShowInfo(
                $"⏰ Agendamento: {ev.Title}",
                $"Data: {ev.DisplayDateBr} {ev.TimeStr}\nStatus: {ev.StatusLabel}\nPrioridade: {ev.PriorityLabel}\n\n{ev.ScheduleObj.Content}");
        }
    }
}
