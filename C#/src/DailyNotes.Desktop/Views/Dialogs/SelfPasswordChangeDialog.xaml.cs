using System.Windows;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class SelfPasswordChangeDialog : Window
{
    private readonly IAuthenticationService _authService;
    private readonly User _user;

    public SelfPasswordChangeDialog(IAuthenticationService authService, User user)
    {
        InitializeComponent();
        _authService = authService;
        _user = user;
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        TxtError.Visibility = Visibility.Collapsed;
        if (!string.Equals(PwdNew.Password, PwdConfirm.Password, StringComparison.Ordinal))
        {
            TxtError.Text = "A confirmação da nova senha não confere.";
            TxtError.Visibility = Visibility.Visible;
            return;
        }

        BtnSave.IsEnabled = false;
        try
        {
            var result = await _authService.UpdatePasswordAsync(_user.Id, PwdCurrent.Password, PwdNew.Password);
            if (!result.Success)
            {
                TxtError.Text = result.Message;
                TxtError.Visibility = Visibility.Visible;
                return;
            }

            DialogResult = true;
            Close();
        }
        finally
        {
            BtnSave.IsEnabled = true;
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
