using System.Windows;
using System.Windows.Controls;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class UserFormDialog : Window
{
    private readonly IAuthenticationService _authService;
    private readonly User _requester;
    private readonly User? _editingUser;

    public UserFormDialog(IAuthenticationService authService, User requester, User? editingUser = null)
    {
        InitializeComponent();
        _authService = authService;
        _requester = requester;
        _editingUser = editingUser;

        if (_editingUser is null)
        {
            Title = "Cadastrar Novo Usuário";
            TxtTitle.Text = "➕ Cadastrar Novo Usuário";
            CboRole.SelectedIndex = 0;
            ChkIsActive.Visibility = Visibility.Collapsed;
        }
        else
        {
            Title = $"Editar Permissões — {_editingUser.Username}";
            TxtTitle.Text = $"✏️ Editar Usuário (@{_editingUser.Username})";
            TxtFullName.Text = _editingUser.FullName;
            PanelUsername.Visibility = Visibility.Collapsed;
            PanelPassword.Visibility = Visibility.Collapsed;
            CboRole.SelectedIndex = _editingUser.IsAdmin ? 1 : 0;
            ChkViewAllDiaries.IsChecked = _editingUser.CanViewAllDiaries;
            ChkIsActive.IsChecked = _editingUser.IsActive;
        }

        UpdateRoleDependentUi();
    }

    private string SelectedRole => (CboRole.SelectedItem as ComboBoxItem)?.Tag as string ?? "user";

    private void CboRole_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateRoleDependentUi();

    private void UpdateRoleDependentUi()
    {
        var isAdmin = SelectedRole == "admin";
        ChkViewAllDiaries.IsEnabled = isAdmin;
        if (!isAdmin) ChkViewAllDiaries.IsChecked = false;

        if (_editingUser is null)
        {
            LblCpf.Text = isAdmin
                ? "CPF * (obrigatório para Administrador)"
                : "CPF (opcional para usuário padrão)";
        }
        else
        {
            LblCpf.Text = _editingUser.HasCpf
                ? $"Atualizar CPF (atual: {_editingUser.MaskedCpf} — deixe vazio para manter)"
                : (isAdmin ? "CPF * (obrigatório para Administrador)" : "CPF (opcional)");
        }
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        TxtError.Visibility = Visibility.Collapsed;
        BtnSave.IsEnabled = false;
        try
        {
            if (_editingUser is null)
            {
                var created = await _authService.CreateUserAsync(
                    _requester,
                    TxtUsername.Text,
                    TxtFullName.Text,
                    PwdPassword.Password,
                    SelectedRole,
                    ChkViewAllDiaries.IsChecked == true,
                    TxtCpf.Text,
                    requireCpfForAdmin: true);

                if (!created.Success)
                {
                    TxtError.Text = created.Message;
                    TxtError.Visibility = Visibility.Visible;
                    return;
                }
            }
            else
            {
                var updated = await _authService.UpdateUserPermissionsAsync(
                    _requester,
                    _editingUser.Id,
                    TxtFullName.Text,
                    SelectedRole,
                    ChkViewAllDiaries.IsChecked == true,
                    ChkIsActive.IsChecked == true,
                    TxtCpf.Text,
                    requireCpfForAdmin: SelectedRole == "admin" && !_editingUser.HasCpf);

                if (!updated.Success)
                {
                    TxtError.Text = updated.Message;
                    TxtError.Visibility = Visibility.Visible;
                    return;
                }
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
