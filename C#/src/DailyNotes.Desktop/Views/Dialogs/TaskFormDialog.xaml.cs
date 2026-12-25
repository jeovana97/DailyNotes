using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class TaskFormDialog : Window
{
    private sealed record KeyLabelOption(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record IntLabelOption(int Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class CustomReminderRow
    {
        public string RemindDateIso { get; init; } = string.Empty;
        public string RemindTime { get; init; } = "09:00";
        public string RepeatInterval { get; init; } = "none";

        public string DisplayLabel =>
            $"⏰ {DateFormatterBr.FormatDateBr(RemindDateIso)} às {RemindTime}" +
            (RepeatInterval != "none" ? $" ({TaskPresentationHelper.GetRepeatLabel(RepeatInterval)})" : string.Empty);
    }

    private readonly ITaskService _taskService;
    private readonly long _userId;
    private readonly TaskDetailDto? _editing;
    private readonly string? _initialDueDateIso;
    private readonly ObservableCollection<CustomReminderRow> _customReminders = [];

    public TaskDetailDto? SavedDetail { get; private set; }

    public TaskFormDialog(
        ITaskService taskService,
        long userId,
        TaskDetailDto? editingDetail = null,
        string? initialDueDateIso = null)
    {
        InitializeComponent();

        _taskService = taskService;
        _userId = userId;
        _editing = editingDetail;
        _initialDueDateIso = initialDueDateIso;

        ListCustomReminders.ItemsSource = _customReminders;
        PopulateCombos();
        PopulateInitialValues();
    }

    private void PopulateCombos()
    {
        CboPriority.ItemsSource = new KeyLabelOption[]
        {
            new("baixa", "🟢 Baixa"),
            new("media", "🔵 Média"),
            new("alta", "🟠 Alta"),
            new("urgente", "🔴 Urgente")
        };

        CboStatus.ItemsSource = new KeyLabelOption[]
        {
            new("pendente", "🕒 Pendente"),
            new("em_andamento", "🚀 Em andamento"),
            new("concluida", "✅ Concluída"),
            new("cancelada", "🚫 Cancelada")
        };

        CboAdvanceMinutes.ItemsSource = new IntLabelOption[]
        {
            new(15, "15 minutos antes"),
            new(30, "30 minutos antes"),
            new(60, "1 hora antes"),
            new(120, "2 horas antes"),
            new(1440, "1 dia antes")
        };
        CboAdvanceMinutes.SelectedIndex = 2; // 1 hora antes

        CboCustomRepeat.ItemsSource = new KeyLabelOption[]
        {
            new("none", "Não repetir"),
            new("daily", "Repetir diariamente"),
            new("weekly", "Repetir semanalmente"),
            new("monthly", "Repetir mensalmente")
        };
        CboCustomRepeat.SelectedIndex = 0;
    }

    private void PopulateInitialValues()
    {
        if (_editing is null)
        {
            Title = "Nova Tarefa / Agendamento";
            TxtHeaderTitle.Text = "✨ Nova Tarefa / Agendamento";
            TxtStartDate.Text = DateTime.Today.ToString("dd/MM/yyyy");
            if (!string.IsNullOrWhiteSpace(_initialDueDateIso))
            {
                TxtDueDate.Text = DateFormatterBr.FormatDateBr(_initialDueDateIso);
                TxtCustomRemDate.Text = TxtDueDate.Text;
            }
            else
            {
                TxtCustomRemDate.Text = TxtStartDate.Text;
            }

            SelectByKey(CboPriority, "media");
            SelectByKey(CboStatus, "pendente");
            ChkReminderEnabled.IsChecked = false;
            return;
        }

        var t = _editing.Task;
        Title = $"Editar Tarefa — {t.Title}";
        TxtHeaderTitle.Text = "✏️ Editar Tarefa / Agendamento";
        BtnSave.Content = "💾 Salvar Alterações";

        TxtTitle.Text = t.Title;
        TxtDescription.Text = t.Description;
        TxtStartDate.Text = DateFormatterBr.FormatDateBr(t.StartDate);
        TxtDueDate.Text = DateFormatterBr.FormatDateBr(t.DueDate);
        TxtDueTime.Text = t.DueTime;
        CboCategory.Text = t.Category;
        TxtCustomRemDate.Text = !string.IsNullOrWhiteSpace(t.DueDate)
            ? DateFormatterBr.FormatDateBr(t.DueDate)
            : DateTime.Today.ToString("dd/MM/yyyy");

        SelectByKey(CboPriority, t.Priority);
        SelectByKey(CboStatus, t.Status);

        ChkReminderEnabled.IsChecked = t.ReminderEnabled || _editing.Reminders.Count > 0;
        PanelRemindersConfig.Visibility = ChkReminderEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        foreach (var rem in _editing.Reminders)
        {
            switch (rem.ReminderType)
            {
                case "custom":
                    _customReminders.Add(new CustomReminderRow
                    {
                        RemindDateIso = rem.RemindDate,
                        RemindTime = rem.RemindTime,
                        RepeatInterval = rem.RepeatInterval
                    });
                    break;
                case "due_day":
                    ChkDueDay.IsChecked = true;
                    TxtDueDayTime.Text = string.IsNullOrWhiteSpace(rem.RemindTime) ? "09:00" : rem.RemindTime;
                    break;
                case "advance":
                    ChkAdvance.IsChecked = true;
                    SelectAdvanceMinutes(rem.AdvanceMinutes);
                    break;
                case "overdue":
                    ChkOverdue.IsChecked = true;
                    TxtOverdueTime.Text = string.IsNullOrWhiteSpace(rem.RemindTime) ? "09:00" : rem.RemindTime;
                    break;
            }
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var cats = await _taskService.ListCategoriesAsync(_userId);
        var currentCat = CboCategory.Text;
        CboCategory.ItemsSource = cats;
        CboCategory.Text = currentCat;
        TxtTitle.Focus();
    }

    private void ChkReminderEnabled_Changed(object sender, RoutedEventArgs e)
    {
        PanelRemindersConfig.Visibility = ChkReminderEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnAddCustomReminder_Click(object sender, RoutedEventArgs e)
    {
        HideError();
        var (okD, dateIso) = TaskService.ValidateOptionalDateIso(TxtCustomRemDate.Text, "Data do lembrete");
        if (!okD || string.IsNullOrEmpty(dateIso))
        {
            ShowError(string.IsNullOrEmpty(dateIso) ? "Informe a data do lembrete personalizado (DD/MM/AAAA)." : dateIso);
            return;
        }

        var (okT, normTime) = TaskService.ValidateOptionalTimeHm(TxtCustomRemTime.Text, "09:00");
        if (!okT)
        {
            ShowError(normTime);
            return;
        }

        var repeat = (CboCustomRepeat.SelectedItem as KeyLabelOption)?.Key ?? "none";
        if (_customReminders.Any(r => r.RemindDateIso == dateIso && r.RemindTime == normTime && r.RepeatInterval == repeat))
        {
            return;
        }

        _customReminders.Add(new CustomReminderRow
        {
            RemindDateIso = dateIso,
            RemindTime = normTime,
            RepeatInterval = repeat
        });
    }

    private void BtnRemoveCustomReminder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CustomReminderRow row })
        {
            _customReminders.Remove(row);
        }
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        HideError();

        var reminders = new List<TaskReminderInputDto>();
        var remEnabled = ChkReminderEnabled.IsChecked == true;

        if (remEnabled)
        {
            foreach (var cr in _customReminders)
            {
                reminders.Add(new TaskReminderInputDto("custom", cr.RemindDateIso, cr.RemindTime, 0, cr.RepeatInterval, true));
            }

            if (ChkDueDay.IsChecked == true)
            {
                var (okT, tm) = TaskService.ValidateOptionalTimeHm(TxtDueDayTime.Text, "09:00");
                if (!okT) { ShowError(tm); return; }
                reminders.Add(new TaskReminderInputDto("due_day", "", tm, 0, "none", true));
            }

            if (ChkAdvance.IsChecked == true)
            {
                var advMin = (CboAdvanceMinutes.SelectedItem as IntLabelOption)?.Value ?? 60;
                reminders.Add(new TaskReminderInputDto("advance", "", "09:00", advMin, "none", true));
            }

            if (ChkOverdue.IsChecked == true)
            {
                var (okT, tm) = TaskService.ValidateOptionalTimeHm(TxtOverdueTime.Text, "09:00");
                if (!okT) { ShowError(tm); return; }
                reminders.Add(new TaskReminderInputDto("overdue", "", tm, 0, "none", true));
            }

            // Se usuário ativou lembretes mas não marcou nada e tem data prevista, cria lembrete padrão no prazo
            if (reminders.Count == 0 && !string.IsNullOrWhiteSpace(TxtDueDate.Text))
            {
                var (okDue, dueIso) = TaskService.ValidateOptionalDateIso(TxtDueDate.Text, "Data prevista");
                var (okTm, dueTm) = TaskService.ValidateOptionalTimeHm(TxtDueTime.Text, "09:00");
                if (okDue && !string.IsNullOrEmpty(dueIso) && okTm)
                {
                    reminders.Add(new TaskReminderInputDto("custom", dueIso, dueTm, 0, "none", true));
                }
            }
        }

        var dto = new TaskCreateOrUpdateDto(
            Title: TxtTitle.Text ?? string.Empty,
            Description: TxtDescription.Text ?? string.Empty,
            StartDate: TxtStartDate.Text ?? string.Empty,
            DueDate: TxtDueDate.Text ?? string.Empty,
            DueTime: TxtDueTime.Text ?? string.Empty,
            Priority: (CboPriority.SelectedItem as KeyLabelOption)?.Key ?? "media",
            Status: (CboStatus.SelectedItem as KeyLabelOption)?.Key ?? "pendente",
            Category: (CboCategory.Text ?? string.Empty).Trim(),
            ReminderEnabled: remEnabled && reminders.Count > 0,
            Reminders: reminders);

        BtnSave.IsEnabled = false;
        try
        {
            var res = _editing is null
                ? await _taskService.CreateTaskAsync(_userId, dto)
                : await _taskService.UpdateTaskAsync(_userId, _editing.Task.Id, dto);

            if (!res.Success || res.Value is null)
            {
                ShowError(res.Message);
                return;
            }

            SavedDetail = res.Value;
            DialogResult = true;
            Close();
        }
        finally
        {
            BtnSave.IsEnabled = true;
        }
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        BorderError.Visibility = Visibility.Visible;
    }

    private void HideError()
    {
        TxtError.Text = string.Empty;
        BorderError.Visibility = Visibility.Collapsed;
    }

    private static void SelectByKey(ComboBox cbo, string key)
    {
        if (cbo.ItemsSource is IEnumerable<KeyLabelOption> opts)
        {
            cbo.SelectedItem = opts.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase)) ?? opts.FirstOrDefault();
        }
    }

    private void SelectAdvanceMinutes(int minutes)
    {
        if (CboAdvanceMinutes.ItemsSource is IEnumerable<IntLabelOption> opts)
        {
            CboAdvanceMinutes.SelectedItem = opts.FirstOrDefault(o => o.Value == minutes) ?? opts.ElementAtOrDefault(2);
        }
    }
}
