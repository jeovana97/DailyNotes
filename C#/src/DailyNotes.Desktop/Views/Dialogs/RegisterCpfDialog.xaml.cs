using System.Windows;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class RegisterCpfDialog : Window
{
    private readonly IAuthenticationService _authService;
    private readonly User _user;

    public RegisterCpfDialog(IAuthenticationService authService, User user)
    {
        InitializeComponent();
        _authService = authService;
        _user = user;

        TxtSubtitle.Text = user.IsAdmin
            ? "O CPF é obrigatório para contas Administrador e é protegido por criptografia (nunca armazenado em texto puro)."
            : "Informe seu CPF para habilitar a recuperação de senha por conta própria. O número é armazenado apenas sob hash criptográfico.";
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        TxtError.Visibility = Visibility.Collapsed;
        BtnSave.IsEnabled = false;
        try
        {
            var result = await _authService.SetUserCpfAsync(_user.Id, TxtCpf.Text);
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
