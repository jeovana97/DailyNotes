using System.Windows;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class SwitchUserDialog : Window
{
    private readonly IAuthenticationService _authService;

    public User? AuthenticatedUser { get; private set; }

    public SwitchUserDialog(IAuthenticationService authService)
    {
        InitializeComponent();
        _authService = authService;
        Loaded += SwitchUserDialog_Loaded;
    }

    private async void SwitchUserDialog_Loaded(object sender, RoutedEventArgs e)
    {
        var options = await _authService.ListActiveLoginOptionsAsync();
        CboUsername.ItemsSource = options.Select(o => o.Username).ToList();
    }

    private async void BtnSwitch_Click(object sender, RoutedEventArgs e)
    {
        TxtError.Visibility = Visibility.Collapsed;
        BtnSwitch.IsEnabled = false;
        try
        {
            var result = await _authService.AuthenticateAsync(CboUsername.Text, PwdPassword.Password);
            if (!result.Success || result.Value is null)
            {
                TxtError.Text = result.Message;
                TxtError.Visibility = Visibility.Visible;
                return;
            }

            AuthenticatedUser = result.Value;
            DialogResult = true;
            Close();
        }
        finally
        {
            BtnSwitch.IsEnabled = true;
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
