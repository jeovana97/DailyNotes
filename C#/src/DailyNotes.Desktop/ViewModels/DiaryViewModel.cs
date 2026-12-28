using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.Views.Dialogs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.ViewModels;

public sealed partial class DiaryViewModel : ViewModelBase
{
    private readonly IDiaryService _diaryService;
    private readonly IAuthenticationService _authService;
    private readonly IThemeManager _themeManager;
    private readonly IDialogService _dialogService;
    private readonly IAppPaths _paths;

    public IImageService ImageService { get; }
    public IRichClipboardService ClipboardService { get; }
    public ISpellCheckService SpellCheckService { get; }
    public ImageThumbnailCache ThumbnailCache { get; }

    private User? _currentUser;
    private DiaryEntry? _loadedEntry;
    private bool _changingSelectionProgrammatically;

    // Cache do rascunho atual em memória para sobreviver à troca de telas (ViewCache)
    private string _draftContent = string.Empty;
    private string _draftFormattingJson = string.Empty;

    public event Action<string, string>? DocumentReloadRequested;
    public event Action<string>? NavigationRequested;
    public event Action? ThemeDefaultsChanged;
    public Func<(string PlainText, string FormattingJson)>? CaptureEditorDocumentFunc { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedLongDate))]
    [NotifyPropertyChangedFor(nameof(SelectedDateTime))]
    private string _currentDateIso = DateFormatterBr.TodayIso();

    [ObservableProperty] private bool _autoSaveEnabled = true;
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private string _saveStatusLabel = "🟢 Pronto";
    [ObservableProperty] private string _spellStatusLabel = "🔤 Ortografia: iniciando...";
    [ObservableProperty] private string _metricsLabel = "0 palavras | 0 caracteres";
    [ObservableProperty] private string? _previousNoteDateIso;
    [ObservableProperty] private string? _nextNoteDateIso;
    [ObservableProperty] private bool _canSelectOtherUsers;
    [ObservableProperty] private LoginOptionDto? _selectedTargetUser;

    public ObservableCollection<LoginOptionDto> AvailableUsers { get; } = [];

    public string FormattedLongDate => DateFormatterBr.FormatDateLongBr(CurrentDateIso);

    public DateTime SelectedDateTime
    {
        get => DateFormatterBr.TryParseIsoDate(CurrentDateIso, out var d)
            ? d.ToDateTime(TimeOnly.MinValue)
            : DateTime.Today;
        set
        {
            var iso = value.ToString("yyyy-MM-dd");
            if (!string.Equals(iso, CurrentDateIso, StringComparison.Ordinal))
            {
                _ = SwitchToDateAsync(iso);
            }
        }
    }

    public bool HasPreviousNote => !string.IsNullOrEmpty(PreviousNoteDateIso);
    public bool HasNextNote => !string.IsNullOrEmpty(NextNoteDateIso);

    public string DefaultNoteFontFamily => _themeManager.CurrentSettings.FonteAnotacao;
    public int DefaultNoteFontSize => _themeManager.CurrentSettings.TamanhoFonteAnotacao;
    public string DefaultTextColorHex => _themeManager.CurrentSettings.CorTexto;
    public bool IsDarkTheme => string.Equals(_themeManager.CurrentSettings.AppearanceMode, "dark", StringComparison.OrdinalIgnoreCase);
    public string ImagesRootDirectory => _paths.ImagesDirectory;

    public DiaryViewModel(
        IDiaryService diaryService,
        IAuthenticationService authService,
        IThemeManager themeManager,
        IDialogService dialogService,
        IAppPaths paths,
        IImageService imageService,
        IRichClipboardService clipboardService,
        ISpellCheckService spellCheckService,
        ImageThumbnailCache thumbnailCache)
    {
        _diaryService = diaryService;
        _authService = authService;
        _themeManager = themeManager;
        _dialogService = dialogService;
        _paths = paths;
        ImageService = imageService;
        ClipboardService = clipboardService;
        SpellCheckService = spellCheckService;
        ThumbnailCache = thumbnailCache;

        _themeManager.SettingsApplied += _ => ThemeDefaultsChanged?.Invoke();
    }

    public async Task ActivateAsync(User currentUser, string? targetDateIso = null)
    {
        string? parsedDateIso = null;
        long? requestedUserId = null;

        if (!string.IsNullOrWhiteSpace(targetDateIso))
        {
            var parts = targetDateIso.Split('|', 2, StringSplitOptions.TrimEntries);
            parsedDateIso = parts[0];
            if (parts.Length == 2 && long.TryParse(parts[1], out var uid))
            {
                requestedUserId = uid;
            }
        }

        var userChanged = _currentUser is null || _currentUser.Id != currentUser.Id;
        _currentUser = currentUser;
        CanSelectOtherUsers = currentUser.CanViewOtherDiaries;

        if (userChanged)
        {
            await LoadAvailableUsersAsync();
            if (requestedUserId.HasValue && CanSelectOtherUsers)
            {
                SelectTargetUserSilently(requestedUserId.Value);
            }
            var initialDate = !string.IsNullOrWhiteSpace(parsedDateIso)
                ? parsedDateIso
                : DateFormatterBr.TodayIso();
            await LoadDateInternalAsync(initialDate);
            return;
        }

        var needsUserSwitch = requestedUserId.HasValue &&
                              CanSelectOtherUsers &&
                              requestedUserId.Value != EffectiveTargetUserId;
        var needsDateSwitch = !string.IsNullOrWhiteSpace(parsedDateIso) &&
                              !string.Equals(parsedDateIso, CurrentDateIso, StringComparison.Ordinal);

        if (needsUserSwitch || needsDateSwitch)
        {
            if (!await ConfirmResolveUnsavedChangesAsync(
                "Existem alterações não salvas no diário atual.\nDeseja salvá-las antes de abrir a anotação selecionada?"))
            {
                return;
            }

            if (needsUserSwitch && requestedUserId.HasValue)
            {
                SelectTargetUserSilently(requestedUserId.Value);
            }

            await LoadDateInternalAsync(!string.IsNullOrWhiteSpace(parsedDateIso) ? parsedDateIso : CurrentDateIso);
            return;
        }

        // Reabertura de tela em cache: aplica configurações atuais e restaura rascunho (inclusive não salvo!)
        ThemeDefaultsChanged?.Invoke();
        DocumentReloadRequested?.Invoke(_draftContent, _draftFormattingJson);
    }

    public async Task RefreshAfterExternalImportAsync()
    {
        if (_currentUser is null) return;
        await RefreshAdjacentDatesAsync();
        if (!HasUnsavedChanges)
        {
            await LoadDateInternalAsync(CurrentDateIso);
        }
    }

    private void SelectTargetUserSilently(long targetUserId)
    {
        var match = AvailableUsers.FirstOrDefault(u => u.Id == targetUserId);
        if (match is null) return;

        _changingSelectionProgrammatically = true;
        try
        {
            SelectedTargetUser = match;
        }
        finally
        {
            _changingSelectionProgrammatically = false;
        }
    }

    public (string PlainText, string FormattingJson) GetCurrentDraftForViewBind() =>
        (_draftContent, _draftFormattingJson);

    public void OnEditorContentModified(string plainText, string formattingJson)
    {
        _draftContent = plainText;
        _draftFormattingJson = formattingJson;
        HasUnsavedChanges = true;
        SaveStatusLabel = "⚪ Alterações não salvas *";
        UpdateMetrics(plainText, formattingJson);
    }

    public void UpdateMetrics(string plainText, string formattingJson)
    {
        var (words, chars, images) = _diaryService.ComputeMetrics(plainText, formattingJson);
        MetricsLabel = images > 0
            ? $"{words} palavras | {chars} caracteres | 🖼️ {images} imagem(ns)"
            : $"{words} palavras | {chars} caracteres";
    }

    partial void OnPreviousNoteDateIsoChanged(string? value) => OnPropertyChanged(nameof(HasPreviousNote));
    partial void OnNextNoteDateIsoChanged(string? value) => OnPropertyChanged(nameof(HasNextNote));

    partial void OnSelectedTargetUserChanged(LoginOptionDto? value)
    {
        if (_changingSelectionProgrammatically || value is null || _currentUser is null) return;
        _ = HandleTargetUserChangedAsync(value);
    }

    private async Task HandleTargetUserChangedAsync(LoginOptionDto newUser)
    {
        if (!await ConfirmResolveUnsavedChangesAsync("Existem alterações não salvas no diário atual.\nDeseja salvá-las antes de trocar de usuário?"))
        {
            // Reverte seleção do combo se o usuário cancelou
            _changingSelectionProgrammatically = true;
            try
            {
                var prevId = _loadedEntry?.UserId ?? _currentUser?.Id ?? 0;
                SelectedTargetUser = AvailableUsers.FirstOrDefault(u => u.Id == prevId) ?? AvailableUsers.FirstOrDefault();
            }
            finally
            {
                _changingSelectionProgrammatically = false;
            }
            return;
        }

        await LoadDateInternalAsync(CurrentDateIso);
    }

    private long EffectiveTargetUserId => SelectedTargetUser?.Id ?? _currentUser?.Id ?? 0;

    private async Task LoadAvailableUsersAsync()
    {
        _changingSelectionProgrammatically = true;
        try
        {
            AvailableUsers.Clear();
            if (_currentUser is null) return;

            if (_currentUser.CanViewOtherDiaries)
            {
                var options = await _authService.ListActiveLoginOptionsAsync();
                foreach (var opt in options)
                {
                    AvailableUsers.Add(opt);
                }
            }
            else
            {
                AvailableUsers.Add(new LoginOptionDto(_currentUser.Id, _currentUser.Username, _currentUser.FullName, _currentUser.Role));
            }

            SelectedTargetUser = AvailableUsers.FirstOrDefault(u => u.Id == _currentUser.Id) ?? AvailableUsers.FirstOrDefault();
        }
        finally
        {
            _changingSelectionProgrammatically = false;
        }
    }

    public async Task<bool> ConfirmResolveUnsavedChangesAsync(string promptMessage)
    {
        if (!HasUnsavedChanges) return true;

        var choice = _dialogService.AskUnsavedChanges(promptMessage);
        if (choice == UnsavedChangesChoice.Cancel)
        {
            return false;
        }

        if (choice == UnsavedChangesChoice.Save)
        {
            return await SaveAsync();
        }

        // Discard
        HasUnsavedChanges = false;
        return true;
    }

    [RelayCommand]
    public async Task<bool> SaveAsync()
    {
        if (_currentUser is null) return false;

        if (CaptureEditorDocumentFunc is not null)
        {
            var (plain, json) = CaptureEditorDocumentFunc();
            _draftContent = plain;
            _draftFormattingJson = json;
        }

        IsBusy = true;
        SaveStatusLabel = "⏳ Salvando...";
        try
        {
            var result = await _diaryService.SaveEntryAsync(
                _currentUser,
                EffectiveTargetUserId,
                CurrentDateIso,
                _draftContent,
                _draftFormattingJson);

            if (!result.Success || result.Value is null)
            {
                SaveStatusLabel = "🔴 Erro ao salvar";
                _dialogService.ShowError("Erro ao Salvar", result.Message);
                return false;
            }

            _loadedEntry = result.Value;
            HasUnsavedChanges = false;
            var timeStr = DateTime.Now.ToString("HH:mm:ss");
            SaveStatusLabel = $"🟢 Salvo às {timeStr}";
            UpdateMetrics(_draftContent, _draftFormattingJson);
            await RefreshAdjacentDatesAsync();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task PreviousDayAsync()
    {
        var current = DateFormatterBr.TryParseIsoDate(CurrentDateIso, out var d) ? d : DateOnly.FromDateTime(DateTime.Today);
        return SwitchToDateAsync(current.AddDays(-1).ToString("yyyy-MM-dd"));
    }

    [RelayCommand]
    private Task NextDayAsync()
    {
        var current = DateFormatterBr.TryParseIsoDate(CurrentDateIso, out var d) ? d : DateOnly.FromDateTime(DateTime.Today);
        return SwitchToDateAsync(current.AddDays(1).ToString("yyyy-MM-dd"));
    }

    [RelayCommand]
    private Task GoToTodayAsync() => SwitchToDateAsync(DateFormatterBr.TodayIso());

    [RelayCommand]
    private Task GoToPreviousNoteAsync()
    {
        if (string.IsNullOrEmpty(PreviousNoteDateIso)) return Task.CompletedTask;
        return SwitchToDateAsync(PreviousNoteDateIso);
    }

    [RelayCommand]
    private Task GoToNextNoteAsync()
    {
        if (string.IsNullOrEmpty(NextNoteDateIso)) return Task.CompletedTask;
        return SwitchToDateAsync(NextNoteDateIso);
    }

    public async Task SwitchToDateAsync(string targetDateIso)
    {
        if (string.Equals(targetDateIso, CurrentDateIso, StringComparison.Ordinal))
        {
            return;
        }

        if (!await ConfirmResolveUnsavedChangesAsync(
            $"Existem alterações não salvas no diário de {DateFormatterBr.FormatDateBr(CurrentDateIso)}.\nDeseja salvá-las antes de mudar de data?"))
        {
            OnPropertyChanged(nameof(SelectedDateTime));
            return;
        }

        await LoadDateInternalAsync(targetDateIso);
    }

    private async Task LoadDateInternalAsync(string dateIso)
    {
        if (_currentUser is null) return;

        IsBusy = true;
        try
        {
            CurrentDateIso = dateIso;
            var entry = await _diaryService.GetEntryByDateAsync(_currentUser, EffectiveTargetUserId, dateIso);
            _loadedEntry = entry;

            _draftContent = entry?.Content ?? string.Empty;
            _draftFormattingJson = entry?.FormattingJson ?? string.Empty;
            HasUnsavedChanges = false;

            SaveStatusLabel = entry is not null && !string.IsNullOrWhiteSpace(entry.UpdatedAt)
                ? $"🟢 Salvo ({DateFormatterBr.FormatTimestampBr(entry.UpdatedAt)})"
                : "📝 Nova anotação para esta data";

            UpdateMetrics(_draftContent, _draftFormattingJson);
            DocumentReloadRequested?.Invoke(_draftContent, _draftFormattingJson);
            await RefreshAdjacentDatesAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshAdjacentDatesAsync()
    {
        if (_currentUser is null) return;
        var (prev, next) = await _diaryService.GetAdjacentDatesAsync(_currentUser, EffectiveTargetUserId, CurrentDateIso);
        PreviousNoteDateIso = prev;
        NextNoteDateIso = next;
    }

    [RelayCommand]
    private async Task ExportTxtAsync()
    {
        if (CaptureEditorDocumentFunc is not null)
        {
            var (plain, json) = CaptureEditorDocumentFunc();
            _draftContent = plain;
            _draftFormattingJson = json;
        }

        var dateBr = DateFormatterBr.FormatDateBr(CurrentDateIso).Replace('/', ' ');
        var dest = _dialogService.PickSaveTxtFile($"{dateBr}.txt");
        if (string.IsNullOrWhiteSpace(dest)) return;

        var entry = new DiaryEntry
        {
            EntryDate = CurrentDateIso,
            Content = _draftContent,
            AuthorName = SelectedTargetUser?.FullName ?? _currentUser?.FullName,
            UpdatedAt = _loadedEntry?.UpdatedAt ?? DateFormatterBr.CurrentTimestamp()
        };

        var res = await _diaryService.ExportEntryToTxtAsync(entry, dest);
        if (res.Success) _dialogService.ShowInfo("Exportação Concluída", res.Message);
        else _dialogService.ShowError("Erro ao Exportar", res.Message);
    }

    [RelayCommand]
    private void PrintDiary()
    {
        if (CaptureEditorDocumentFunc is not null)
        {
            var (plain, _) = CaptureEditorDocumentFunc();
            _draftContent = plain;
        }

        var header = $"Anotações Inteligente — {FormattedLongDate}\r\n" +
                     new string('=', 52) + "\r\n\r\n" +
                     _draftContent.Replace("\n", "\r\n", StringComparison.Ordinal);

        _dialogService.PrintPlainText(CurrentDateIso, header);
    }

    [RelayCommand]
    private void NavigateToModule(string moduleKey) => NavigationRequested?.Invoke(moduleKey);
}
