using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DailyNotes.Desktop.ViewModels;

namespace DailyNotes.Desktop.Views;

public partial class HistoryView : UserControl
{
    private HistoryViewModel? _boundVm;

    public HistoryView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        BindPreviewEditor();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.DiaryPreviewReloadRequested -= OnDiaryPreviewReloadRequested;
        }

        _boundVm = DataContext as HistoryViewModel;
        if (_boundVm is not null)
        {
            _boundVm.DiaryPreviewReloadRequested += OnDiaryPreviewReloadRequested;
            BindPreviewEditor();
        }
    }

    private void BindPreviewEditor()
    {
        if (_boundVm is null) return;

        PreviewEditor.ConfigureServices(
            _boundVm.ImageService,
            _boundVm.ClipboardService,
            _boundVm.SpellCheckService,
            _boundVm.ThumbnailCache);
        PreviewEditor.ConfigureDefaults(
            _boundVm.DefaultNoteFontFamily,
            _boundVm.DefaultNoteFontSize,
            _boundVm.ImagesRootDirectory,
            _boundVm.IsDarkTheme);
        PreviewEditor.IsReadOnly = true;
        var (plain, fmt) = _boundVm.GetLastPreviewDraft();
        if (!string.IsNullOrEmpty(plain) || !string.IsNullOrEmpty(fmt))
        {
            PreviewEditor.LoadDocument(plain, fmt);
        }
    }

    private void OnDiaryPreviewReloadRequested(string plainText, string formattingJson)
    {
        PreviewEditor.ConfigureDefaults(
            _boundVm?.DefaultNoteFontFamily ?? "Segoe UI",
            _boundVm?.DefaultNoteFontSize ?? 15,
            _boundVm?.ImagesRootDirectory ?? string.Empty,
            _boundVm?.IsDarkTheme ?? false);
        PreviewEditor.IsReadOnly = true;
        PreviewEditor.LoadDocument(plainText, formattingJson);
    }

    private void DayCell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not HistoryViewModel vm) return;
        if (sender is FrameworkElement { DataContext: CalendarDayCellViewModel cell })
        {
            vm.SelectDayCommand.Execute(cell);
            if (e.ClickCount >= 2)
            {
                vm.OpenSelectedDayInDiaryCommand.Execute(null);
            }
        }
    }

    private void TxtJumpDate_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is HistoryViewModel vm)
        {
            vm.JumpToDateCommand.Execute(null);
            e.Handled = true;
        }
    }
}
