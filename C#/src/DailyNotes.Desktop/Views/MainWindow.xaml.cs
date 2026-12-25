using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using DailyNotes.Desktop.ViewModels;

namespace DailyNotes.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly DispatcherTimer _reminderMonitorTimer;

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _reminderMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _reminderMonitorTimer.Tick += (_, _) => _ = _viewModel.CheckDueRemindersAsync();

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;
        await _viewModel.InitializeAsync();
        _reminderMonitorTimer.Start();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_viewModel.ConfirmCanCloseOrLeaveSession())
        {
            e.Cancel = true;
            return;
        }

        _reminderMonitorTimer.Stop();
    }
}
