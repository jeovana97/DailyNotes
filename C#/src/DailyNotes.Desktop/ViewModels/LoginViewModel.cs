using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Desktop.ViewModels;

public enum LoginScreenMode
{
    Login = 0,
    SetupAdmin = 1,
    RegisterUser = 2,
    RecoverStep1Username = 3,
    RecoverStep2Cpf = 4,
    RecoverStep2BindCpf = 5,
    RecoverStep3NewPassword = 6
}

public sealed partial class LoginViewModel : ViewModelBase
{
    private readonly IAuthenticationService _authService;
    private readonly IAppPaths _paths;

    private string _recoveryToken = string.Empty;

    public event Action<User>? LoginSucceeded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoginMode))]
    [NotifyPropertyChangedFor(nameof(IsSetupAdminMode))]
    [NotifyPropertyChangedFor(nameof(IsRegisterMode))]
    [NotifyPropertyChangedFor(nameof(IsRecoverStep1))]
    [NotifyPropertyChangedFor(nameof(IsRecoverStep2Cpf))]
    [NotifyPropertyChangedFor(nameof(IsRecoverStep2BindCpf))]
    [NotifyPropertyChangedFor(nameof(IsRecoverStep3Password))]
    private LoginScreenMode _mode = LoginScreenMode.Login;

    // Campos de Login
    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private bool _showPassword;
    [ObservableProperty] private bool _rememberCredentials;

    // Campos de Setup / Autocadastro
    [ObservableProperty] private string _fullName = string.Empty;
    [ObservableProperty] private string _cpf = string.Empty;
    [ObservableProperty] private string _confirmPassword = string.Empty;

    // Campos de Recuperação de Senha
    [ObservableProperty] private string _recoveryUsername = string.Empty;
    [ObservableProperty] private string _recoveryCpf = string.Empty;
    [ObservableProperty] private string _recoveryNewCpf = string.Empty;
    [ObservableProperty] private string _recoveryNewPassword = string.Empty;
    [ObservableProperty] private string _recoveryConfirmPassword = string.Empty;

    public bool IsDevMode => _paths.IsDevMode;
    public string AppName => _paths.AppName;
    public string AppVersion => _paths.AppVersion;

    public bool IsLoginMode => Mode == LoginScreenMode.Login;
    public bool IsSetupAdminMode => Mode == LoginScreenMode.SetupAdmin;
    public bool IsRegisterMode => Mode == LoginScreenMode.RegisterUser;
    public bool IsRecoverStep1 => Mode == LoginScreenMode.RecoverStep1Username;
    public bool IsRecoverStep2Cpf => Mode == LoginScreenMode.RecoverStep2Cpf;
    public bool IsRecoverStep2BindCpf => Mode == LoginScreenMode.RecoverStep2BindCpf;
    public bool IsRecoverStep3Password => Mode == LoginScreenMode.RecoverStep3NewPassword;

    public LoginViewModel(IAuthenticationService authService, IAppPaths paths)
    {
        _authService = authService;
        _paths = paths;
    }

    public async Task InitializeAsync()
    {
        ClearMessages();
        IsBusy = true;
        try
        {
            var userCount = await _authService.CountUsersAsync();
            if (userCount == 0)
            {
                Mode = LoginScreenMode.SetupAdmin;
                return;
            }

            Mode = LoginScreenMode.Login;
            var saved = await _authService.GetSavedLoginCredentialsAsync();
            if (saved.RememberEnabled)
            {
                RememberCredentials = true;
                Username = saved.Username;
                Password = saved.Password;
            }
            else
            {
                RememberCredentials = false;
                Username = string.Empty;
                Password = string.Empty;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnRememberCredentialsChanged(bool value)
    {
        if (!value)
        {
            _ = _authService.ClearSavedLoginCredentialsAsync();
        }
    }

    [RelayCommand]
    private void ToggleShowPassword() => ShowPassword = !ShowPassword;

    [RelayCommand]
    private async Task LoginAsync()
    {
        ClearMessages();
        IsBusy = true;
        try
        {
            var result = await _authService.AuthenticateAsync(Username, Password);
            if (!result.Success || result.Value is null)
            {
                ErrorMessage = result.Message;
                return;
            }

            if (RememberCredentials)
            {
                await _authService.SaveLoginCredentialsAsync(Username, Password);
            }
            else
            {
                await _authService.ClearSavedLoginCredentialsAsync();
            }

            LoginSucceeded?.Invoke(result.Value);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CreateInitialAdminAsync()
    {
        ClearMessages();
        if (!string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "A confirmação de senha não confere.";
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.CreateInitialAdminAsync(
                Username,
                FullName,
                Password,
                Cpf,
                requireCpf: true);

            if (!result.Success || result.Value is null)
            {
                ErrorMessage = result.Message;
                return;
            }

            LoginSucceeded?.Invoke(result.Value);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenRegister()
    {
        ClearMessages();
        FullName = string.Empty;
        Username = string.Empty;
        Cpf = string.Empty;
        Password = string.Empty;
        ConfirmPassword = string.Empty;
        Mode = LoginScreenMode.RegisterUser;
    }

    [RelayCommand]
    private async Task RegisterUserAsync()
    {
        ClearMessages();
        if (!string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "A confirmação de senha não confere.";
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.RegisterUserAsync(Username, FullName, Password, Cpf);
            if (!result.Success || result.Value is null)
            {
                ErrorMessage = result.Message;
                return;
            }

            var createdUsername = result.Value.Username;
            Password = string.Empty;
            ConfirmPassword = string.Empty;
            FullName = string.Empty;
            Cpf = string.Empty;
            Username = createdUsername;
            Mode = LoginScreenMode.Login;
            StatusMessage = result.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenForgotPassword()
    {
        ClearMessages();
        _recoveryToken = string.Empty;
        RecoveryUsername = Username;
        RecoveryCpf = string.Empty;
        RecoveryNewCpf = string.Empty;
        RecoveryNewPassword = string.Empty;
        RecoveryConfirmPassword = string.Empty;
        Mode = LoginScreenMode.RecoverStep1Username;
    }

    [RelayCommand]
    private async Task RecoveryCheckUsernameAsync()
    {
        ClearMessages();
        IsBusy = true;
        try
        {
            var check = await _authService.CheckPasswordRecoveryRequirementAsync(RecoveryUsername);
            if (check.Requirement != PasswordRecoveryRequirement.RequireCpf)
            {
                ErrorMessage = check.Message;
                return;
            }

            StatusMessage = check.Message;
            Mode = LoginScreenMode.RecoverStep2Cpf;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RecoveryVerifyCpfAsync()
    {
        ClearMessages();
        IsBusy = true;
        try
        {
            var verification = await _authService.VerifyPasswordRecoveryIdentityAsync(RecoveryUsername, RecoveryCpf);
            if (!verification.Success || string.IsNullOrEmpty(verification.Token))
            {
                ErrorMessage = verification.Message;
                return;
            }

            _recoveryToken = verification.Token;
            StatusMessage = verification.Message;
            Mode = verification.RequiresCpfRegistration
                ? LoginScreenMode.RecoverStep2BindCpf
                : LoginScreenMode.RecoverStep3NewPassword;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RecoveryBindNewCpfAsync()
    {
        ClearMessages();
        IsBusy = true;
        try
        {
            var bind = await _authService.BindCpfInPasswordRecoveryAsync(_recoveryToken, RecoveryNewCpf);
            if (!bind.Success)
            {
                ErrorMessage = bind.Message;
                return;
            }

            StatusMessage = bind.Message;
            Mode = LoginScreenMode.RecoverStep3NewPassword;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RecoveryCompleteAsync()
    {
        ClearMessages();
        IsBusy = true;
        try
        {
            var done = await _authService.CompletePasswordRecoveryAsync(
                _recoveryToken,
                RecoveryNewPassword,
                RecoveryConfirmPassword);

            if (!done.Success)
            {
                ErrorMessage = done.Message;
                return;
            }

            _recoveryToken = string.Empty;
            Username = RecoveryUsername.Trim();
            Password = string.Empty;
            RememberCredentials = false;
            Mode = LoginScreenMode.Login;
            StatusMessage = done.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void BackToLogin()
    {
        ClearMessages();
        _recoveryToken = string.Empty;
        Mode = LoginScreenMode.Login;
    }
}
