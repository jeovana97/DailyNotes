using System.Windows;
using System.Windows.Media;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class TaskDetailDialog : Window
{
    private sealed record StatusChoice(string? Key, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record HistoryItemRow(string TimestampBr, string StatusBadge, string StatusColorHex, string Note);

    private readonly ITaskService _taskService;
    private readonly ITaskReminderService _reminderService;
    private readonly IDialogService _dialogService;
    private readonly long _userId;
    private readonly long _taskId;

    private TaskDetailDto? _detail;
    private bool _historyDescending = true;

    public bool WasChanged { get; private set; }

    public TaskDetailDialog(
        ITaskService taskService,
        ITaskReminderService reminderService,
        IDialogService dialogService,
        long userId,
        long taskId)
    {
        InitializeComponent();
        _taskService = taskService;
        _reminderService = reminderService;
        _dialogService = dialogService;
        _userId = userId;
        _taskId = taskId;

        CboProgressStatus.ItemsSource = new StatusChoice[]
        {
            new(null, "Manter status atual"),
            new("pendente", "🕒 Pendente"),
            new("em_andamento", "🚀 Em andamento"),
            new("concluida", "✅ Concluída"),
            new("cancelada", "🚫 Cancelada")
        };
        CboProgressStatus.SelectedIndex = 0;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        _detail = await _taskService.GetTaskDetailAsync(_userId, _taskId);
        if (_detail is null)
        {
            _dialogService.ShowError("Tarefa não encontrada", "Esta tarefa não foi localizada.");
            Close();
            return;
        }

        var t = _detail.Task;
        Title = $"Tarefa — {t.Title}";
        TxtTitle.Text = t.Title;

        TxtStatusBadge.Text = $"{TaskPresentationHelper.GetStatusIcon(t.Status)} {TaskPresentationHelper.GetStatusLabel(t.Status)}";
        BadgeStatus.Background = ToBrush(TaskPresentationHelper.GetStatusColorHex(t.Status));

        TxtPriorityBadge.Text = $"{TaskPresentationHelper.GetPriorityIcon(t.Priority)} {TaskPresentationHelper.GetPriorityLabel(t.Priority)}";
        BadgePriority.Background = ToBrush(TaskPresentationHelper.GetPriorityColorHex(t.Priority));

        BadgeOverdue.Visibility = TaskPresentationHelper.IsOverdue(t) ? Visibility.Visible : Visibility.Collapsed;

        var metaParts = new List<string>
        {
            $"📅 Prazo: {TaskPresentationHelper.FormatDueDisplay(t)}",
            $"🗓️ Início: {DateFormatterBr.FormatDateBr(t.StartDate)}"
        };
        if (!string.IsNullOrWhiteSpace(t.Category)) metaParts.Add($"🏷️ {t.Category}");
        if (!string.IsNullOrWhiteSpace(t.CompletedAt)) metaParts.Add($"✅ Concluída em {DateFormatterBr.FormatTimestampBr(t.CompletedAt)}");
        TxtMetaLine.Text = string.Join("  •  ", metaParts);

        TxtDescription.Text = string.IsNullOrWhiteSpace(t.Description) ? "(Sem descrição detalhada)" : t.Description;
        TxtDescription.Opacity = string.IsNullOrWhiteSpace(t.Description) ? 0.65 : 1.0;

        ListReminders.ItemsSource = _detail.Reminders.Select(TaskPresentationHelper.DescribeReminder).ToList();
        ListReminders.Visibility = _detail.Reminders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var isOpen = t.Status is "pendente" or "em_andamento";
        BtnStart.Visibility = t.Status == "pendente" ? Visibility.Visible : Visibility.Collapsed;
        BtnComplete.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        BtnReopen.Visibility = !isOpen ? Visibility.Visible : Visibility.Collapsed;
        BtnCancelTask.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        BtnSnooze10.IsEnabled = isOpen;
        BtnSnooze30.IsEnabled = isOpen;
        BtnSnooze60.IsEnabled = isOpen;

        RenderHistory();
    }

    private void RenderHistory()
    {
        if (_detail is null) return;

        var ordered = _historyDescending
            ? _detail.History.OrderByDescending(h => h.CreatedAt, StringComparer.Ordinal).ThenByDescending(h => h.Id)
            : _detail.History.OrderBy(h => h.CreatedAt, StringComparer.Ordinal).ThenBy(h => h.Id);

        TxtHistoryHeader.Text = $"📜 Histórico de Andamento ({_detail.History.Count} registro(s))";
        ListHistory.ItemsSource = ordered.Select(h => new HistoryItemRow(
            TimestampBr: $"🕒 {DateFormatterBr.FormatTimestampBr(h.CreatedAt)}",
            StatusBadge: $"{TaskPresentationHelper.GetStatusIcon(h.StatusAtTime)} {TaskPresentationHelper.GetStatusLabel(h.StatusAtTime)}",
            StatusColorHex: TaskPresentationHelper.GetStatusColorHex(h.StatusAtTime),
            Note: h.Note)).ToList();
    }

    private async void BtnStart_Click(object sender, RoutedEventArgs e) => await ChangeStatusAsync("em_andamento");
    private async void BtnComplete_Click(object sender, RoutedEventArgs e) => await ChangeStatusAsync("concluida");
    private async void BtnReopen_Click(object sender, RoutedEventArgs e) => await ChangeStatusAsync("pendente");

    private async void BtnCancelTask_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogService.AskConfirmation("Cancelar Tarefa", "Deseja marcar esta tarefa como cancelada? Todo o histórico será preservado."))
        {
            await ChangeStatusAsync("cancelada");
        }
    }

    private async Task ChangeStatusAsync(string newStatus)
    {
        var res = await _taskService.ChangeStatusAsync(_userId, _taskId, newStatus);
        if (!res.Success)
        {
            _dialogService.ShowError("Erro ao Alterar Status", res.Message);
            return;
        }

        WasChanged = true;
        TxtFeedback.Text = $"🟢 {res.Message}";
        await ReloadAsync();
    }

    private async void BtnEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null) return;
        var dlg = new TaskFormDialog(_taskService, _userId, _detail) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            WasChanged = true;
            TxtFeedback.Text = "🟢 Tarefa atualizada com sucesso.";
            await ReloadAsync();
        }
    }

    private async void BtnSnooze10_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(10);
    private async void BtnSnooze30_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(30);
    private async void BtnSnooze60_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(60);

    private async Task SnoozeAsync(int minutes)
    {
        var res = await _reminderService.SnoozeTaskReminderAsync(_taskId, minutes);
        if (!res.Success)
        {
            _dialogService.ShowError("Adiar Lembrete", res.Message);
            return;
        }

        WasChanged = true;
        TxtFeedback.Text = $"⏰ {res.Message}";
        await ReloadAsync();
    }

    private void BtnOpenHistoryOnly_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null) return;
        var dlg = new TaskHistoryDialog(_taskService, _detail.Task) { Owner = this };
        dlg.ShowDialog();
    }

    private async void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null) return;
        if (!_dialogService.AskConfirmation("Excluir Tarefa", $"Deseja excluir permanentemente a tarefa '{_detail.Task.Title}' e todo o seu histórico?"))
        {
            return;
        }

        var res = await _taskService.DeleteTaskAsync(_userId, _taskId);
        if (!res.Success)
        {
            _dialogService.ShowError("Erro ao Excluir", res.Message);
            return;
        }

        WasChanged = true;
        Close();
    }

    private async void BtnAddProgress_Click(object sender, RoutedEventArgs e)
    {
        var note = (TxtNewProgress.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(note))
        {
            _dialogService.ShowError("Atualização Vazia", "Digite uma informação ou observação de andamento.");
            TxtNewProgress.Focus();
            return;
        }

        var chosenStatus = (CboProgressStatus.SelectedItem as StatusChoice)?.Key;
        var res = await _taskService.AddProgressUpdateAsync(_userId, _taskId, note, chosenStatus);
        if (!res.Success)
        {
            _dialogService.ShowError("Erro ao Registrar", res.Message);
            return;
        }

        TxtNewProgress.Clear();
        CboProgressStatus.SelectedIndex = 0;
        WasChanged = true;
        TxtFeedback.Text = "🟢 Nova atualização adicionada ao histórico.";
        await ReloadAsync();
    }

    private void BtnToggleHistOrder_Click(object sender, RoutedEventArgs e)
    {
        _historyDescending = !_historyDescending;
        BtnToggleHistOrder.Content = _historyDescending
            ? "⬇️ Mais recentes primeiro"
            : "⬆️ Mais antigas primeiro";
        RenderHistory();
    }

    private static SolidColorBrush ToBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
