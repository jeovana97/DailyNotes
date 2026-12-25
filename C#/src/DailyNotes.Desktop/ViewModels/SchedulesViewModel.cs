using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.ViewModels;

public sealed partial class TaskTabItem : ObservableObject
{
    public string Key { get; init; } = string.Empty;
    public string BaseLabel { get; init; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayLabel))]
    private int _count;

    [ObservableProperty]
    private bool _isActive;

    public string DisplayLabel => $"{BaseLabel} ({Count})";
}

public sealed record TaskFilterOption(string Key, string Label)
{
    public override string ToString() => Label;
}

public sealed class TaskCardViewModel
{
    public TaskItem Task { get; }
    public bool IsOverdue { get; }
    public bool IsDueToday { get; }
    public bool IsCompleted => Task.Status == "concluida";
    public bool IsCanceled => Task.Status == "cancelada";
    public bool IsOpen => Task.Status is "pendente" or "em_andamento";
    public bool CanStart => Task.Status == "pendente";

    public string Title => Task.Title;
    public string DescriptionPreview { get; }
    public bool HasDescription => !string.IsNullOrEmpty(DescriptionPreview);

    public string StatusBadge => $"{TaskPresentationHelper.GetStatusIcon(Task.Status)} {TaskPresentationHelper.GetStatusLabel(Task.Status)}";
    public string StatusColorHex => TaskPresentationHelper.GetStatusColorHex(Task.Status);
    public string PriorityBadge => $"{TaskPresentationHelper.GetPriorityIcon(Task.Priority)} {TaskPresentationHelper.GetPriorityLabel(Task.Priority)}";
    public string PriorityColorHex => TaskPresentationHelper.GetPriorityColorHex(Task.Priority);

    public string DueDisplay => $"📅 {TaskPresentationHelper.FormatDueDisplay(Task)}";
    public string Category => Task.Category;
    public bool HasCategory => !string.IsNullOrWhiteSpace(Task.Category);

    public bool HasReminders => Task.ReminderEnabled && Task.ActiveRemindersCount > 0;
    public string ReminderBadge => $"🔔 {Task.ActiveRemindersCount} {(Task.ActiveRemindersCount == 1 ? "lembrete" : "lembretes")}";

    public string LastUpdatePreview { get; }
    public bool HasLastUpdate => !string.IsNullOrEmpty(LastUpdatePreview);
    public string HistoryButtonLabel => $"📜 Histórico ({Task.HistoryCount})";
    public string ToggleCompleteLabel => IsOpen ? "✅ Concluir" : "↺ Reabrir";

    public string AccentStripeHex => IsOverdue
        ? "#DC2626"
        : IsDueToday && IsOpen
            ? "#D97706"
            : StatusColorHex;

    public TaskCardViewModel(TaskItem task, DateTime now)
    {
        Task = task;
        IsOverdue = TaskPresentationHelper.IsOverdue(task, now);
        IsDueToday = !string.IsNullOrEmpty(task.DueDate) &&
                     string.Equals(task.DueDate, now.ToString("yyyy-MM-dd"), StringComparison.Ordinal);

        var desc = string.Join(' ', (task.Description ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        DescriptionPreview = desc.Length > 180 ? desc[..177] + "..." : desc;

        if (!string.IsNullOrWhiteSpace(task.LastUpdateNote))
        {
            var cleanLast = string.Join(' ', task.LastUpdateNote.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (cleanLast.Length > 170) cleanLast = cleanLast[..167] + "...";
            var ts = string.IsNullOrWhiteSpace(task.LastUpdateAt)
                ? string.Empty
                : $" ({DateFormatterBr.FormatTimestampBr(task.LastUpdateAt)})";
            LastUpdatePreview = $"💬 Último andamento{ts}: {cleanLast}";
        }
        else
        {
            LastUpdatePreview = string.Empty;
        }
    }
}

public sealed partial class SchedulesViewModel : ViewModelBase
{
    private readonly ITaskService _taskService;
    private readonly ITaskReminderService _reminderService;
    private readonly IWindowsNotificationService _notificationService;
    private readonly IDialogService _dialogService;

    private User? _currentUser;
    private CancellationTokenSource? _loadCts;
    private bool _suppressReload;

    public const string DefaultTabKey = "abertas";

    public ObservableCollection<TaskTabItem> Tabs { get; } =
    [
        new() { Key = "abertas", BaseLabel = "Em aberto", IsActive = true },
        new() { Key = "pendentes", BaseLabel = "Pendentes" },
        new() { Key = "em_andamento", BaseLabel = "Em andamento" },
        new() { Key = "atrasadas", BaseLabel = "🚨 Atrasadas" },
        new() { Key = "hoje", BaseLabel = "☀️ Para hoje" },
        new() { Key = "proximos_dias", BaseLabel = "Próximos dias" },
        new() { Key = "concluidas", BaseLabel = "Concluídas" },
        new() { Key = "canceladas", BaseLabel = "Canceladas" },
        new() { Key = "todas", BaseLabel = "Todas" }
    ];

    public IReadOnlyList<TaskFilterOption> PriorityFilterOptions { get; } =
    [
        new("todas", "Prioridade: Todas"),
        new("urgente", "🔴 Urgente"),
        new("alta", "🟠 Alta"),
        new("media", "🔵 Média"),
        new("baixa", "🟢 Baixa")
    ];

    public IReadOnlyList<TaskFilterOption> SortOptions { get; } =
    [
        new("due_date", "Ordenar: Data prevista"),
        new("priority", "Ordenar: Prioridade"),
        new("created_at", "Ordenar: Cadastro"),
        new("updated_at", "Ordenar: Última atualização")
    ];

    public ObservableCollection<string> CategoryFilterOptions { get; } = ["Todas"];
    public ObservableCollection<TaskCardViewModel> Tasks { get; } = [];

    // 5 KPIs clicáveis
    [ObservableProperty] private int _pendentesCount;
    [ObservableProperty] private int _emAndamentoCount;
    [ObservableProperty] private int _concluidasCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFocusBanner))]
    [NotifyPropertyChangedFor(nameof(FocusBannerText))]
    private int _atrasadasCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFocusBanner))]
    [NotifyPropertyChangedFor(nameof(FocusBannerText))]
    private int _hojeCount;

    [ObservableProperty] private string _activeTabKey = DefaultTabKey;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private TaskFilterOption _selectedPriorityFilter;
    [ObservableProperty] private string _selectedCategoryFilter = "Todas";
    [ObservableProperty] private string _dateFromBr = string.Empty;
    [ObservableProperty] private string _dateToBr = string.Empty;
    [ObservableProperty] private TaskFilterOption _selectedSortOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDirectionLabel))]
    private bool _sortDescending;

    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _statusBarText = "Carregando tarefas...";
    [ObservableProperty] private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private int _displayedTaskCount;

    public bool ShowEmptyState => !IsLoading && DisplayedTaskCount == 0;
    public bool ShowFocusBanner => AtrasadasCount > 0 || HojeCount > 0;
    public string SortDirectionLabel => SortDescending ? "⬇️ Desc" : "⬆️ Asc";

    public string FocusBannerText
    {
        get
        {
            var parts = new List<string>();
            if (AtrasadasCount > 0) parts.Add($"{AtrasadasCount} tarefa(s) atrasada(s)");
            if (HojeCount > 0) parts.Add($"{HojeCount} tarefa(s) para hoje");
            return parts.Count == 0
                ? string.Empty
                : $"☀️ Foco do Dia: você tem {string.Join(" e ", parts)}.";
        }
    }

    public SchedulesViewModel(
        ITaskService taskService,
        ITaskReminderService reminderService,
        IWindowsNotificationService notificationService,
        IDialogService dialogService)
    {
        _taskService = taskService;
        _reminderService = reminderService;
        _notificationService = notificationService;
        _dialogService = dialogService;

        _selectedPriorityFilter = PriorityFilterOptions[0];
        _selectedSortOption = SortOptions[0];
    }

    public async Task ActivateAsync(User currentUser, long? openTaskId = null)
    {
        _currentUser = currentUser;
        SetActiveTabState(DefaultTabKey);
        await RefreshAsync();

        if (openTaskId.HasValue)
        {
            await OpenTaskByIdAsync(openTaskId.Value);
        }
    }

    public async Task OpenTaskByIdAsync(long taskId)
    {
        if (_currentUser is null) return;
        var changed = _dialogService.ShowTaskDetailDialog(_currentUser.Id, taskId);
        if (changed)
        {
            await RefreshAsync();
        }
    }

    partial void OnSelectedPriorityFilterChanged(TaskFilterOption value)
    {
        if (!_suppressReload) _ = RefreshAsync();
    }

    partial void OnSelectedCategoryFilterChanged(string value)
    {
        if (!_suppressReload && !string.IsNullOrEmpty(value)) _ = RefreshAsync();
    }

    partial void OnSelectedSortOptionChanged(TaskFilterOption value)
    {
        if (!_suppressReload) _ = RefreshAsync();
    }

    [RelayCommand]
    public async Task SelectTabAsync(string tabKey)
    {
        if (string.IsNullOrWhiteSpace(tabKey)) return;
        SetActiveTabState(tabKey);
        await RefreshAsync();
    }

    private void SetActiveTabState(string tabKey)
    {
        ActiveTabKey = tabKey;
        foreach (var tab in Tabs)
        {
            tab.IsActive = string.Equals(tab.Key, tabKey, StringComparison.OrdinalIgnoreCase);
        }
    }

    [RelayCommand]
    private async Task ToggleSortDirectionAsync()
    {
        SortDescending = !SortDescending;
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ClearFiltersAsync()
    {
        _suppressReload = true;
        try
        {
            SearchQuery = string.Empty;
            SelectedPriorityFilter = PriorityFilterOptions[0];
            SelectedCategoryFilter = "Todas";
            DateFromBr = string.Empty;
            DateToBr = string.Empty;
            SelectedSortOption = SortOptions[0];
            SortDescending = false;
            ErrorMessage = string.Empty;
        }
        finally
        {
            _suppressReload = false;
        }

        await SelectTabAsync(DefaultTabKey);
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_currentUser is null) return;

        ErrorMessage = string.Empty;
        var dateFromIso = string.Empty;
        var dateToIso = string.Empty;

        if (!string.IsNullOrWhiteSpace(DateFromBr))
        {
            var (ok, val) = TaskService.ValidateOptionalDateIso(DateFromBr, "Data inicial");
            if (!ok) { ErrorMessage = val; return; }
            dateFromIso = val;
        }

        if (!string.IsNullOrWhiteSpace(DateToBr))
        {
            var (ok, val) = TaskService.ValidateOptionalDateIso(DateToBr, "Data final");
            if (!ok) { ErrorMessage = val; return; }
            dateToIso = val;
        }

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        IsLoading = true;
        try
        {
            var now = DateTime.Now;
            var filter = new TaskFilterDto(
                Tab: ActiveTabKey,
                SearchQuery: SearchQuery,
                PriorityFilter: SelectedPriorityFilter.Key == "todas" ? null : SelectedPriorityFilter.Key,
                CategoryFilter: string.Equals(SelectedCategoryFilter, "Todas", StringComparison.OrdinalIgnoreCase) ? null : SelectedCategoryFilter,
                DateFromIso: dateFromIso,
                DateToIso: dateToIso,
                SortBy: SelectedSortOption.Key,
                SortDesc: SortDescending);

            var countsTask = _taskService.GetSummaryCountsAsync(_currentUser.Id, now, ct);
            var tasksTask = _taskService.ListTasksAsync(_currentUser.Id, filter, now, ct);
            var catsTask = _taskService.ListCategoriesAsync(_currentUser.Id, ct);

            await Task.WhenAll(countsTask, tasksTask, catsTask);
            if (ct.IsCancellationRequested) return;

            var counts = countsTask.Result;
            PendentesCount = counts.Pendentes;
            EmAndamentoCount = counts.EmAndamento;
            ConcluidasCount = counts.Concluidas;
            AtrasadasCount = counts.Atrasadas;
            HojeCount = counts.Hoje;

            UpdateTabCount("abertas", counts.Abertas);
            UpdateTabCount("todas", counts.Total);
            UpdateTabCount("pendentes", counts.Pendentes);
            UpdateTabCount("em_andamento", counts.EmAndamento);
            UpdateTabCount("concluidas", counts.Concluidas);
            UpdateTabCount("canceladas", counts.Canceladas);
            UpdateTabCount("atrasadas", counts.Atrasadas);
            UpdateTabCount("hoje", counts.Hoje);
            UpdateTabCount("proximos_dias", counts.ProximosDias);

            SyncCategoriesCombo(catsTask.Result);

            Tasks.Clear();
            foreach (var item in tasksTask.Result)
            {
                Tasks.Add(new TaskCardViewModel(item, now));
            }
            DisplayedTaskCount = Tasks.Count;

            StatusBarText = Tasks.Count == 1
                ? "1 tarefa exibida nesta visão"
                : $"{Tasks.Count} tarefa(s) exibida(s) nesta visão  •  Total geral: {counts.Total}";
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsLoading = false;
        }
    }

    private void UpdateTabCount(string key, int count)
    {
        var tab = Tabs.FirstOrDefault(t => t.Key == key);
        if (tab is not null) tab.Count = count;
    }

    private void SyncCategoriesCombo(IReadOnlyList<string> categories)
    {
        _suppressReload = true;
        try
        {
            var prev = SelectedCategoryFilter;
            CategoryFilterOptions.Clear();
            CategoryFilterOptions.Add("Todas");
            foreach (var c in categories) CategoryFilterOptions.Add(c);
            SelectedCategoryFilter = CategoryFilterOptions.Contains(prev) ? prev : "Todas";
        }
        finally
        {
            _suppressReload = false;
        }
    }

    [RelayCommand]
    private async Task CreateTaskAsync()
    {
        if (_currentUser is null) return;
        var saved = _dialogService.ShowTaskFormDialog(_currentUser.Id);
        if (saved is not null)
        {
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task OpenTaskDetailAsync(TaskCardViewModel? card)
    {
        if (_currentUser is null || card is null) return;
        if (_dialogService.ShowTaskDetailDialog(_currentUser.Id, card.Task.Id))
        {
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private void OpenTaskHistory(TaskCardViewModel? card)
    {
        if (card is null) return;
        _dialogService.ShowTaskHistoryDialog(card.Task);
    }

    [RelayCommand]
    private async Task EditTaskAsync(TaskCardViewModel? card)
    {
        if (_currentUser is null || card is null) return;
        var detail = await _taskService.GetTaskDetailAsync(_currentUser.Id, card.Task.Id);
        if (detail is null) return;

        var saved = _dialogService.ShowTaskFormDialog(_currentUser.Id, detail);
        if (saved is not null)
        {
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task ToggleCompleteAsync(TaskCardViewModel? card)
    {
        if (_currentUser is null || card is null) return;

        var res = card.IsOpen
            ? await _taskService.CompleteTaskAsync(_currentUser.Id, card.Task.Id)
            : await _taskService.ReopenTaskAsync(_currentUser.Id, card.Task.Id, "pendente");

        if (!res.Success)
        {
            _dialogService.ShowError("Alterar Status", res.Message);
            return;
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task StartTaskAsync(TaskCardViewModel? card)
    {
        if (_currentUser is null || card is null) return;
        var res = await _taskService.ChangeStatusAsync(_currentUser.Id, card.Task.Id, "em_andamento");
        if (!res.Success)
        {
            _dialogService.ShowError("Alterar Status", res.Message);
            return;
        }
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task DeleteTaskAsync(TaskCardViewModel? card)
    {
        if (_currentUser is null || card is null) return;
        if (!_dialogService.AskConfirmation("Excluir Tarefa", $"Deseja excluir permanentemente a tarefa '{card.Title}' e todo o seu histórico?"))
        {
            return;
        }

        var res = await _taskService.DeleteTaskAsync(_currentUser.Id, card.Task.Id);
        if (!res.Success)
        {
            _dialogService.ShowError("Excluir Tarefa", res.Message);
            return;
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task TestNotificationAsync()
    {
        var ok = await _notificationService.SendTaskNotificationAsync(
            "🔔 Teste — Anotações Inteligente",
            "As notificações nativas do Windows estão configuradas e prontas para seus lembretes!",
            taskId: Tasks.FirstOrDefault()?.Task.Id,
            playSound: true);

        if (ok)
        {
            StatusBarText = "🔔 Notificação Toast de teste enviada ao Windows.";
        }
        else
        {
            _dialogService.ShowInfo("Notificação Windows", "Não foi possível exibir o Toast agora. Verifique se o Assistente de Foco / Não Perturbe do Windows está desativado.");
        }
    }
}
