using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DailyNotes.Application.DTOs;
using DailyNotes.Desktop.ViewModels;

namespace DailyNotes.Desktop.Views;

public partial class SearchView : UserControl
{
    private readonly DispatcherTimer _searchDebounceTimer;

    public SearchView()
    {
        InitializeComponent();

        // Evita disparos repetidos no banco enquanto o usuário ainda está digitando
        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(340) };
        _searchDebounceTimer.Tick += async (_, _) =>
        {
            _searchDebounceTimer.Stop();
            if (DataContext is SearchViewModel vm)
            {
                await vm.SearchDebouncedAsync();
            }
        };
    }

    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        TxtQuery.Focus();
    }

    private void UserControl_Unloaded(object sender, RoutedEventArgs e)
    {
        _searchDebounceTimer.Stop();
        BtnSearchHelp.IsChecked = false;
    }

    private void TxtQuery_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void FilterField_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SearchViewModel vm)
        {
            _searchDebounceTimer.Stop();
            if (vm.SearchCommand.CanExecute(null))
            {
                vm.SearchCommand.Execute(null);
            }
            e.Handled = true;
        }
    }

    private void SearchHelpPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            BtnSearchHelp.IsChecked = false;
            TxtQuery.Focus();
            e.Handled = true;
        }
    }

    private void HelpExample_Click(object sender, RoutedEventArgs e)
    {
        BtnSearchHelp.IsChecked = false;
        _searchDebounceTimer.Stop();

        if (sender is Button { Tag: string example } && DataContext is SearchViewModel vm)
        {
            vm.ApplyExampleQueryCommand.Execute(example);
            TxtQuery.Focus();
            TxtQuery.CaretIndex = TxtQuery.Text.Length;
        }
    }

    private void LstResults_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is SearchViewModel vm && LstResults.SelectedItem is SearchResultItemDto item)
        {
            vm.OpenResultCommand.Execute(item);
        }
    }

    private void LstResults_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SearchViewModel vm && LstResults.SelectedItem is SearchResultItemDto item)
        {
            vm.OpenResultCommand.Execute(item);
            e.Handled = true;
        }
    }
}
