using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DailyNotes.Desktop.ViewModels;

namespace DailyNotes.Desktop.Views;

public partial class LoginView : UserControl
{
    private bool _syncingPassword;

    public LoginView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is INotifyPropertyChanged oldVm)
        {
            oldVm.PropertyChanged -= OnVmPropertyChanged;
        }

        if (e.NewValue is LoginViewModel newVm)
        {
            newVm.PropertyChanged += OnVmPropertyChanged;
            SyncPasswordBoxFromVm(newVm);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not LoginViewModel vm) return;

        if (e.PropertyName is nameof(LoginViewModel.Password) or nameof(LoginViewModel.Mode))
        {
            SyncPasswordBoxFromVm(vm);
        }
    }

    private void SyncPasswordBoxFromVm(LoginViewModel vm)
    {
        _syncingPassword = true;
        try
        {
            if (PwdLogin.Password != vm.Password)
            {
                PwdLogin.Password = vm.Password ?? string.Empty;
            }

            if (vm.Mode != LoginScreenMode.SetupAdmin)
            {
                PwdSetup.Password = string.Empty;
                PwdSetupConfirm.Password = string.Empty;
            }

            if (vm.Mode != LoginScreenMode.RegisterUser)
            {
                PwdReg.Password = string.Empty;
                PwdRegConfirm.Password = string.Empty;
            }

            if (vm.Mode != LoginScreenMode.RecoverStep3NewPassword)
            {
                PwdRecNew.Password = string.Empty;
                PwdRecConfirm.Password = string.Empty;
            }
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void PwdLogin_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword || DataContext is not LoginViewModel vm) return;
        vm.Password = PwdLogin.Password;
    }

    private void PwdSetup_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword || DataContext is not LoginViewModel vm) return;
        vm.Password = PwdSetup.Password;
    }

    private void PwdSetupConfirm_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword || DataContext is not LoginViewModel vm) return;
        vm.ConfirmPassword = PwdSetupConfirm.Password;
    }

    private void PwdReg_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword || DataContext is not LoginViewModel vm) return;
        vm.Password = PwdReg.Password;
    }

    private void PwdRegConfirm_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword || DataContext is not LoginViewModel vm) return;
        vm.ConfirmPassword = PwdRegConfirm.Password;
    }

    private void PwdRecNew_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword || DataContext is not LoginViewModel vm) return;
        vm.RecoveryNewPassword = PwdRecNew.Password;
    }

    private void PwdRecConfirm_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword || DataContext is not LoginViewModel vm) return;
        vm.RecoveryConfirmPassword = PwdRecConfirm.Password;
    }

    private void LoginInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is LoginViewModel vm && vm.LoginCommand.CanExecute(null))
        {
            vm.LoginCommand.Execute(null);
        }
    }
}
