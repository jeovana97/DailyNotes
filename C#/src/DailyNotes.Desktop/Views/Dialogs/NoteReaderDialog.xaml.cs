using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.Views.Dialogs;

public sealed record NoteReaderOutcome(
    bool WasEdited,
    string? NavigateSectionKey = null,
    string? NavigateSubSection = null);

public partial class NoteReaderDialog : Window
{
    private readonly User _requester;
    private readonly SearchResultItemDto _item;
    private readonly string _initialQuery;
    private readonly IDiaryService _diaryService;
    private readonly INoteService _noteService;
    private readonly IThemeManager _themeManager;
    private readonly IDialogService _dialogService;
    private readonly IAppPaths _paths;

    private NoteItem? _loadedNote;
    private DiaryEntry? _loadedDiary;
    private bool _isEditMode;
    private bool _hasUnsavedChanges;
    private bool _suppressTitleEvent;
    private bool _wasEdited;
    private string? _navigateSectionKey;
    private string? _navigateSubSection;
    private readonly DispatcherTimer _copyFeedbackTimer;

    public NoteReaderOutcome Outcome => new(_wasEdited, _navigateSectionKey, _navigateSubSection);

    public NoteReaderDialog(
        User requester,
        SearchResultItemDto item,
        string initialQuery,
        IDiaryService diaryService,
        INoteService noteService,
        IImageService imageService,
        IRichClipboardService clipboardService,
        ISpellCheckService spellCheckService,
        ImageThumbnailCache thumbnailCache,
        IThemeManager themeManager,
        IDialogService dialogService,
        IAppPaths paths)
    {
        InitializeComponent();

        _requester = requester;
        _item = item;
        _initialQuery = (initialQuery ?? string.Empty).Trim();
        _diaryService = diaryService;
        _noteService = noteService;
        _themeManager = themeManager;
        _dialogService = dialogService;
        _paths = paths;

        var settings = _themeManager.CurrentSettings;
        var isDark = string.Equals(settings.AppearanceMode, "dark", StringComparison.OrdinalIgnoreCase);

        NoteEditor.ConfigureServices(imageService, clipboardService, spellCheckService, thumbnailCache);
        NoteEditor.ConfigureDefaults(settings.FonteAnotacao, settings.TamanhoFonteAnotacao, _paths.ImagesDirectory, isDark, settings.CorTexto);
        NoteEditor.IsReadOnly = true;

        NoteEditor.ContentModified += OnEditorContentModified;
        NoteEditor.SaveRequested += (_, _) => _ = SaveChangesAsync();
        NoteEditor.FindStateChanged += OnFindStateChanged;

        _copyFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _copyFeedbackTimer.Tick += (_, _) =>
        {
            _copyFeedbackTimer.Stop();
            BtnCopy.Content = "📋 Copiar";
        };
        Closed += (_, _) => _copyFeedbackTimer.Stop();

        ConfigureInitialHeader();
    }

    private void ConfigureInitialHeader()
    {
        TxtSourceBadge.Text = _item.SourceBadge;
        TxtFolderBreadcrumb.Text = _item.IsDiary ? "Anotação do Diário" : _item.FolderPath;
        TxtTitleDisplay.Text = _item.IsDiary
            ? DateFormatterBr.FormatDateLongBr(_item.EntryDateIso)
            : _item.Title;
        Title = $"Leitor — {TxtTitleDisplay.Text} (Somente Leitura)";

        TxtMetadata.Text = $"👤 {_item.AuthorLabel}  •  🕒 Última alteração: {_item.UpdatedAtBr}";

        var canEdit = _requester.Id == _item.UserId || _requester.CanViewOtherDiaries;
        BtnEnterEdit.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;

        if (_item.IsDiary)
        {
            BtnOpenInModule.Content = "📂 Abrir no Diário";
            BtnOpenInModule.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            BtnOpenInModule.Content = "🗂️ Abrir em Notas & Pastas";
            // A tela Notas & Pastas opera sobre as notas do próprio usuário logado
            BtnOpenInModule.Visibility = _item.UserId == _requester.Id ? Visibility.Visible : Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(_initialQuery))
        {
            TxtSearchHint.Text = $"🔎 Termo pesquisado: \"{_initialQuery}\"  •  Use F3 / Shift+F3 para navegar nas ocorrências.";
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await LoadFullDocumentAsync();
    }

    internal Task LoadFullDocumentForTestAsync() => LoadFullDocumentAsync();

    private async Task LoadFullDocumentAsync()
    {
        try
        {
            string plainContent;
            string? formattingJson;

            if (_item.IsDiary)
            {
                _loadedDiary = await _diaryService.GetEntryByDateAsync(_requester, _item.UserId, _item.EntryDateIso);
                plainContent = _loadedDiary?.Content ?? _item.FullContent;
                formattingJson = _loadedDiary?.FormattingJson;
            }
            else
            {
                _loadedNote = await _noteService.GetNoteAsync(_item.UserId, _item.ItemId);
                plainContent = _loadedNote?.Content ?? _item.FullContent;
                formattingJson = _loadedNote?.FormattingJson;
                if (_loadedNote is not null)
                {
                    TxtTitleDisplay.Text = _loadedNote.Title;
                }
            }

            NoteEditor.LoadDocument(plainContent, formattingJson);
            UpdateMetrics(plainContent, formattingJson);

            if (!string.IsNullOrWhiteSpace(_initialQuery))
            {
                // Destaca todas as ocorrências (permitindo F3 / Shift+F3), mas mantém a abertura posicionada no início da nota
                NoteEditor.HighlightExternalQuery(_initialQuery, scrollToFirstMatch: false);
            }
            else
            {
                OnFindStateChanged(0, 0);
            }

            NoteEditor.ScrollToStart();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => NoteEditor.ScrollToStart());
        }
        catch (Exception ex)
        {
            _dialogService.ShowError("Erro ao Carregar Anotação", ex.Message);
        }
    }

    private void UpdateMetrics(string? plainContent, string? formattingJson)
    {
        var (words, chars, images) = _diaryService.ComputeMetrics(plainContent, formattingJson);
        TxtMetrics.Text = images > 0
            ? $"{words} palavras | {chars} caracteres | 🖼️ {images} imagem(ns)"
            : $"{words} palavras | {chars} caracteres";
    }

    private void OnFindStateChanged(int currentOneBased, int total)
    {
        TxtMatchCounter.Text = $"{currentOneBased} de {total}";
        var hasMatches = total > 0;
        BtnPrevMatch.IsEnabled = hasMatches;
        BtnNextMatch.IsEnabled = hasMatches;
    }

    private void OnEditorContentModified(object? sender, EventArgs e)
    {
        if (!_isEditMode) return;
        _hasUnsavedChanges = true;
        TxtStatus.Text = "⚪ Alterações não salvas *";
        var (plain, json) = NoteEditor.ExtractDocument();
        UpdateMetrics(plain, json);
    }

    private void TxtTitleEdit_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_suppressTitleEvent || !_isEditMode) return;
        _hasUnsavedChanges = true;
        TxtStatus.Text = "⚪ Alterações não salvas *";
    }

    private void SetEditMode(bool editing)
    {
        _isEditMode = editing;
        NoteEditor.IsReadOnly = !editing;

        if (editing)
        {
            TxtModeBadge.Text = "✏️ Modo Edição";
            ModeBadgeBorder.Background = TryFindResource("WarningBrush") as Brush ?? Brushes.DarkOrange;
            TxtModeBadge.Foreground = Brushes.White;
            Title = $"Editor — {TxtTitleDisplay.Text} (Modo Edição)";

            BtnEnterEdit.Visibility = Visibility.Collapsed;
            BtnSave.Visibility = Visibility.Visible;
            BtnBackToReadOnly.Visibility = Visibility.Visible;

            if (_item.IsNote)
            {
                _suppressTitleEvent = true;
                TxtTitleEdit.Text = TxtTitleDisplay.Text;
                _suppressTitleEvent = false;
                TxtTitleDisplay.Visibility = Visibility.Collapsed;
                TxtTitleEdit.Visibility = Visibility.Visible;
            }

            TxtStatus.Text = "✏️ Edição liberada — clique em Salvar (Ctrl+S) para gravar";
            NoteEditor.FocusEditorPreservingPosition();
        }
        else
        {
            TxtModeBadge.Text = "🔒 Somente Leitura";
            ModeBadgeBorder.SetResourceReference(Border.BackgroundProperty, "SecondaryButtonBgBrush");
            TxtModeBadge.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            Title = $"Leitor — {TxtTitleDisplay.Text} (Somente Leitura)";

            BtnEnterEdit.Visibility = Visibility.Visible;
            BtnSave.Visibility = Visibility.Collapsed;
            BtnBackToReadOnly.Visibility = Visibility.Collapsed;

            TxtTitleEdit.Visibility = Visibility.Collapsed;
            TxtTitleDisplay.Visibility = Visibility.Visible;
            TxtStatus.Text = "🔒 Modo Somente Leitura";
        }
    }

    private void BtnEnterEdit_Click(object sender, RoutedEventArgs e) => SetEditMode(true);

    private async void BtnBackToReadOnly_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsureChangesHandledAsync()) return;
        await LoadFullDocumentAsync();
        SetEditMode(false);
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        await SaveChangesAsync();
    }

    private async Task<bool> SaveChangesAsync()
    {
        if (!_isEditMode) return true;

        var (plain, formattingJson) = NoteEditor.ExtractDocument();

        if (_item.IsDiary)
        {
            var res = await _diaryService.SaveEntryAsync(
                _requester,
                _item.UserId,
                _item.EntryDateIso,
                plain,
                formattingJson);

            if (!res.Success)
            {
                _dialogService.ShowError("Erro ao Salvar Diário", res.Message);
                return false;
            }

            _loadedDiary = res.Value;
        }
        else
        {
            var newTitle = (TxtTitleEdit.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(newTitle))
            {
                _dialogService.ShowError("Título Obrigatório", "Informe um título para a nota antes de salvar.");
                TxtTitleEdit.Focus();
                return false;
            }

            var folderId = _loadedNote?.FolderId ?? _item.FolderId;
            var res = await _noteService.SaveNoteAsync(
                _item.UserId,
                _item.ItemId,
                folderId,
                newTitle,
                plain,
                formattingJson);

            if (!res.Success)
            {
                _dialogService.ShowError("Erro ao Salvar Nota", res.Message);
                return false;
            }

            _loadedNote = res.Value;
            TxtTitleDisplay.Text = newTitle;
        }

        _hasUnsavedChanges = false;
        _wasEdited = true;
        TxtStatus.Text = $"🟢 Alterações salvas às {DateTime.Now:HH:mm:ss}";
        TxtMetadata.Text = $"👤 {_item.AuthorLabel}  •  🕒 Atualizado agora ({DateTime.Now:dd/MM/yyyy HH:mm})";
        UpdateMetrics(plain, formattingJson);
        return true;
    }

    private async Task<bool> EnsureChangesHandledAsync()
    {
        if (!_hasUnsavedChanges) return true;

        var choice = _dialogService.AskUnsavedChanges(
            "Existem alterações não salvas nesta anotação.\nDeseja salvá-las antes de continuar?");

        if (choice == UnsavedChangesChoice.Cancel) return false;
        if (choice == UnsavedChangesChoice.Save)
        {
            return await SaveChangesAsync();
        }

        _hasUnsavedChanges = false;
        return true;
    }

    private async void BtnOpenInModule_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsureChangesHandledAsync()) return;

        if (_item.IsDiary)
        {
            _navigateSectionKey = "diary";
            _navigateSubSection = _item.UserId == _requester.Id
                ? _item.EntryDateIso
                : $"{_item.EntryDateIso}|{_item.UserId}";
        }
        else
        {
            _navigateSectionKey = "notes";
            _navigateSubSection = _item.ItemId.ToString();
        }

        DialogResult = true;
        Close();
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (CopyContentToClipboard())
        {
            BtnCopy.Content = "✅ Copiado!";
            TxtStatus.Text = "📋 Conteúdo copiado para a área de transferência.";
            _copyFeedbackTimer.Stop();
            _copyFeedbackTimer.Start();
        }
    }

    internal bool CopyContentToClipboard() => NoteEditor.CopySelectionOrAllToClipboard();

    private void BtnPrevMatch_Click(object sender, RoutedEventArgs e) => NoteEditor.NavigatePreviousMatch();
    private void BtnNextMatch_Click(object sender, RoutedEventArgs e) => NoteEditor.NavigateNextMatch();
    private void BtnOpenFind_Click(object sender, RoutedEventArgs e) => NoteEditor.OpenFindBar();
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;

        if (mods == ModifierKeys.Control && e.Key == Key.F)
        {
            NoteEditor.OpenFindBar();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F3 && NoteEditor.MatchCount > 0)
        {
            if (mods.HasFlag(ModifierKeys.Shift)) NoteEditor.NavigatePreviousMatch();
            else NoteEditor.NavigateNextMatch();
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && e.Key == Key.S && _isEditMode)
        {
            _ = SaveChangesAsync();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_hasUnsavedChanges) return;

        var choice = _dialogService.AskUnsavedChanges(
            "Existem alterações não salvas nesta anotação.\nDeseja salvá-las antes de fechar?");

        if (choice == UnsavedChangesChoice.Cancel)
        {
            e.Cancel = true;
            return;
        }

        if (choice == UnsavedChangesChoice.Save)
        {
            e.Cancel = true;
            _ = SaveAndCloseAsync();
        }
        else
        {
            _hasUnsavedChanges = false;
        }
    }

    private async Task SaveAndCloseAsync()
    {
        if (await SaveChangesAsync())
        {
            Close();
        }
    }
}
