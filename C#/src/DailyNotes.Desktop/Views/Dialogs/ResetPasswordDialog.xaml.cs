using System.Windows;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class ResetPasswordDialog : Window
{
    private readonly IAuthenticationService _authService;
    private readonly User _requester;
    private readonly User _targetUser;

    public ResetPasswordDialog(IAuthenticationService authService, User requester, User targetUser)
    {
        InitializeComponent();
        _authService = authService;
        _requester = requester;
        _targetUser = targetUser;
        TxtTitle.Text = $"🔑 Redefinir Senha — @{targetUser.Username}";
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        TxtError.Visibility = Visibility.Collapsed;
        if (!string.Equals(PwdNew.Password, PwdConfirm.Password, StringComparison.Ordinal))
        {
            TxtError.Text = "A confirmação da senha não confere.";
            TxtError.Visibility = Visibility.Visible;
            return;
        }

        BtnSave.IsEnabled = false;
        try
        {
            var result = await _authService.AdminResetPasswordAsync(_requester, _targetUser.Id, PwdNew.Password);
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
