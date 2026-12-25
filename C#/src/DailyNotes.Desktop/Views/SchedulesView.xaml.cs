using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DailyNotes.Desktop.ViewModels;

namespace DailyNotes.Desktop.Views;

public partial class SchedulesView : UserControl
{
    private readonly DispatcherTimer _searchDebounceTimer;

    public SchedulesView()
    {
        InitializeComponent();
        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            if (DataContext is SchedulesViewModel vm)
            {
                _ = vm.RefreshAsync();
            }
        };
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void Filter_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SchedulesViewModel vm)
        {
            _searchDebounceTimer.Stop();
            _ = vm.RefreshAsync();
            e.Handled = true;
        }
    }

    private void LstTasks_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is SchedulesViewModel vm && LstTasks.SelectedItem is TaskCardViewModel card)
        {
            vm.OpenTaskDetailCommand.Execute(card);
        }
    }
}
