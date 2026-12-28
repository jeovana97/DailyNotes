using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace DailyNotes.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IAuthenticationService _authService;
    private readonly ISettingsService _settingsService;
    private readonly ITaskReminderService _taskReminderService;
    private readonly IBackupService _backupService;
    private readonly IThemeManager _themeManager;
    private readonly IDialogService _dialogService;
    private readonly IAppPaths _paths;

    private readonly Dictionary<string, ViewModelBase> _viewCache = new(StringComparer.OrdinalIgnoreCase);
    private string? _pendingToastProtocolUrl;
    private int _checkingRemindersFlag;
    private int _checkingBackupFlag;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAuthenticated))]
    [NotifyPropertyChangedFor(nameof(IsAdmin))]
    [NotifyPropertyChangedFor(nameof(NeedsAdminCpfWarning))]
    [NotifyPropertyChangedFor(nameof(UserInitials))]
    [NotifyPropertyChangedFor(nameof(UserFullName))]
    [NotifyPropertyChangedFor(nameof(UserRoleLabel))]
    [NotifyPropertyChangedFor(nameof(UserCpfLabel))]
    private User? _currentUser;

    [ObservableProperty]
    private ViewModelBase? _currentViewModel;

    [ObservableProperty]
    private string _currentSectionKey = "diary";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarWidth))]
    [NotifyPropertyChangedFor(nameof(CollapseButtonIcon))]
    [NotifyPropertyChangedFor(nameof(AvatarSize))]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private string _profilePhotoPath = string.Empty;

    [ObservableProperty]
    private string _currentThemeKey = "claro";

    public LoginViewModel LoginViewModel { get; }

    public bool IsAuthenticated => CurrentUser is not null;
    public bool IsAdmin => CurrentUser?.IsAdmin ?? false;
    public bool NeedsAdminCpfWarning => CurrentUser is { IsAdmin: true, HasCpf: false };
    public string UserInitials => CurrentUser?.Initials ?? "U";
    public string UserFullName => CurrentUser?.FullName ?? string.Empty;
    public string UserRoleLabel => CurrentUser?.IsAdmin == true ? "🛡️ Administrador" : "👤 Usuário";
    public string UserCpfLabel => CurrentUser is null
        ? string.Empty
        : CurrentUser.HasCpf
            ? $"CPF: {CurrentUser.MaskedCpf}"
            : (CurrentUser.IsAdmin ? "⚠️ CPF obrigatório pendente" : "Cadastrar CPF");

    public bool IsDevMode => _paths.IsDevMode;
    public string AppName => _paths.AppName;
    public string AppVersion => _paths.AppVersion;
    public string VersionFooterText => $"v{_paths.AppVersion} • Windows";
    public string WindowTitle => _paths.IsDevMode
        ? $"{_paths.AppName} v{_paths.AppVersion}  [🧪 Base de Testes]"
        : $"{_paths.AppName} v{_paths.AppVersion}";

    public double SidebarWidth => IsSidebarCollapsed ? 76 : 244;
    public string CollapseButtonIcon => IsSidebarCollapsed ? "▶" : "◀";
    public double AvatarSize => IsSidebarCollapsed ? 36 : 44;

    public MainWindowViewModel(
        IServiceProvider serviceProvider,
        IAuthenticationService authService,
        ISettingsService settingsService,
        ITaskReminderService taskReminderService,
        IBackupService backupService,
        IThemeManager themeManager,
        IDialogService dialogService,
        IAppPaths paths,
        LoginViewModel loginViewModel)
    {
        _serviceProvider = serviceProvider;
        _authService = authService;
        _settingsService = settingsService;
        _taskReminderService = taskReminderService;
        _backupService = backupService;
        _themeManager = themeManager;
        _dialogService = dialogService;
        _paths = paths;
        LoginViewModel = loginViewModel;

        LoginViewModel.LoginSucceeded += user => _ = OnLoginSuccessAsync(user);
    }

    public async Task InitializeAsync()
    {
        var lastSettings = await _settingsService.GetLastSavedSettingsAsync();
        _themeManager.ApplySettings(lastSettings);
        CurrentThemeKey = lastSettings.Tema;

        await LoginViewModel.InitializeAsync();
    }

    public async Task OnLoginSuccessAsync(User user)
    {
        _viewCache.Clear();
        CurrentUser = user;

        var settings = await _settingsService.GetSettingsAsync(user.Id, user.ThemePreference);
        _themeManager.ApplySettings(settings);
        CurrentThemeKey = settings.Tema;
        ProfilePhotoPath = settings.FotoPerfil;
        IsSidebarCollapsed = settings.MenuRecolhido;

        await NavigateAsync("diary");

        // Alerta de CPF obrigatório para Administrador legado sem CPF
        if (user.IsAdmin && !user.HasCpf)
        {
            await OpenRegisterCpfAsync();
        }

        // Processa clique pendente de notificação Toast, se o app foi aberto a partir de um alerta
        if (!string.IsNullOrWhiteSpace(_pendingToastProtocolUrl))
        {
            var url = _pendingToastProtocolUrl;
            _pendingToastProtocolUrl = null;
            await HandleToastProtocolUrlAsync(url);
        }

        // Verificação inicial de lembretes devidos em background
        _ = CheckDueRemindersAsync();
    }

    public void QueuePendingToastProtocolUrl(string url) => _pendingToastProtocolUrl = url;

    public async Task CheckDueRemindersAsync()
    {
        var user = CurrentUser;
        if (user is null) return;
        if (Interlocked.Exchange(ref _checkingRemindersFlag, 1) != 0) return;

        try
        {
            var dispatched = await _taskReminderService.CheckAndNotifyDueRemindersAsync(user.Id);
            if (dispatched.Count > 0 && _viewCache.TryGetValue("schedules", out var cached) && cached is SchedulesViewModel schedVm)
            {
                await schedVm.RefreshAsync();
            }
        }
        finally
        {
            Interlocked.Exchange(ref _checkingRemindersFlag, 0);
        }

        _ = CheckDueAutoBackupAsync();
    }

    public async Task CheckDueAutoBackupAsync()
    {
        if (CurrentUser is null) return;
        if (Interlocked.Exchange(ref _checkingBackupFlag, 1) != 0) return;

        try
        {
            await _backupService.CheckAndRunDueAutoBackupAsync();
        }
        catch
        {
        }
        finally
        {
            Interlocked.Exchange(ref _checkingBackupFlag, 0);
        }
    }

    public async Task HandleToastProtocolUrlAsync(string rawUrl)
    {
        if (CurrentUser is null)
        {
            _pendingToastProtocolUrl = rawUrl;
            return;
        }

        var cmd = TaskReminderService.ParseToastProtocolUrl(rawUrl);
        if (cmd is null) return;

        if (cmd.Action is "open_task" or "open")
        {
            await NavigateToSectionAsync("schedules", cmd.TaskId?.ToString());
        }
        else if (cmd.Action is "snooze_task" or "snooze" && cmd.TaskId.HasValue)
        {
            var res = await _taskReminderService.SnoozeTaskReminderAsync(cmd.TaskId.Value, cmd.Minutes);
            if (res.Success && _viewCache.TryGetValue("schedules", out var cached) && cached is SchedulesViewModel schedVm)
            {
                await schedVm.RefreshAsync();
            }
        }
    }

    [RelayCommand]
    private async Task ToggleSidebarAsync()
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
        if (CurrentUser is not null)
        {
            await _settingsService.SaveSidebarCollapsedAsync(CurrentUser.Id, IsSidebarCollapsed);
        }
    }

    [RelayCommand]
    public Task NavigateAsync(string sectionKey) => NavigateToSectionAsync(sectionKey, null);

    [RelayCommand]
    private Task OpenProfileSettingsAsync() => NavigateToSectionAsync("settings", "profile");

    public async Task NavigateToSectionAsync(string sectionKey, string? subSection = null)
    {
        if (CurrentUser is null) return;

        var key = (sectionKey ?? "diary").Trim().ToLowerInvariant();
        if (key == "backup")
        {
            key = "settings";
            subSection ??= "backup";
        }

        if (key == "users" && !CurrentUser.IsAdmin)
        {
            _dialogService.ShowError("Acesso Negado", "Apenas administradores podem gerenciar usuários.");
            return;
        }

        // Proteção contra perda de alterações visuais não salvas ao sair de Configurações
        if (!string.Equals(CurrentSectionKey, key, StringComparison.OrdinalIgnoreCase) &&
            CurrentViewModel is SettingsViewModel leavingSettings &&
            !leavingSettings.ConfirmDiscardIfUnsaved())
        {
            return;
        }

        CurrentSectionKey = key;

        if (!_viewCache.TryGetValue(key, out var vm))
        {
            vm = CreateViewModelForSection(key);
            _viewCache[key] = vm;
        }

        CurrentViewModel = vm;

        if (vm is UsersViewModel usersVm)
        {
            await usersVm.LoadAsync(CurrentUser);
        }
        else if (vm is SettingsViewModel settingsVm)
        {
            await settingsVm.LoadAsync(CurrentUser, subSection);
        }
        else if (vm is DiaryViewModel diaryVm)
        {
            await diaryVm.ActivateAsync(CurrentUser, subSection);
        }
        else if (vm is NotesViewModel notesVm)
        {
            long? openNoteId = null;
            long? focusFolderId = null;
            if (!string.IsNullOrWhiteSpace(subSection))
            {
                if (subSection.StartsWith("folder:", StringComparison.OrdinalIgnoreCase) &&
                    long.TryParse(subSection["folder:".Length..], out var fid))
                {
                    focusFolderId = fid;
                }
                else if (long.TryParse(subSection, out var nid))
                {
                    openNoteId = nid;
                }
            }

            await notesVm.ActivateAsync(CurrentUser, openNoteId, focusFolderId);
        }
        else if (vm is SearchViewModel searchVm)
        {
            await searchVm.ActivateAsync(CurrentUser);
        }
        else if (vm is SchedulesViewModel schedulesVm)
        {
            long? openTaskId = long.TryParse(subSection, out var tid) ? tid : null;
            await schedulesVm.ActivateAsync(CurrentUser, openTaskId);
        }
        else if (vm is HistoryViewModel historyVm)
        {
            await historyVm.ActivateAsync(CurrentUser, subSection);
        }
        else if (vm is ImportViewModel importVm)
        {
            await importVm.ActivateAsync(CurrentUser);
        }
    }

    public bool ConfirmCanCloseOrLeaveSession()
    {
        foreach (var cached in _viewCache.Values)
        {
            if (cached is SettingsViewModel settingsVm && !settingsVm.ConfirmDiscardIfUnsaved())
            {
                return false;
            }

            if (cached is DiaryViewModel diaryVm && diaryVm.HasUnsavedChanges)
            {
                var choice = _dialogService.AskUnsavedChanges(
                    "Existem alterações não salvas no Diário do Dia.\nDeseja salvá-las antes de sair?");
                if (choice == Views.Dialogs.UnsavedChangesChoice.Cancel) return false;
                if (choice == Views.Dialogs.UnsavedChangesChoice.Save) diaryVm.SaveAsync().GetAwaiter().GetResult();
                else diaryVm.HasUnsavedChanges = false;
            }

            if (cached is NotesViewModel notesVm && notesVm.HasUnsavedChanges)
            {
                var choice = _dialogService.AskUnsavedChanges(
                    "Existem alterações não salvas em Notas & Pastas.\nDeseja salvá-las antes de sair?");
                if (choice == Views.Dialogs.UnsavedChangesChoice.Cancel) return false;
                if (choice == Views.Dialogs.UnsavedChangesChoice.Save) notesVm.SaveNoteAsync(silent: false).GetAwaiter().GetResult();
                else notesVm.HasUnsavedChanges = false;
            }
        }

        return true;
    }

    private ViewModelBase CreateViewModelForSection(string key) => key switch
    {
        "users" => _serviceProvider.GetRequiredService<UsersViewModel>(),
        "settings" => CreateConfiguredSettingsViewModel(),
        "diary" => CreateConfiguredDiaryViewModel(),
        "notes" => CreateConfiguredNotesViewModel(),
        "search" => CreateConfiguredSearchViewModel(),
        "schedules" => _serviceProvider.GetRequiredService<SchedulesViewModel>(),
        "history" => CreateConfiguredHistoryViewModel(),
        "import" => CreateConfiguredImportViewModel(),
        _ => new ModulePlaceholderViewModel("📓", _paths.AppName, $"v{_paths.AppVersion}", "Módulo em construção.", string.Empty)
    };

    private DiaryViewModel CreateConfiguredDiaryViewModel()
    {
        var vm = _serviceProvider.GetRequiredService<DiaryViewModel>();
        vm.NavigationRequested += target => _ = NavigateAsync(target);
        return vm;
    }

    private NotesViewModel CreateConfiguredNotesViewModel()
    {
        var vm = _serviceProvider.GetRequiredService<NotesViewModel>();
        vm.NavigationRequested += target => _ = NavigateAsync(target);
        return vm;
    }

    private SearchViewModel CreateConfiguredSearchViewModel()
    {
        var vm = _serviceProvider.GetRequiredService<SearchViewModel>();
        vm.NavigationRequested += (section, subSection) => _ = NavigateToSectionAsync(section, subSection);
        return vm;
    }

    private HistoryViewModel CreateConfiguredHistoryViewModel()
    {
        var vm = _serviceProvider.GetRequiredService<HistoryViewModel>();
        vm.NavigationRequested += (section, subSection) => _ = NavigateToSectionAsync(section, subSection);
        return vm;
    }

    private ImportViewModel CreateConfiguredImportViewModel()
    {
        var vm = _serviceProvider.GetRequiredService<ImportViewModel>();
        vm.NavigationRequested += (section, subSection) => _ = NavigateToSectionAsync(section, subSection);
        vm.ImportCompleted += (isNotes, targetFolderId, lastNoteId) => _ = OnImportCompletedAsync(isNotes, targetFolderId);
        return vm;
    }

    private async Task OnImportCompletedAsync(bool isNotesDestination, long? targetFolderId)
    {
        if (isNotesDestination)
        {
            if (_viewCache.TryGetValue("notes", out var cachedNotes) && cachedNotes is NotesViewModel notesVm)
            {
                await notesVm.RefreshAfterExternalImportAsync(targetFolderId);
            }
        }
        else
        {
            if (_viewCache.TryGetValue("diary", out var cachedDiary) && cachedDiary is DiaryViewModel diaryVm)
            {
                await diaryVm.RefreshAfterExternalImportAsync();
            }
        }
    }

    private SettingsViewModel CreateConfiguredSettingsViewModel()
    {
        var vm = _serviceProvider.GetRequiredService<SettingsViewModel>();
        vm.SettingsSavedOrApplied += settings =>
        {
            CurrentThemeKey = settings.Tema;
            ProfilePhotoPath = settings.FotoPerfil;
        };
        vm.RequestOpenChangePassword += () => _ = OpenChangePasswordAsync();
        vm.RequestOpenRegisterCpf += () => _ = OpenRegisterCpfAsync();
        vm.RequestOpenInfoTopic += OpenInfoTopic;
        vm.DatabaseRestored += () => _ = OnDatabaseRestoredAsync();
        return vm;
    }

    private async Task OnDatabaseRestoredAsync()
    {
        if (CurrentUser is null) return;
        var refreshed = await _authService.GetUserByIdAsync(CurrentUser.Id);
        if (refreshed is not null)
        {
            await OnLoginSuccessAsync(refreshed);
        }
        else
        {
            _viewCache.Clear();
            CurrentViewModel = null;
            CurrentUser = null;
            ProfilePhotoPath = string.Empty;
            await LoginViewModel.InitializeAsync();
        }
    }

    [RelayCommand]
    private async Task ToggleQuickThemeAsync()
    {
        if (CurrentUser is null) return;

        var current = await _settingsService.GetSettingsAsync(CurrentUser.Id, CurrentUser.ThemePreference);
        var nextKey = string.Equals(current.Tema, "escuro", StringComparison.OrdinalIgnoreCase) ? "claro" : "escuro";
        var preset = ThemePresets.GetPreset(nextKey);

        current.Tema = preset.Key;
        current.CorFundo = preset.CorFundo;
        current.CorPainel = preset.CorPainel;
        current.CorMenu = preset.CorMenu;
        current.CorBotao = preset.CorBotao;
        current.CorTexto = preset.CorTexto;
        current.CorDestaque = preset.CorDestaque;
        current.CorBorda = preset.CorBorda;

        var saved = await _settingsService.SaveSettingsAsync(current, IsSidebarCollapsed);
        _themeManager.ApplySettings(saved);
        CurrentThemeKey = saved.Tema;
    }

    [RelayCommand]
    private async Task OpenRegisterCpfAsync()
    {
        if (CurrentUser is null) return;
        if (await _dialogService.ShowRegisterCpfDialogAsync(CurrentUser))
        {
            var refreshed = await _authService.GetUserByIdAsync(CurrentUser.Id);
            if (refreshed is not null)
            {
                CurrentUser = refreshed;
            }
        }
    }

    [RelayCommand]
    private async Task OpenChangePasswordAsync()
    {
        if (CurrentUser is null) return;
        await _dialogService.ShowSelfPasswordChangeDialogAsync(CurrentUser);
    }

    [RelayCommand]
    private async Task OpenSwitchUserAsync()
    {
        if (CurrentUser is null) return;
        if (!ConfirmCanCloseOrLeaveSession()) return;

        var switchedUser = await _dialogService.ShowSwitchUserDialogAsync(CurrentUser);
        if (switchedUser is not null)
        {
            await OnLoginSuccessAsync(switchedUser);
        }
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        if (CurrentUser is null) return;
        if (!ConfirmCanCloseOrLeaveSession()) return;

        var confirmed = _dialogService.AskConfirmation("Sair da Conta", "Deseja encerrar a sessão atual e voltar para a tela de login?");
        if (!confirmed) return;

        _viewCache.Clear();
        CurrentViewModel = null;
        CurrentUser = null;
        ProfilePhotoPath = string.Empty;
        await LoginViewModel.InitializeAsync();
    }

    [RelayCommand]
    private void OpenShortcuts() => _dialogService.ShowShortcutsDialog();

    [RelayCommand]
    private void OpenWhatsNew() => _dialogService.ShowWhatsNewDialog();

    [RelayCommand]
    private void OpenUpdateCheck() => _dialogService.ShowUpdateCheckDialog();

    private void OpenInfoTopic(string topic)
    {
        if (topic.Contains("Atalho", StringComparison.OrdinalIgnoreCase)) _dialogService.ShowShortcutsDialog();
        else if (topic.Contains("Dicion", StringComparison.OrdinalIgnoreCase)) _dialogService.ShowCustomDictionaryDialog();
        else if (topic.Contains("Novidad", StringComparison.OrdinalIgnoreCase)) _dialogService.ShowWhatsNewDialog();
        else if (topic.Contains("Atualiz", StringComparison.OrdinalIgnoreCase)) _dialogService.ShowUpdateCheckDialog();
    }
}
