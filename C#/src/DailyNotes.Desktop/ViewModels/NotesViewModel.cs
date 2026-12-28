using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.Views.Dialogs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.ViewModels;

public sealed partial class ExplorerTreeRow : ObservableObject
{
    public bool IsFolder { get; init; }
    public long Id { get; init; }
    public long? FolderId { get; init; }
    public long? ParentId { get; init; }
    public int Depth { get; init; }
    public bool HasChildren { get; init; }
    public bool IgnoreInSearch { get; set; }
    public int NoteCount { get; init; }
    public string FolderPathHint { get; init; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IconText))]
    private string _displayName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandArrow))]
    [NotifyPropertyChangedFor(nameof(IconText))]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isActiveFolder;

    [ObservableProperty]
    private bool _isDragging;

    [ObservableProperty]
    private bool _isDragTarget;

    [ObservableProperty]
    private bool _isRecentlyMoved;

    public Thickness IndentMargin => new(Depth * 16, 0, 0, 0);
    public string ExpandArrow => !IsFolder ? " " : (HasChildren ? (IsExpanded ? "▾" : "▸") : "·");
    public string IconText => IsFolder ? (IsExpanded ? "📂" : "📁") : "📄";
    public bool ShowFolderPathHint => !IsFolder && !string.IsNullOrEmpty(FolderPathHint);
}

public sealed partial class NotesViewModel : ViewModelBase
{
    private readonly INoteService _noteService;
    private readonly IDiaryService _diaryService;
    private readonly IThemeManager _themeManager;
    private readonly IDialogService _dialogService;
    private readonly IAppPaths _paths;

    public IImageService ImageService { get; }
    public IRichClipboardService ClipboardService { get; }
    public ISpellCheckService SpellCheckService { get; }
    public ImageThumbnailCache ThumbnailCache { get; }

    private User? _currentUser;
    private List<NoteFolder> _allFolders = [];
    private List<NoteSummaryDto> _allNoteSummaries = [];
    private Dictionary<long, string> _folderPathMap = [];
    private readonly HashSet<long> _expandedFolderIds = [];

    private long? _editingNoteId;
    private string _draftContent = string.Empty;
    private string _draftFormattingJson = string.Empty;
    private bool _syncingEditorFields;
    private bool _isSavingNote;

    // Estado de arrastar e soltar (Drag & Drop) de notas entre pastas
    private long? _draggingNoteId;
    private long? _draggingNoteSourceFolderId;
    private string _draggingNoteTitle = string.Empty;
    private long? _dragTargetFolderId;
    private long? _recentlyMovedNoteId;

    public event Action<string, string>? DocumentReloadRequested;
    public event Action<string>? NavigationRequested;
    public event Action<long>? NoteMovedVisualFeedbackRequested;
    public event Action? AutoSaveRequested;
    public event Action? AutoSaveCancelRequested;
    public event Action? ThemeDefaultsChanged;
    public Func<(string PlainText, string FormattingJson)>? CaptureEditorDocumentFunc { get; set; }

    [ObservableProperty] private string _searchTitleQuery = string.Empty;
    [ObservableProperty] private int _totalNotesCount;
    [ObservableProperty] private long? _activeFolderId;
    [ObservableProperty] private string _activeLocationLabel = "📍 Raiz (Sem pasta)";

    [ObservableProperty] private bool _isDraggingNote;
    [ObservableProperty] private bool _isRootDropTarget;
    [ObservableProperty] private string _dragPreviewBannerText = string.Empty;
    [ObservableProperty] private bool _isDragPreviewValid = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoveFeedback))]
    private string _moveFeedbackMessage = string.Empty;
    [ObservableProperty] private bool _isMoveFeedbackError;

    public bool HasMoveFeedback => !string.IsNullOrEmpty(MoveFeedbackMessage);
    public long? EditingNoteId => _editingNoteId;

    [ObservableProperty] private string _noteTitle = string.Empty;
    [ObservableProperty] private FolderOptionDto? _selectedEditorFolder;
    [ObservableProperty] private bool _autoSaveEnabled = true;
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private bool _hasSavedNoteLoaded;
    [ObservableProperty] private string _saveStatusLabel = "📝 Nova nota pronta";
    [ObservableProperty] private string _spellStatusLabel = "🔤 Ortografia: iniciando...";
    [ObservableProperty] private string _metricsLabel = "0 palavras | 0 caracteres";

    public ObservableCollection<ExplorerTreeRow> VisibleTreeRows { get; } = [];
    public ObservableCollection<FolderOptionDto> FolderOptions { get; } = [];

    public string DefaultNoteFontFamily => _themeManager.CurrentSettings.FonteAnotacao;
    public int DefaultNoteFontSize => _themeManager.CurrentSettings.TamanhoFonteAnotacao;
    public string DefaultTextColorHex => _themeManager.CurrentSettings.CorTexto;
    public bool IsDarkTheme => string.Equals(_themeManager.CurrentSettings.AppearanceMode, "dark", StringComparison.OrdinalIgnoreCase);
    public string ImagesRootDirectory => _paths.ImagesDirectory;

    public NotesViewModel(
        INoteService noteService,
        IDiaryService diaryService,
        IThemeManager themeManager,
        IDialogService dialogService,
        IAppPaths paths,
        IImageService imageService,
        IRichClipboardService clipboardService,
        ISpellCheckService spellCheckService,
        ImageThumbnailCache thumbnailCache)
    {
        _noteService = noteService;
        _diaryService = diaryService;
        _themeManager = themeManager;
        _dialogService = dialogService;
        _paths = paths;
        ImageService = imageService;
        ClipboardService = clipboardService;
        SpellCheckService = spellCheckService;
        ThumbnailCache = thumbnailCache;

        _themeManager.SettingsApplied += _ => ThemeDefaultsChanged?.Invoke();
    }

    public async Task ActivateAsync(User currentUser, long? openNoteId = null, long? focusFolderId = null)
    {
        var userChanged = _currentUser is null || _currentUser.Id != currentUser.Id;
        _currentUser = currentUser;

        if (userChanged)
        {
            _expandedFolderIds.Clear();
            _editingNoteId = null;
            _draftContent = string.Empty;
            _draftFormattingJson = string.Empty;
            HasUnsavedChanges = false;
            await ReloadExplorerDataAsync();

            if (openNoteId.HasValue)
            {
                await OpenNoteByIdAsync(openNoteId.Value);
            }
            else if (focusFolderId.HasValue)
            {
                ExpandAncestorsOf(focusFolderId.Value);
                PrepareNewNoteState(focusFolderId.Value);
            }
            else
            {
                PrepareNewNoteState(ActiveFolderId);
            }
            return;
        }

        if (openNoteId.HasValue && openNoteId.Value != _editingNoteId)
        {
            await ReloadExplorerDataAsync();
            await OpenNoteByIdAsync(openNoteId.Value);
            return;
        }

        // Sempre sincroniza pastas/notas com o banco (reflete importações ou edições externas imediatamente),
        // preservando integralmente o rascunho atual (inclusive alterações não salvas!).
        await ReloadExplorerDataAsync();

        if (focusFolderId.HasValue)
        {
            ExpandAncestorsOf(focusFolderId.Value);
            ActiveFolderId = focusFolderId.Value;
            if (!_editingNoteId.HasValue && !HasUnsavedChanges)
            {
                SyncSelectedEditorFolder(focusFolderId.Value);
            }
            UpdateActiveLocationLabel();
            RebuildVisibleTreeInMemory();
        }

        ThemeDefaultsChanged?.Invoke();
        DocumentReloadRequested?.Invoke(_draftContent, _draftFormattingJson);
    }

    /// <summary>
    /// Atualiza imediatamente a árvore de pastas e a listagem de notas após importação realizada
    /// no módulo Importar Notas, expandindo a pasta de destino sem perder rascunhos abertos.
    /// </summary>
    public async Task RefreshAfterExternalImportAsync(long? targetFolderId)
    {
        if (_currentUser is null) return;

        await ReloadExplorerDataAsync();

        if (targetFolderId.HasValue)
        {
            ExpandAncestorsOf(targetFolderId.Value);
            if (!_editingNoteId.HasValue && !HasUnsavedChanges)
            {
                ActiveFolderId = targetFolderId.Value;
                SyncSelectedEditorFolder(targetFolderId.Value);
            }
            UpdateActiveLocationLabel();
            RebuildVisibleTreeInMemory();
        }
    }

    public (string PlainText, string FormattingJson) GetCurrentDraftForViewBind() =>
        (_draftContent, _draftFormattingJson);

    public async Task ReloadExplorerDataAsync(long? preferredEditorFolderId = null, bool usePreferredEditorFolder = false)
    {
        if (_currentUser is null) return;

        var previousSelectedFolder = SelectedEditorFolder;
        var hasExplicitPreviousSelection = previousSelectedFolder is not null;

        var foldersTask = _noteService.ListFoldersAsync(_currentUser.Id);
        var notesTask = _noteService.ListNoteSummariesAsync(_currentUser.Id);
        var optionsTask = _noteService.GetFolderTreeOptionsAsync(_currentUser.Id);

        await Task.WhenAll(foldersTask, notesTask, optionsTask);

        _allFolders = foldersTask.Result.ToList();
        _allNoteSummaries = notesTask.Result.ToList();
        _folderPathMap = NoteService.BuildFolderPathMap(_allFolders);
        TotalNotesCount = _allNoteSummaries.Count;

        var targetFolderId = usePreferredEditorFolder
            ? preferredEditorFolderId
            : (hasExplicitPreviousSelection ? previousSelectedFolder!.FolderId : ActiveFolderId);

        _syncingEditorFields = true;
        try
        {
            FolderOptions.Clear();
            foreach (var opt in optionsTask.Result)
            {
                FolderOptions.Add(opt);
            }

            SelectedEditorFolder = FolderOptions.FirstOrDefault(o => o.FolderId == targetFolderId) ?? FolderOptions.FirstOrDefault();
        }
        finally
        {
            _syncingEditorFields = false;
        }

        UpdateActiveLocationLabel();
        RebuildVisibleTreeInMemory();
    }

    public void ApplyTitleSearchFilter() => RebuildVisibleTreeInMemory();

    /// <summary>
    /// Reconstrói a lista plana virtualizada 100% em memória (&lt; 0,5 ms, zero queries SQLite!).
    /// </summary>
    private void RebuildVisibleTreeInMemory()
    {
        VisibleTreeRows.Clear();

        var normQuery = TextNormalizer.NormalizeText(SearchTitleQuery);
        if (!string.IsNullOrEmpty(normQuery))
        {
            // Modo busca exclusiva por título da nota
            var matches = _allNoteSummaries
                .Where(n => TextNormalizer.NormalizeText(n.Title).Contains(normQuery, StringComparison.Ordinal))
                .OrderBy(n => n.Title, StringComparer.OrdinalIgnoreCase);

            foreach (var note in matches)
            {
                var pathHint = note.FolderId.HasValue
                    ? _folderPathMap.GetValueOrDefault(note.FolderId.Value, "Pasta")
                    : "Raiz";

                VisibleTreeRows.Add(new ExplorerTreeRow
                {
                    IsFolder = false,
                    Id = note.Id,
                    FolderId = note.FolderId,
                    Depth = 0,
                    DisplayName = note.Title,
                    FolderPathHint = pathHint,
                    IsSelected = _editingNoteId == note.Id,
                    IsDragging = _draggingNoteId == note.Id,
                    IsRecentlyMoved = _recentlyMovedNoteId == note.Id
                });
            }

            return;
        }

        var foldersByParent = _allFolders
            .GroupBy(f => f.ParentId ?? -1)
            .ToDictionary(g => g.Key, g => g.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList());

        var notesByFolder = _allNoteSummaries
            .GroupBy(n => n.FolderId ?? -1)
            .ToDictionary(g => g.Key, g => g.OrderBy(n => n.Title, StringComparer.OrdinalIgnoreCase).ToList());

        void AddLevel(long parentKey, int depth)
        {
            if (foldersByParent.TryGetValue(parentKey, out var childFolders))
            {
                foreach (var folder in childFolders)
                {
                    var hasSubFolders = foldersByParent.ContainsKey(folder.Id);
                    var folderNotes = notesByFolder.GetValueOrDefault(folder.Id);
                    var noteCount = folderNotes?.Count ?? 0;
                    var hasChildren = hasSubFolders || noteCount > 0;
                    var isExpanded = _expandedFolderIds.Contains(folder.Id);

                    VisibleTreeRows.Add(new ExplorerTreeRow
                    {
                        IsFolder = true,
                        Id = folder.Id,
                        FolderId = folder.Id,
                        ParentId = folder.ParentId,
                        Depth = depth,
                        DisplayName = folder.Name,
                        IgnoreInSearch = folder.IgnoreInSearch,
                        HasChildren = hasChildren,
                        IsExpanded = isExpanded,
                        NoteCount = noteCount,
                        IsSelected = ActiveFolderId == folder.Id && !_editingNoteId.HasValue,
                        IsActiveFolder = ActiveFolderId == folder.Id && _editingNoteId.HasValue,
                        IsDragTarget = IsDraggingNote && _dragTargetFolderId == folder.Id
                    });

                    if (isExpanded)
                    {
                        AddLevel(folder.Id, depth + 1);
                    }
                }
            }

            if (notesByFolder.TryGetValue(parentKey, out var childNotes))
            {
                foreach (var note in childNotes)
                {
                    VisibleTreeRows.Add(new ExplorerTreeRow
                    {
                        IsFolder = false,
                        Id = note.Id,
                        FolderId = note.FolderId,
                        Depth = depth,
                        DisplayName = note.Title,
                        IsSelected = _editingNoteId == note.Id,
                        IsDragging = _draggingNoteId == note.Id,
                        IsRecentlyMoved = _recentlyMovedNoteId == note.Id
                    });
                }
            }
        }

        AddLevel(-1, 0);
    }

    public void OnEditorContentModified(string plainText, string formattingJson)
    {
        _draftContent = plainText;
        _draftFormattingJson = formattingJson;
        if (!_syncingEditorFields)
        {
            HasUnsavedChanges = true;
            SaveStatusLabel = "⚪ Alterações não salvas *";
        }
        UpdateMetrics(plainText, formattingJson);
    }

    private void UpdateMetrics(string plainText, string formattingJson)
    {
        var (words, chars, images) = _diaryService.ComputeMetrics(plainText, formattingJson);
        MetricsLabel = images > 0
            ? $"{words} palavras | {chars} caracteres | 🖼️ {images} imagem(ns)"
            : $"{words} palavras | {chars} caracteres";
    }

    partial void OnNoteTitleChanged(string value)
    {
        if (_syncingEditorFields) return;
        HasUnsavedChanges = true;
        SaveStatusLabel = "⚪ Alterações não salvas *";
        ScheduleOrCancelAutoSave();
    }

    partial void OnAutoSaveEnabledChanged(bool value)
    {
        if (value)
        {
            ScheduleOrCancelAutoSave();
        }
        else
        {
            AutoSaveCancelRequested?.Invoke();
        }
    }

    private void ScheduleOrCancelAutoSave()
    {
        if (AutoSaveEnabled && HasUnsavedChanges && !string.IsNullOrWhiteSpace(NoteTitle))
        {
            AutoSaveRequested?.Invoke();
        }
        else
        {
            AutoSaveCancelRequested?.Invoke();
        }
    }

    partial void OnSelectedEditorFolderChanged(FolderOptionDto? value)
    {
        if (_syncingEditorFields || value is null || _currentUser is null) return;

        // Se a nota já está salva no banco, move imediatamente de forma cirúrgica (MoveNoteAsync)!
        if (_editingNoteId.HasValue && _editingNoteId.Value > 0)
        {
            _ = MoveCurrentNoteViaComboAsync(value.FolderId);
        }
        else
        {
            ActiveFolderId = value.FolderId;
            ExpandAncestorsOf(value.FolderId);
            UpdateActiveLocationLabel();
            RebuildVisibleTreeInMemory();
        }
    }

    private void SyncSelectedEditorFolder(long? folderId)
    {
        _syncingEditorFields = true;
        try
        {
            SelectedEditorFolder = FolderOptions.FirstOrDefault(o => o.FolderId == folderId)
                ?? FolderOptions.FirstOrDefault();
        }
        finally
        {
            _syncingEditorFields = false;
        }
    }

    private async Task MoveCurrentNoteViaComboAsync(long? targetFolderId)
    {
        if (_currentUser is null || !_editingNoteId.HasValue) return;
        var currentSummary = _allNoteSummaries.FirstOrDefault(n => n.Id == _editingNoteId.Value);
        var previousFolderId = currentSummary?.FolderId;

        var res = await ExecuteMoveNoteCoreAsync(_editingNoteId.Value, NoteTitle, targetFolderId, showDialogOnError: true);
        if (!res.Success)
        {
            // Mantém o seletor sincronizado com a pasta original em caso de erro
            _syncingEditorFields = true;
            try
            {
                SelectedEditorFolder = FolderOptions.FirstOrDefault(o => o.FolderId == previousFolderId) ?? FolderOptions.FirstOrDefault();
            }
            finally
            {
                _syncingEditorFields = false;
            }
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchTitleQuery = string.Empty;

    [RelayCommand]
    private void SelectRootFolder()
    {
        ActiveFolderId = null;
        if (!_editingNoteId.HasValue)
        {
            SyncSelectedEditorFolder(null);
        }
        UpdateActiveLocationLabel();
        RebuildVisibleTreeInMemory();
    }

    [RelayCommand]
    public async Task ActivateTreeRowAsync(ExplorerTreeRow? row)
    {
        if (row is null) return;

        if (row.IsFolder)
        {
            ActiveFolderId = row.Id;
            if (!_editingNoteId.HasValue)
            {
                SyncSelectedEditorFolder(row.Id);
            }
            UpdateActiveLocationLabel();
            if (!_expandedFolderIds.Add(row.Id))
            {
                _expandedFolderIds.Remove(row.Id);
            }
            RebuildVisibleTreeInMemory();
            return;
        }

        if (_editingNoteId == row.Id) return;

        if (!await ConfirmResolveUnsavedChangesAsync("Existem alterações não salvas na nota atual.\nDeseja salvá-las antes de abrir outra nota?"))
        {
            return;
        }

        await OpenNoteByIdAsync(row.Id);
    }

    public async Task OpenNoteByIdAsync(long noteId)
    {
        if (_currentUser is null) return;

        IsBusy = true;
        try
        {
            var note = await _noteService.GetNoteAsync(_currentUser.Id, noteId);
            if (note is null)
            {
                _dialogService.ShowError("Nota não encontrada", "Não foi possível carregar a nota selecionada.");
                return;
            }

            _editingNoteId = note.Id;
            ActiveFolderId = note.FolderId;
            ExpandAncestorsOf(note.FolderId);

            _syncingEditorFields = true;
            try
            {
                NoteTitle = note.Title;
                SelectedEditorFolder = FolderOptions.FirstOrDefault(o => o.FolderId == note.FolderId) ?? FolderOptions.FirstOrDefault();
                _draftContent = note.Content;
                _draftFormattingJson = note.FormattingJson;
                HasUnsavedChanges = false;
                HasSavedNoteLoaded = true;
            }
            finally
            {
                _syncingEditorFields = false;
            }

            SaveStatusLabel = $"🟢 Salvo ({DateFormatterBr.FormatTimestampBr(note.UpdatedAt)})";
            UpdateActiveLocationLabel();
            UpdateMetrics(_draftContent, _draftFormattingJson);
            RebuildVisibleTreeInMemory();
            DocumentReloadRequested?.Invoke(_draftContent, _draftFormattingJson);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public Task NewNoteAsync() => NewNoteInFolderAsync(ActiveFolderId);

    public async Task NewNoteInFolderAsync(long? targetFolderId)
    {
        if (!await ConfirmResolveUnsavedChangesAsync("Existem alterações não salvas na nota atual.\nDeseja salvá-las antes de criar uma nova nota?"))
        {
            return;
        }

        PrepareNewNoteState(targetFolderId);
    }

    private void PrepareNewNoteState(long? folderId)
    {
        _editingNoteId = null;
        ActiveFolderId = folderId;
        ExpandAncestorsOf(folderId);

        _syncingEditorFields = true;
        try
        {
            NoteTitle = string.Empty;
            SelectedEditorFolder = FolderOptions.FirstOrDefault(o => o.FolderId == folderId) ?? FolderOptions.FirstOrDefault();
            _draftContent = string.Empty;
            _draftFormattingJson = string.Empty;
            HasUnsavedChanges = false;
            HasSavedNoteLoaded = false;
        }
        finally
        {
            _syncingEditorFields = false;
        }

        AutoSaveCancelRequested?.Invoke();
        SaveStatusLabel = "📝 Nova nota (digite o nome para salvar)";
        UpdateActiveLocationLabel();
        UpdateMetrics(string.Empty, string.Empty);
        RebuildVisibleTreeInMemory();
        DocumentReloadRequested?.Invoke(string.Empty, string.Empty);
    }

    [RelayCommand]
    public Task<bool> SaveNoteAsync() => SaveNoteAsync(silent: false);

    public async Task<bool> SaveNoteAsync(bool silent)
    {
        if (_currentUser is null || _isSavingNote) return false;

        if (CaptureEditorDocumentFunc is not null)
        {
            var (plain, json) = CaptureEditorDocumentFunc();
            _draftContent = plain;
            _draftFormattingJson = json;
        }

        var cleanTitle = (NoteTitle ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanTitle))
        {
            if (!silent)
            {
                _dialogService.ShowError("Título Obrigatório", "Informe um nome/título para salvar a nota.");
            }
            return false;
        }

        _isSavingNote = true;
        IsBusy = true;
        SaveStatusLabel = "⏳ Salvando...";
        try
        {
            var isNew = !_editingNoteId.HasValue || _editingNoteId.Value <= 0;
            var folderId = isNew
                ? (SelectedEditorFolder is not null ? SelectedEditorFolder.FolderId : ActiveFolderId)
                : SelectedEditorFolder?.FolderId;

            var res = await _noteService.SaveNoteAsync(
                _currentUser.Id,
                _editingNoteId,
                folderId,
                cleanTitle,
                _draftContent,
                _draftFormattingJson);

            if (!res.Success || res.Value is null)
            {
                SaveStatusLabel = "🔴 Erro ao salvar";
                if (!silent) _dialogService.ShowError("Erro ao Salvar", res.Message);
                return false;
            }

            _editingNoteId = res.Value.Id;
            if (isNew)
            {
                ActiveFolderId = res.Value.FolderId;
            }
            HasSavedNoteLoaded = true;
            HasUnsavedChanges = false;
            AutoSaveCancelRequested?.Invoke();
            SaveStatusLabel = $"🟢 Salvo às {DateTime.Now:HH:mm:ss}";
            UpdateMetrics(_draftContent, _draftFormattingJson);

            if (isNew)
            {
                ExpandAncestorsOf(res.Value.FolderId);
                await ReloadExplorerDataAsync(preferredEditorFolderId: res.Value.FolderId, usePreferredEditorFolder: true);
            }
            else
            {
                // Otimização crítica: no salvamento/autosave de nota existente, atualiza título IN-PLACE sem reconstruir a árvore!
                var summaryIdx = _allNoteSummaries.FindIndex(n => n.Id == res.Value.Id);
                if (summaryIdx >= 0)
                {
                    var old = _allNoteSummaries[summaryIdx];
                    _allNoteSummaries[summaryIdx] = old with { Title = res.Value.Title, UpdatedAt = res.Value.UpdatedAt };
                }

                var visibleRow = VisibleTreeRows.FirstOrDefault(r => !r.IsFolder && r.Id == res.Value.Id);
                if (visibleRow is not null)
                {
                    visibleRow.DisplayName = res.Value.Title;
                }
            }

            return true;
        }
        finally
        {
            _isSavingNote = false;
            IsBusy = false;
        }
    }

    // =========================================================================
    // Ações de Pastas e Notas (Criar, Renomear/Mover, Ignorar na Pesquisa, Excluir)
    // =========================================================================

    [RelayCommand]
    public Task CreateFolderAsync() => CreateFolderInParentAsync(ActiveFolderId);

    public async Task CreateFolderInParentAsync(long? parentId)
    {
        if (_currentUser is null) return;
        var created = _dialogService.ShowFolderDialog(_currentUser.Id, parentId);
        if (created is not null)
        {
            ExpandAncestorsOf(created.Id);
            ActiveFolderId = created.Id;
            if (!_editingNoteId.HasValue)
            {
                await ReloadExplorerDataAsync(preferredEditorFolderId: created.Id, usePreferredEditorFolder: true);
            }
            else
            {
                await ReloadExplorerDataAsync();
            }
        }
    }

    [RelayCommand]
    private async Task EditFolderAsync(ExplorerTreeRow? row)
    {
        if (_currentUser is null || row is null || !row.IsFolder) return;
        var folder = _allFolders.FirstOrDefault(f => f.Id == row.Id);
        if (folder is null) return;

        var saved = _dialogService.ShowFolderDialog(_currentUser.Id, folder.ParentId, folder);
        if (saved is not null)
        {
            ExpandAncestorsOf(saved.Id);
            await ReloadExplorerDataAsync();
        }
    }

    [RelayCommand]
    private async Task ToggleFolderIgnoreInSearchAsync(ExplorerTreeRow? row)
    {
        if (_currentUser is null || row is null || !row.IsFolder) return;
        var folder = _allFolders.FirstOrDefault(f => f.Id == row.Id);
        if (folder is null) return;

        var targetState = !folder.IgnoreInSearch;
        var descendants = NoteService.CollectDescendantIds(_allFolders, folder.Id);
        var includeSubfolders = false;

        if (descendants.Count > 0)
        {
            var scopeChoice = _dialogService.AskIgnoreSearchScope(folder.Name, descendants.Count, targetState);
            if (scopeChoice == IgnoreSearchScopeChoice.Cancel) return;
            includeSubfolders = scopeChoice == IgnoreSearchScopeChoice.IncludeSubfolders;
        }

        var res = await _noteService.SetFolderIgnoreInSearchAsync(_currentUser.Id, folder.Id, targetState, includeSubfolders);
        if (res.Success)
        {
            await ReloadExplorerDataAsync();
            SaveStatusLabel = targetState ? $"🚫 {res.Message}" : $"✅ {res.Message}";
        }
        else
        {
            _dialogService.ShowError("Erro", res.Message);
        }
    }

    [RelayCommand]
    private async Task DeleteFolderAsync(ExplorerTreeRow? row)
    {
        if (_currentUser is null || row is null || !row.IsFolder) return;
        var folder = _allFolders.FirstOrDefault(f => f.Id == row.Id);
        if (folder is null) return;

        var confirmed = _dialogService.AskConfirmation(
            "Excluir Pasta",
            $"Deseja realmente excluir a pasta \"{folder.Name}\"?\n\nTodas as subpastas e notas dentro dela serão excluídas permanentemente.");
        if (!confirmed) return;

        var deletedIds = new HashSet<long>(NoteService.CollectDescendantIds(_allFolders, folder.Id)) { folder.Id };
        var res = await _noteService.DeleteFolderAsync(_currentUser.Id, folder.Id);
        if (!res.Success)
        {
            _dialogService.ShowError("Erro ao Excluir", res.Message);
            return;
        }

        if (ActiveFolderId.HasValue && deletedIds.Contains(ActiveFolderId.Value))
        {
            ActiveFolderId = folder.ParentId;
        }

        await ReloadExplorerDataAsync();

        // Se a nota aberta foi removida na cascata, limpa editor
        if (_editingNoteId.HasValue && !_allNoteSummaries.Any(n => n.Id == _editingNoteId.Value))
        {
            PrepareNewNoteState(ActiveFolderId);
        }
    }

    [RelayCommand]
    private async Task MoveCurrentNoteAsync()
    {
        if (_currentUser is null || !_editingNoteId.HasValue) return;
        await MoveNoteByIdAsync(_editingNoteId.Value, NoteTitle, SelectedEditorFolder?.FolderId);
    }

    [RelayCommand]
    private async Task MoveNoteRowAsync(ExplorerTreeRow? row)
    {
        if (_currentUser is null || row is null || row.IsFolder) return;
        await MoveNoteByIdAsync(row.Id, row.DisplayName, row.FolderId);
    }

    private async Task MoveNoteByIdAsync(long noteId, string title, long? currentFolderId)
    {
        if (_currentUser is null) return;
        var (confirmed, destFolderId) = _dialogService.ShowMoveNoteDialog(_currentUser.Id, title, currentFolderId);
        if (!confirmed) return;

        await ExecuteMoveNoteCoreAsync(noteId, title, destFolderId, showDialogOnError: true);
    }

    // =========================================================================
    // Arrastar e Soltar (Drag & Drop) de Notas entre Pastas
    // =========================================================================

    public bool CanDropNoteOnTarget(long noteId, long? sourceFolderId, long? targetFolderId)
    {
        if (_currentUser is null || noteId <= 0) return false;
        if (sourceFolderId == targetFolderId) return false;
        if (targetFolderId.HasValue && !_allFolders.Any(f => f.Id == targetFolderId.Value)) return false;
        return true;
    }

    public void BeginNoteDrag(ExplorerTreeRow noteRow)
    {
        if (noteRow.IsFolder) return;

        ClearMoveFeedback();
        _draggingNoteId = noteRow.Id;
        _draggingNoteSourceFolderId = noteRow.FolderId;
        _draggingNoteTitle = noteRow.DisplayName;
        _dragTargetFolderId = null;
        IsRootDropTarget = false;
        IsDraggingNote = true;
        IsDragPreviewValid = true;
        DragPreviewBannerText = $"✋ Arrastando \"{noteRow.DisplayName}\" — solte em uma pasta ou em 🏠 Raiz";

        foreach (var row in VisibleTreeRows)
        {
            row.IsDragging = !row.IsFolder && row.Id == noteRow.Id;
            row.IsDragTarget = false;
        }
    }

    public void UpdateDragTarget(long? targetFolderId, bool isOverAnyDropZone)
    {
        if (!IsDraggingNote || !_draggingNoteId.HasValue) return;

        if (!isOverAnyDropZone)
        {
            _dragTargetFolderId = null;
            IsRootDropTarget = false;
            IsDragPreviewValid = true;
            DragPreviewBannerText = $"✋ Arrastando \"{_draggingNoteTitle}\" — solte em uma pasta ou em 🏠 Raiz";
            ApplyDragTargetHighlights(null);
            return;
        }

        if (!CanDropNoteOnTarget(_draggingNoteId.Value, _draggingNoteSourceFolderId, targetFolderId))
        {
            _dragTargetFolderId = null;
            IsRootDropTarget = false;
            IsDragPreviewValid = false;
            DragPreviewBannerText = targetFolderId.HasValue
                ? $"ℹ️ \"{_draggingNoteTitle}\" já está nesta pasta"
                : $"ℹ️ \"{_draggingNoteTitle}\" já está na Raiz";
            ApplyDragTargetHighlights(null);
            return;
        }

        _dragTargetFolderId = targetFolderId;
        IsRootDropTarget = !targetFolderId.HasValue;
        IsDragPreviewValid = true;
        var destPath = FormatDestinationLabel(targetFolderId);
        DragPreviewBannerText = $"📥 Soltar \"{_draggingNoteTitle}\" em: {destPath}";
        ApplyDragTargetHighlights(targetFolderId);
    }

    public bool ExpandFolderForDrag(long folderId)
    {
        if (!IsDraggingNote) return false;
        if (!_allFolders.Any(f => f.Id == folderId)) return false;
        if (!_expandedFolderIds.Add(folderId)) return false;

        RebuildVisibleTreeInMemory();
        return true;
    }

    public void EndNoteDrag()
    {
        _draggingNoteId = null;
        _draggingNoteSourceFolderId = null;
        _draggingNoteTitle = string.Empty;
        _dragTargetFolderId = null;
        IsDraggingNote = false;
        IsRootDropTarget = false;
        IsDragPreviewValid = true;
        DragPreviewBannerText = string.Empty;

        foreach (var row in VisibleTreeRows)
        {
            row.IsDragging = false;
            row.IsDragTarget = false;
        }
    }

    public Task<OperationResult> MoveNoteByDragDropAsync(long noteId, long? targetFolderId)
    {
        var summary = _allNoteSummaries.FirstOrDefault(n => n.Id == noteId);
        var title = summary?.Title ?? (_editingNoteId == noteId ? NoteTitle : "Nota");
        return ExecuteMoveNoteCoreAsync(noteId, title, targetFolderId, showDialogOnError: false);
    }

    [RelayCommand]
    public void ClearMoveFeedback()
    {
        MoveFeedbackMessage = string.Empty;
        IsMoveFeedbackError = false;
        _recentlyMovedNoteId = null;
        foreach (var row in VisibleTreeRows)
        {
            row.IsRecentlyMoved = false;
        }
    }

    private async Task<OperationResult> ExecuteMoveNoteCoreAsync(
        long noteId,
        string fallbackTitle,
        long? targetFolderId,
        bool showDialogOnError)
    {
        if (_currentUser is null)
        {
            return OperationResult.Fail("Usuário não autenticado.");
        }

        var existingSummary = _allNoteSummaries.FirstOrDefault(n => n.Id == noteId);
        if (existingSummary is not null && existingSummary.FolderId == targetFolderId)
        {
            return OperationResult.Ok("A nota já está nesta pasta.");
        }

        var displayTitle = !string.IsNullOrWhiteSpace(existingSummary?.Title)
            ? existingSummary!.Title
            : (!string.IsNullOrWhiteSpace(fallbackTitle) ? fallbackTitle : "Nota");

        OperationResult res;
        try
        {
            res = await _noteService.MoveNoteAsync(_currentUser.Id, noteId, targetFolderId);
        }
        catch (Exception ex)
        {
            res = OperationResult.Fail($"Erro inesperado ao mover a nota: {ex.Message}");
        }

        if (!res.Success)
        {
            IsMoveFeedbackError = true;
            MoveFeedbackMessage = $"⚠️ {res.Message}";
            if (!HasUnsavedChanges)
            {
                SaveStatusLabel = "🔴 Falha ao mover nota (mantida na pasta original)";
            }

            if (showDialogOnError)
            {
                _dialogService.ShowError("Erro ao Mover", res.Message);
            }

            return res;
        }

        ExpandAncestorsOf(targetFolderId);
        _recentlyMovedNoteId = noteId;
        await ReloadExplorerDataAsync();

        var destLabel = FormatDestinationLabel(targetFolderId);
        if (_editingNoteId == noteId)
        {
            _syncingEditorFields = true;
            try
            {
                SelectedEditorFolder = FolderOptions.FirstOrDefault(o => o.FolderId == targetFolderId) ?? FolderOptions.FirstOrDefault();
            }
            finally
            {
                _syncingEditorFields = false;
            }
            ActiveFolderId = targetFolderId;
            UpdateActiveLocationLabel();
        }

        IsMoveFeedbackError = false;
        MoveFeedbackMessage = $"✅ \"{displayTitle}\" movida para {destLabel}";
        SaveStatusLabel = HasUnsavedChanges
            ? $"⚪ Alterações não salvas * (movida para {destLabel})"
            : $"📂 \"{displayTitle}\" movida para {destLabel}";

        NoteMovedVisualFeedbackRequested?.Invoke(noteId);
        return OperationResult.Ok(MoveFeedbackMessage);
    }

    private void ApplyDragTargetHighlights(long? targetFolderId)
    {
        foreach (var row in VisibleTreeRows)
        {
            row.IsDragTarget = row.IsFolder && targetFolderId.HasValue && row.Id == targetFolderId.Value;
        }
    }

    private string FormatDestinationLabel(long? folderId) =>
        folderId.HasValue
            ? _folderPathMap.GetValueOrDefault(folderId.Value, "Pasta")
            : "Raiz (Sem pasta)";

    [RelayCommand]
    private async Task DeleteCurrentNoteAsync()
    {
        if (_currentUser is null || !_editingNoteId.HasValue) return;
        await DeleteNoteByIdAsync(_editingNoteId.Value, NoteTitle);
    }

    [RelayCommand]
    private async Task DeleteNoteRowAsync(ExplorerTreeRow? row)
    {
        if (_currentUser is null || row is null || row.IsFolder) return;
        await DeleteNoteByIdAsync(row.Id, row.DisplayName);
    }

    private async Task DeleteNoteByIdAsync(long noteId, string title)
    {
        if (_currentUser is null) return;
        var confirmed = _dialogService.AskConfirmation("Excluir Nota", $"Deseja realmente excluir a nota \"{title}\"?");
        if (!confirmed) return;

        var res = await _noteService.DeleteNoteAsync(_currentUser.Id, noteId);
        if (!res.Success)
        {
            _dialogService.ShowError("Erro ao Excluir", res.Message);
            return;
        }

        await ReloadExplorerDataAsync();
        if (_editingNoteId == noteId)
        {
            PrepareNewNoteState(ActiveFolderId);
        }
    }

    [RelayCommand]
    private async Task ExportCurrentNoteAsync()
    {
        if (CaptureEditorDocumentFunc is not null)
        {
            var (plain, json) = CaptureEditorDocumentFunc();
            _draftContent = plain;
            _draftFormattingJson = json;
        }

        var dest = _dialogService.PickSaveNoteFile(string.IsNullOrWhiteSpace(NoteTitle) ? "nota" : NoteTitle);
        if (string.IsNullOrWhiteSpace(dest)) return;

        var res = await _noteService.ExportNoteAsync(new NoteItem { Title = NoteTitle, Content = _draftContent }, dest);
        if (res.Success) _dialogService.ShowInfo("Exportação Concluída", res.Message);
        else _dialogService.ShowError("Erro ao Exportar", res.Message);
    }

    [RelayCommand]
    private void PrintCurrentNote()
    {
        if (CaptureEditorDocumentFunc is not null)
        {
            var (plain, _) = CaptureEditorDocumentFunc();
            _draftContent = plain;
        }

        var title = string.IsNullOrWhiteSpace(NoteTitle) ? "Nota" : NoteTitle;
        var body = $"{title}\r\n{new string('=', 52)}\r\n\r\n{_draftContent.Replace("\n", "\r\n", StringComparison.Ordinal)}";
        _dialogService.PrintPlainText(title, body);
    }

    [RelayCommand]
    private void OpenImportView() => NavigationRequested?.Invoke("import");

    public async Task<bool> ConfirmResolveUnsavedChangesAsync(string promptMessage)
    {
        if (!HasUnsavedChanges) return true;

        var choice = _dialogService.AskUnsavedChanges(promptMessage);
        if (choice == UnsavedChangesChoice.Cancel) return false;

        if (choice == UnsavedChangesChoice.Save)
        {
            return await SaveNoteAsync(silent: false);
        }

        HasUnsavedChanges = false;
        return true;
    }

    private void ExpandAncestorsOf(long? folderId)
    {
        if (!folderId.HasValue) return;
        var byId = _allFolders.ToDictionary(f => f.Id);
        var cur = folderId;
        var guard = 0;
        while (cur.HasValue && byId.TryGetValue(cur.Value, out var f) && guard++ < 64)
        {
            _expandedFolderIds.Add(f.Id);
            cur = f.ParentId;
        }
    }

    private void UpdateActiveLocationLabel()
    {
        if (!ActiveFolderId.HasValue)
        {
            ActiveLocationLabel = "📍 Local ativo: Raiz (Sem pasta)";
            return;
        }

        var path = _folderPathMap.GetValueOrDefault(ActiveFolderId.Value, "Pasta");
        var folder = _allFolders.FirstOrDefault(f => f.Id == ActiveFolderId.Value);
        var ignoredBadge = folder?.IgnoreInSearch == true ? "  🚫 Ignorada na Pesquisa" : string.Empty;
        ActiveLocationLabel = $"📍 {path}{ignoredBadge}";
    }
}
