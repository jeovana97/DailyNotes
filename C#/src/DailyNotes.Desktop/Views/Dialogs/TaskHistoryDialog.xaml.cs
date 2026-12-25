using System.Windows;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class TaskHistoryDialog : Window
{
    private sealed record HistoryRowView(string TimestampBr, string StatusBadge, string StatusColorHex, string Note);

    private readonly ITaskService _taskService;
    private readonly TaskItem _task;
    private bool _descending;

    public TaskHistoryDialog(ITaskService taskService, TaskItem task)
    {
        InitializeComponent();
        _taskService = taskService;
        _task = task;

        TxtTaskTitle.Text = $"📜 {task.Title}";
        TxtTaskMeta.Text = $"Status atual: {TaskPresentationHelper.GetStatusIcon(task.Status)} {TaskPresentationHelper.GetStatusLabel(task.Status)}" +
                           $"  •  Prazo: {TaskPresentationHelper.FormatDueDisplay(task)}" +
                           $"  •  Criada em: {DateFormatterBr.FormatTimestampBr(task.CreatedAt)}";
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await ReloadHistoryAsync();
    }

    private async void BtnToggleOrder_Click(object sender, RoutedEventArgs e)
    {
        _descending = !_descending;
        BtnToggleOrder.Content = _descending
            ? "⬇️ Ordem: Mais recentes primeiro"
            : "⬆️ Ordem: Mais antigas primeiro";
        await ReloadHistoryAsync();
    }

    private async Task ReloadHistoryAsync()
    {
        var entries = await _taskService.ListHistoryAsync(_task.Id, descending: _descending);
        TxtCount.Text = $"{entries.Count} registro(s) cronológico(s) preservados";

        ListHistory.ItemsSource = entries.Select(e => new HistoryRowView(
            TimestampBr: $"🕒 {DateFormatterBr.FormatTimestampBr(e.CreatedAt)}",
            StatusBadge: $"{TaskPresentationHelper.GetStatusIcon(e.StatusAtTime)} {TaskPresentationHelper.GetStatusLabel(e.StatusAtTime)}",
            StatusColorHex: TaskPresentationHelper.GetStatusColorHex(e.StatusAtTime),
            Note: e.Note)).ToList();
    }
}
