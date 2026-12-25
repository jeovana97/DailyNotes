using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.ViewModels;

public sealed partial class ThemeCardItem : ObservableObject
{
    public ThemePreset Preset { get; }
    public string Key => Preset.Key;
    public string DisplayName => Preset.DisplayName;
    public string SwatchFundo => Preset.CorFundo;
    public string SwatchMenu => Preset.CorMenu;
    public string SwatchPainel => Preset.CorPainel;
    public string SwatchDestaque => Preset.CorDestaque;
    public string SwatchTexto => Preset.CorTexto;

    [ObservableProperty]
    private bool _isSelected;

    public ThemeCardItem(ThemePreset preset)
    {
        Preset = preset;
    }
}

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly IThemeManager _themeManager;
    private readonly ISystemFontsProvider _fontsProvider;
    private readonly IProfilePhotoValidator _photoValidator;
    private readonly IDialogService _dialogService;
    private readonly IAppPaths _paths;
    private readonly IBackupService? _backupService;

    private User? _currentUser;
    private AppSettings _savedSettings = AppSettings.CreateDefault();
    private bool _loading;
    private bool _fontsLoaded;
    private bool _backupLoaded;
    private IReadOnlyList<string> _allInstalledFonts = [];

    public event Action<AppSettings>? SettingsSavedOrApplied;
    public event Action? RequestOpenChangePassword;
    public event Action? RequestOpenRegisterCpf;
    public event Action<string>? RequestOpenInfoTopic;
    public event Action? DatabaseRestored;

    // Navegação entre as 6 categorias
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearanceTab))]
    [NotifyPropertyChangedFor(nameof(IsColorsTab))]
    [NotifyPropertyChangedFor(nameof(IsFontsTab))]
    [NotifyPropertyChangedFor(nameof(IsProfileTab))]
    [NotifyPropertyChangedFor(nameof(IsBackupTab))]
    [NotifyPropertyChangedFor(nameof(IsOtherTab))]
    [NotifyPropertyChangedFor(nameof(ShowLivePreviewCard))]
    private string _activeCategory = "appearance";

    public bool IsAppearanceTab => ActiveCategory == "appearance";
    public bool IsColorsTab => ActiveCategory == "colors";
    public bool IsFontsTab => ActiveCategory == "fonts";
    public bool IsProfileTab => ActiveCategory == "profile";
    public bool IsBackupTab => ActiveCategory == "backup";
    public bool IsOtherTab => ActiveCategory == "other";
    public bool ShowLivePreviewCard => ActiveCategory is "appearance" or "colors" or "fonts" or "profile";

    // Estado de edição (Draft)
    [ObservableProperty] private string _tema = "claro";
    [ObservableProperty] private string _corFundo = "#F8FAFC";
    [ObservableProperty] private string _corPainel = "#FFFFFF";
    [ObservableProperty] private string _corMenu = "#F1F5F9";
    [ObservableProperty] private string _corBotao = "#E2E8F0";
    [ObservableProperty] private string _corTexto = "#0F172A";
    [ObservableProperty] private string _corDestaque = "#2563EB";
    [ObservableProperty] private string _corBorda = "#CBD5E1";

    [ObservableProperty] private string _fonteGeral = "Segoe UI";
    [ObservableProperty] private int _tamanhoFonte = 13;
    [ObservableProperty] private string _estiloFonteGeral = "normal";

    [ObservableProperty] private string _fonteAnotacao = "Segoe UI";
    [ObservableProperty] private int _tamanhoFonteAnotacao = 15;
    [ObservableProperty] private string _estiloFonteAnotacao = "normal";

    [ObservableProperty] private int _tamanhoFonteMenu = 13;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfilePhoto))]
    [NotifyPropertyChangedFor(nameof(ProfilePhotoSummary))]
    private string _fotoPerfil = string.Empty;

    [ObservableProperty] private string _fontSearchFilter = string.Empty;

    // Estado visual derivado / WCAG / Dirty
    [ObservableProperty] private string _contrastWarning = string.Empty;
    [ObservableProperty] private string _previewPrimaryFg = "#FFFFFF";
    [ObservableProperty] private string _previewButtonFg = "#0F172A";
    [ObservableProperty] private string _previewTextMuted = "#64748B";
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private bool _isPreviewActive;

    // Estado da Aba 5 — Backup Incremental, Restauração e Exportação TXT
    [ObservableProperty] private bool _backupEnabled;
    [ObservableProperty] private string _backupTargetDir = string.Empty;
    [ObservableProperty] private string _backupScheduleDateBr = DateTime.Today.ToString("dd/MM/yyyy");
    [ObservableProperty] private string _backupScheduleTime = "18:00";
    [ObservableProperty] private bool _backupRepeatDaily = true;
    [ObservableProperty] private int _backupRetentionDays = 7;
    [ObservableProperty] private string _backupLastRunDisplay = "Nenhum backup automático executado ainda.";
    [ObservableProperty] private bool _isBackupBusy;
    [ObservableProperty] private string _backupStatusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasManagedBackups))]
    private int _managedBackupsCount;

    public bool HasManagedBackups => ManagedBackupsCount > 0;
    public ObservableCollection<BackupFileItemDto> ManagedBackups { get; } = [];

    public ObservableCollection<ThemeCardItem> ThemeCards { get; } = [];
    public ObservableCollection<string> FilteredFonts { get; } = [];

    public IReadOnlyList<int> GeneralFontSizes { get; } = Enumerable.Range(9, 14).ToList();    // 9..22
    public IReadOnlyList<int> NoteFontSizes { get; } = Enumerable.Range(10, 23).ToList();      // 10..32
    public IReadOnlyList<int> MenuFontSizes { get; } = Enumerable.Range(10, 11).ToList();      // 10..20
    public IReadOnlyList<string> FontStyles { get; } = ["normal", "bold"];

    public string UserInitials => _currentUser?.Initials ?? "U";
    public string UserFullName => _currentUser?.FullName ?? "Usuário";
    public string UserRoleLabel => _currentUser?.IsAdmin == true ? "🛡️ Administrador" : "👤 Usuário";
    public string UserCpfSummary => _currentUser is null
        ? string.Empty
        : _currentUser.HasCpf
            ? $"CPF cadastrado: {_currentUser.MaskedCpf}"
            : (_currentUser.IsAdmin ? "⚠️ CPF obrigatório pendente" : "Nenhum CPF vinculado");

    public bool HasProfilePhoto => !string.IsNullOrWhiteSpace(FotoPerfil);
    public string ProfilePhotoSummary => string.IsNullOrWhiteSpace(FotoPerfil)
        ? "Usando avatar padrão com suas iniciais (nenhum arquivo vinculado)."
        : FotoPerfil;

    public string AppName => _paths.AppName;
    public string AppVersion => _paths.AppVersion;
    public string DatabasePath => _paths.DatabasePath;
    public string DataDirectory => _paths.DataDirectory;
    public string EnvironmentLabel => _paths.IsDevMode ? "Desenvolvimento (Base de Testes isolada)" : "Produção";

    public SettingsViewModel(
        ISettingsService settingsService,
        IThemeManager themeManager,
        ISystemFontsProvider fontsProvider,
        IProfilePhotoValidator photoValidator,
        IDialogService dialogService,
        IAppPaths paths,
        IBackupService? backupService = null)
    {
        _settingsService = settingsService;
        _themeManager = themeManager;
        _fontsProvider = fontsProvider;
        _photoValidator = photoValidator;
        _dialogService = dialogService;
        _paths = paths;
        _backupService = backupService;

        foreach (var preset in ThemePresets.All)
        {
            ThemeCards.Add(new ThemeCardItem(preset));
        }
    }

    public async Task LoadAsync(User currentUser, string? initialCategory = null)
    {
        _currentUser = currentUser;
        OnPropertyChanged(nameof(UserInitials));
        OnPropertyChanged(nameof(UserFullName));
        OnPropertyChanged(nameof(UserRoleLabel));
        OnPropertyChanged(nameof(UserCpfSummary));

        if (!string.IsNullOrWhiteSpace(initialCategory))
        {
            SelectCategory(initialCategory);
        }

        // Se já havia alterações não salvas na sessão atual, preserva rascunho ao reabrir
        if (HasUnsavedChanges && _savedSettings.UserId == currentUser.Id)
        {
            return;
        }

        ClearMessages();
        var loaded = await _settingsService.GetSettingsAsync(currentUser.Id, currentUser.ThemePreference);
        _savedSettings = loaded.Clone();
        LoadDraftFromSettings(_savedSettings);
        IsPreviewActive = false;
        HasUnsavedChanges = false;
    }

    [RelayCommand]
    public void SelectCategory(string category)
    {
        var key = (category ?? "appearance").Trim().ToLowerInvariant();
        if (key is not ("appearance" or "colors" or "fonts" or "profile" or "backup" or "other"))
        {
            key = "appearance";
        }

        ActiveCategory = key;
        if (key == "fonts")
        {
            EnsureSystemFontsLoaded();
        }
        else if (key == "backup")
        {
            _ = LoadBackupSectionAsync();
        }
    }

    private async Task LoadBackupSectionAsync()
    {
        if (_backupService is null) return;

        var cfg = await _backupService.GetAutoBackupSettingsAsync();
        BackupEnabled = cfg.Enabled;
        BackupTargetDir = cfg.TargetDir;
        BackupScheduleDateBr = DateFormatterBr.FormatDateBr(cfg.ScheduleDate);
        BackupScheduleTime = cfg.ScheduleTime;
        BackupRepeatDaily = cfg.RepeatDaily;
        BackupRetentionDays = cfg.RetentionDays;
        BackupLastRunDisplay = string.IsNullOrWhiteSpace(cfg.LastRunAt)
            ? "Nenhum backup automático registrado ainda."
            : $"Último backup automático: {DateFormatterBr.FormatTimestampBr(cfg.LastRunAt)} ({Path.GetFileName(cfg.LastBackupFile)})";

        _backupLoaded = true;
        RefreshManagedBackupsList();
    }

    private void RefreshManagedBackupsList()
    {
        ManagedBackups.Clear();
        if (_backupService is null || string.IsNullOrWhiteSpace(BackupTargetDir))
        {
            ManagedBackupsCount = 0;
            return;
        }

        foreach (var item in _backupService.ListManagedBackups(BackupTargetDir))
        {
            ManagedBackups.Add(item);
        }
        ManagedBackupsCount = ManagedBackups.Count;
    }

    [RelayCommand]
    private void PickBackupFolder()
    {
        var picked = _dialogService.PickFolder("Selecionar Pasta de Backup", BackupTargetDir);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            BackupTargetDir = picked;
            RefreshManagedBackupsList();
        }
    }

    [RelayCommand]
    private async Task SaveAutoBackupSettingsAsync()
    {
        if (_backupService is null) return;

        IsBackupBusy = true;
        try
        {
            var res = await _backupService.SaveAutoBackupSettingsAsync(
                BackupEnabled,
                BackupTargetDir,
                BackupScheduleDateBr,
                BackupScheduleTime,
                BackupRepeatDaily,
                BackupRetentionDays);

            if (res.Success)
            {
                BackupStatusMessage = $"✅ {res.Message}";
                await LoadBackupSectionAsync();
            }
            else
            {
                _dialogService.ShowError("Configuração de Backup", res.Message);
            }
        }
        finally
        {
            IsBackupBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunManualBackupNowAsync()
    {
        if (_backupService is null) return;

        var defaultName = $"backup_diario_{DateTime.Now:yyyyMMdd_HHmmss}.db";
        var destPath = _dialogService.PickSaveBackupDbFile(defaultName, BackupTargetDir);
        if (string.IsNullOrWhiteSpace(destPath)) return;

        IsBackupBusy = true;
        BackupStatusMessage = "⏳ Gerando backup incremental (SQLite + imagens)...";
        try
        {
            var res = await _backupService.CreateDatabaseBackupAsync(destPath, BackupRetentionDays);
            if (res.Success)
            {
                BackupStatusMessage = $"✅ Backup manual concluído ({Path.GetFileName(destPath)}).";
                _dialogService.ShowInfo("Backup Concluído", res.Message);
                if (_backupLoaded) RefreshManagedBackupsList();
            }
            else
            {
                BackupStatusMessage = $"❌ {res.Message}";
                _dialogService.ShowError("Erro no Backup", res.Message);
            }
        }
        finally
        {
            IsBackupBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunQuickBackupInFolderAsync()
    {
        if (_backupService is null) return;
        if (string.IsNullOrWhiteSpace(BackupTargetDir))
        {
            _dialogService.ShowError("Pasta de Backup", "Escolha primeiro uma pasta de destino para os backups.");
            return;
        }

        var destPath = Path.Combine(BackupTargetDir, $"backup_diario_auto_{DateTime.Now:yyyyMMdd_HHmmss}.db");
        IsBackupBusy = true;
        BackupStatusMessage = "⏳ Executando backup incremental na pasta configurada...";
        try
        {
            var res = await _backupService.CreateDatabaseBackupAsync(destPath, BackupRetentionDays);
            if (res.Success)
            {
                BackupStatusMessage = $"✅ Backup salvo em '{Path.GetFileName(destPath)}'.";
                _dialogService.ShowInfo("Backup Concluído", res.Message);
                RefreshManagedBackupsList();
            }
            else
            {
                BackupStatusMessage = $"❌ {res.Message}";
                _dialogService.ShowError("Erro no Backup", res.Message);
            }
        }
        finally
        {
            IsBackupBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreBackupFromFileAsync()
    {
        if (_backupService is null) return;

        var file = _dialogService.PickOpenBackupDbFile(BackupTargetDir);
        if (string.IsNullOrWhiteSpace(file)) return;

        await ExecuteRestoreFlowAsync(file);
    }

    [RelayCommand]
    private async Task RestoreSpecificBackupAsync(BackupFileItemDto? item)
    {
        if (_backupService is null || item is null) return;
        await ExecuteRestoreFlowAsync(item.FullPath);
    }

    private async Task ExecuteRestoreFlowAsync(string backupDbPath)
    {
        if (_backupService is null) return;

        var confirmed = _dialogService.AskConfirmation(
            "Confirmar Restauração de Backup",
            $"Deseja restaurar o banco de dados e as imagens a partir de:\n\n{Path.GetFileName(backupDbPath)}\n\n" +
            "Uma cópia preventiva de segurança (.safety_*.bak) do banco atual será criada automaticamente antes de sobrescrever.");
        if (!confirmed) return;

        IsBackupBusy = true;
        BackupStatusMessage = "⏳ Validando imagens e restaurando banco SQLite...";
        try
        {
            var res = await _backupService.RestoreDatabaseBackupAsync(backupDbPath);
            if (res.Success)
            {
                BackupStatusMessage = $"✅ {res.Message}";
                _dialogService.ShowInfo("Restauração Concluída", res.Message);
                DatabaseRestored?.Invoke();
            }
            else
            {
                BackupStatusMessage = $"❌ {res.Message}";
                _dialogService.ShowError("Erro na Restauração", res.Message);
            }
        }
        finally
        {
            IsBackupBusy = false;
        }
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        if (!string.IsNullOrWhiteSpace(BackupTargetDir))
        {
            Directory.CreateDirectory(BackupTargetDir);
            _dialogService.OpenFolderInExplorer(BackupTargetDir);
        }
    }

    [RelayCommand]
    private async Task ExportDiaryBatchTxtAsync()
    {
        if (_backupService is null || _currentUser is null) return;

        var dir = _dialogService.PickFolder("Escolha a pasta para exportar todas as anotações do Diário em .txt");
        if (string.IsNullOrWhiteSpace(dir)) return;

        IsBackupBusy = true;
        BackupStatusMessage = "⏳ Exportando anotações do Diário em lote (.txt)...";
        try
        {
            var res = await _backupService.ExportDiaryEntriesToFolderAsync(_currentUser, _currentUser.Id, dir);
            if (res.Success)
            {
                BackupStatusMessage = $"✅ {res.Message}";
                _dialogService.ShowInfo("Exportação em Lote Concluída", res.Message);
                _dialogService.OpenFolderInExplorer(dir);
            }
            else
            {
                _dialogService.ShowError("Erro na Exportação", res.Message);
            }
        }
        finally
        {
            IsBackupBusy = false;
        }
    }

    [RelayCommand]
    private void OpenCustomDictionary() => _dialogService.ShowCustomDictionaryDialog();

    [RelayCommand]
    private void OpenShortcuts() => _dialogService.ShowShortcutsDialog();

    [RelayCommand]
    private void SelectThemePreset(string themeKey)
    {
        var normalized = ThemePresets.NormalizeThemeKey(themeKey);
        var preset = ThemePresets.GetPreset(normalized);

        _loading = true;
        try
        {
            Tema = preset.Key;
            if (!string.Equals(preset.Key, "personalizado", StringComparison.OrdinalIgnoreCase))
            {
                CorFundo = preset.CorFundo;
                CorPainel = preset.CorPainel;
                CorMenu = preset.CorMenu;
                CorBotao = preset.CorBotao;
                CorTexto = preset.CorTexto;
                CorDestaque = preset.CorDestaque;
                CorBorda = preset.CorBorda;
            }
        }
        finally
        {
            _loading = false;
        }

        SyncThemeCardSelection();
        RecomputeDerivedVisuals();
        UpdateDirtyFlag();
    }

    [RelayCommand]
    private void PickColorToken(string tokenKey)
    {
        var (currentHex, label) = tokenKey switch
        {
            "fundo" => (CorFundo, "Cor de Fundo da Janela"),
            "painel" => (CorPainel, "Cor de Painéis e Cards"),
            "menu" => (CorMenu, "Cor do Menu Lateral"),
            "botao" => (CorBotao, "Cor de Botões Secundários"),
            "texto" => (CorTexto, "Cor do Texto Principal"),
            "destaque" => (CorDestaque, "Cor de Destaque e Seleção"),
            "borda" => (CorBorda, "Cor de Bordas e Divisórias"),
            _ => ("#2563EB", "Selecionar Cor")
        };

        var picked = _dialogService.PickColor(currentHex, label);
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        switch (tokenKey)
        {
            case "fundo": CorFundo = picked; break;
            case "painel": CorPainel = picked; break;
            case "menu": CorMenu = picked; break;
            case "botao": CorBotao = picked; break;
            case "texto": CorTexto = picked; break;
            case "destaque": CorDestaque = picked; break;
            case "borda": CorBorda = picked; break;
        }
    }

    [RelayCommand]
    private void SelectProfilePhoto()
    {
        ClearMessages();
        var filePath = _dialogService.PickProfilePhotoFile();
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var validation = _photoValidator.ValidatePhotoPath(filePath);
        if (!validation.Success)
        {
            ErrorMessage = validation.Message;
            return;
        }

        FotoPerfil = filePath;
        StatusMessage = "Foto carregada na pré-visualização. Clique em 'Salvar Configurações' para confirmar.";
    }

    [RelayCommand]
    private void RemoveProfilePhoto()
    {
        ClearMessages();
        FotoPerfil = string.Empty;
        StatusMessage = "Foto removida na pré-visualização. Clique em 'Salvar Configurações' para confirmar.";
    }

    [RelayCommand]
    private void PreviewChanges()
    {
        ClearMessages();
        var draft = BuildDraftSettings();
        _themeManager.ApplySettings(draft);
        SettingsSavedOrApplied?.Invoke(draft);
        IsPreviewActive = true;
        StatusMessage = "👁️ Pré-visualização aplicada em toda a janela (ainda não salva no banco).";
    }

    [RelayCommand]
    private void ApplyChanges()
    {
        ClearMessages();
        var draft = BuildDraftSettings();
        _themeManager.ApplySettings(draft);
        SettingsSavedOrApplied?.Invoke(draft);
        IsPreviewActive = true;
        StatusMessage = "✅ Alterações aplicadas na interface. Clique em 'Salvar Configurações' para persistir no banco.";
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (_currentUser is null) return;

        ClearMessages();
        IsBusy = true;
        try
        {
            var draft = BuildDraftSettings();
            var result = await _settingsService.ValidateAndSaveSettingsAsync(draft);
            if (!result.Success || result.Value is null)
            {
                ErrorMessage = result.Message;
                return;
            }

            _savedSettings = result.Value.Clone();
            LoadDraftFromSettings(_savedSettings);
            _themeManager.ApplySettings(_savedSettings);
            SettingsSavedOrApplied?.Invoke(_savedSettings);
            IsPreviewActive = false;
            HasUnsavedChanges = false;
            StatusMessage = "💾 Configurações salvas e aplicadas com sucesso!";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelChanges()
    {
        ClearMessages();
        LoadDraftFromSettings(_savedSettings);
        if (IsPreviewActive)
        {
            _themeManager.ApplySettings(_savedSettings);
            SettingsSavedOrApplied?.Invoke(_savedSettings);
        }

        IsPreviewActive = false;
        HasUnsavedChanges = false;
        StatusMessage = "Alterações descartadas e configurações salvas restauradas.";
    }

    [RelayCommand]
    private async Task RestoreDefaultsAsync()
    {
        if (_currentUser is null) return;

        var confirmed = _dialogService.AskConfirmation(
            "Restaurar Padrão Visual",
            "Deseja restaurar o tema, cores e fontes para o padrão Claro?\n\nSuas anotações, tarefas, pastas, backups e foto de perfil NÃO serão apagados.");

        if (!confirmed) return;

        ClearMessages();
        IsBusy = true;
        try
        {
            var restored = await _settingsService.ResetToDefaultsAsync(_currentUser.Id, keepProfilePhoto: true);
            _savedSettings = restored.Clone();
            LoadDraftFromSettings(_savedSettings);
            _themeManager.ApplySettings(_savedSettings);
            SettingsSavedOrApplied?.Invoke(_savedSettings);
            IsPreviewActive = false;
            HasUnsavedChanges = false;
            StatusMessage = "↩️ Padrão visual restaurado com sucesso (seus dados permanecem intactos).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenDataFolder() => _dialogService.OpenFolderInExplorer(_paths.DataDirectory);

    [RelayCommand]
    private void OpenChangePassword() => RequestOpenChangePassword?.Invoke();

    [RelayCommand]
    private void OpenRegisterCpf() => RequestOpenRegisterCpf?.Invoke();

    [RelayCommand]
    private void OpenInfoTopic(string topic) => RequestOpenInfoTopic?.Invoke(topic);

    /// <summary>
    /// Chamado pela MainWindow ao tentar sair da tela de Configurações com alterações ou prévia pendente.
    /// Retorna <c>true</c> se o usuário pode prosseguir com a navegação (revertendo prévia se descartar).
    /// </summary>
    public bool ConfirmDiscardIfUnsaved()
    {
        if (!HasUnsavedChanges && !IsPreviewActive)
        {
            return true;
        }

        var discard = _dialogService.AskConfirmation(
            "Alterações Visuais Não Salvas",
            "Existem alterações ou pré-visualização visual que ainda não foram salvas.\n\nDeseja descartar essas alterações e sair das Configurações?");

        if (!discard)
        {
            return false;
        }

        CancelChanges();
        return true;
    }

    public AppSettings BuildDraftSettings() => new AppSettings
    {
        Id = _savedSettings.Id,
        UserId = _currentUser?.Id ?? _savedSettings.UserId,
        Tema = Tema,
        CorFundo = CorFundo,
        CorPainel = CorPainel,
        CorMenu = CorMenu,
        CorBotao = CorBotao,
        CorTexto = CorTexto,
        CorDestaque = CorDestaque,
        CorBorda = CorBorda,
        FonteGeral = FonteGeral,
        TamanhoFonte = TamanhoFonte,
        EstiloFonteGeral = EstiloFonteGeral,
        FonteAnotacao = FonteAnotacao,
        TamanhoFonteAnotacao = TamanhoFonteAnotacao,
        EstiloFonteAnotacao = EstiloFonteAnotacao,
        TamanhoFonteMenu = TamanhoFonteMenu,
        FotoPerfil = FotoPerfil,
        MenuRecolhido = _savedSettings.MenuRecolhido
    }.Sanitize();

    private void LoadDraftFromSettings(AppSettings s)
    {
        _loading = true;
        try
        {
            Tema = s.Tema;
            CorFundo = s.CorFundo;
            CorPainel = s.CorPainel;
            CorMenu = s.CorMenu;
            CorBotao = s.CorBotao;
            CorTexto = s.CorTexto;
            CorDestaque = s.CorDestaque;
            CorBorda = s.CorBorda;
            FonteGeral = s.FonteGeral;
            TamanhoFonte = s.TamanhoFonte;
            EstiloFonteGeral = s.EstiloFonteGeral;
            FonteAnotacao = s.FonteAnotacao;
            TamanhoFonteAnotacao = s.TamanhoFonteAnotacao;
            EstiloFonteAnotacao = s.EstiloFonteAnotacao;
            TamanhoFonteMenu = s.TamanhoFonteMenu;
            FotoPerfil = s.FotoPerfil;
        }
        finally
        {
            _loading = false;
        }

        SyncThemeCardSelection();
        RecomputeDerivedVisuals();
    }

    private void EnsureSystemFontsLoaded()
    {
        if (!_fontsLoaded)
        {
            _allInstalledFonts = _fontsProvider.GetInstalledFontFamilies();
            _fontsLoaded = true;
            ApplyFontSearchFilter();
        }
    }

    private void ApplyFontSearchFilter()
    {
        FilteredFonts.Clear();
        var q = (FontSearchFilter ?? string.Empty).Trim();
        var matches = string.IsNullOrEmpty(q)
            ? _allInstalledFonts
            : _allInstalledFonts.Where(f => f.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var font in matches)
        {
            FilteredFonts.Add(font);
        }

        // Garante que as fontes selecionadas no rascunho sempre apareçam no ComboBox mesmo filtradas
        if (!string.IsNullOrWhiteSpace(FonteGeral) && !FilteredFonts.Contains(FonteGeral, StringComparer.OrdinalIgnoreCase))
        {
            FilteredFonts.Insert(0, FonteGeral);
        }

        if (!string.IsNullOrWhiteSpace(FonteAnotacao) && !FilteredFonts.Contains(FonteAnotacao, StringComparer.OrdinalIgnoreCase))
        {
            FilteredFonts.Insert(0, FonteAnotacao);
        }
    }

    private void SyncThemeCardSelection()
    {
        foreach (var card in ThemeCards)
        {
            card.IsSelected = string.Equals(card.Key, Tema, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void RecomputeDerivedVisuals()
    {
        var fundo = WcagContrastCalculator.NormalizeHexColor(CorFundo, "#F8FAFC");
        var painel = WcagContrastCalculator.NormalizeHexColor(CorPainel, "#FFFFFF");
        var menu = WcagContrastCalculator.NormalizeHexColor(CorMenu, "#F1F5F9");
        var botao = WcagContrastCalculator.NormalizeHexColor(CorBotao, "#E2E8F0");
        var texto = WcagContrastCalculator.NormalizeHexColor(CorTexto, "#0F172A");
        var destaque = WcagContrastCalculator.NormalizeHexColor(CorDestaque, "#2563EB");

        PreviewPrimaryFg = WcagContrastCalculator.ContrastTextColor(destaque);
        PreviewButtonFg = WcagContrastCalculator.ContrastTextColor(botao);
        PreviewTextMuted = WcagContrastCalculator.BlendColors(texto, painel, 0.58);
        ContrastWarning = WcagContrastCalculator.EvaluatePaletteContrastWarning(fundo, painel, menu, texto);
    }

    private void OnCustomColorEdited()
    {
        if (_loading) return;

        // Ao customizar manualmente qualquer cor, muda o tema para 'personalizado' se diferir do preset atual
        if (!string.Equals(Tema, "personalizado", StringComparison.OrdinalIgnoreCase))
        {
            var preset = ThemePresets.GetPreset(Tema);
            var diverges =
                !string.Equals(CorFundo, preset.CorFundo, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(CorPainel, preset.CorPainel, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(CorMenu, preset.CorMenu, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(CorBotao, preset.CorBotao, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(CorTexto, preset.CorTexto, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(CorDestaque, preset.CorDestaque, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(CorBorda, preset.CorBorda, StringComparison.OrdinalIgnoreCase);

            if (diverges)
            {
                _loading = true;
                try
                {
                    Tema = "personalizado";
                }
                finally
                {
                    _loading = false;
                }

                SyncThemeCardSelection();
            }
        }

        RecomputeDerivedVisuals();
        UpdateDirtyFlag();
    }

    private void UpdateDirtyFlag()
    {
        if (_loading) return;
        HasUnsavedChanges = !BuildDraftSettings().VisualEquals(_savedSettings);
    }

    partial void OnFontSearchFilterChanged(string value)
    {
        if (_fontsLoaded) ApplyFontSearchFilter();
    }

    partial void OnTemaChanged(string value)
    {
        if (_loading) return;
        SelectThemePreset(value);
    }

    partial void OnCorFundoChanged(string value) => OnCustomColorEdited();
    partial void OnCorPainelChanged(string value) => OnCustomColorEdited();
    partial void OnCorMenuChanged(string value) => OnCustomColorEdited();
    partial void OnCorBotaoChanged(string value) => OnCustomColorEdited();
    partial void OnCorTextoChanged(string value) => OnCustomColorEdited();
    partial void OnCorDestaqueChanged(string value) => OnCustomColorEdited();
    partial void OnCorBordaChanged(string value) => OnCustomColorEdited();

    partial void OnFonteGeralChanged(string value) => UpdateDirtyFlag();
    partial void OnTamanhoFonteChanged(int value) => UpdateDirtyFlag();
    partial void OnEstiloFonteGeralChanged(string value) => UpdateDirtyFlag();
    partial void OnFonteAnotacaoChanged(string value) => UpdateDirtyFlag();
    partial void OnTamanhoFonteAnotacaoChanged(int value) => UpdateDirtyFlag();
    partial void OnEstiloFonteAnotacaoChanged(string value) => UpdateDirtyFlag();
    partial void OnTamanhoFonteMenuChanged(int value) => UpdateDirtyFlag();
    partial void OnFotoPerfilChanged(string value) => UpdateDirtyFlag();
}
