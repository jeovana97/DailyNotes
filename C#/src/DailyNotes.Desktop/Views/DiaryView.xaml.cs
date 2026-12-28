using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DailyNotes.Desktop.ViewModels;

namespace DailyNotes.Desktop.Views;

public partial class DiaryView : UserControl
{
    private readonly DispatcherTimer _autosaveTimer;
    private readonly DispatcherTimer _metricsTimer;
    private DiaryViewModel? _boundVm;

    public DiaryView()
    {
        InitializeComponent();

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _autosaveTimer.Tick += async (_, _) =>
        {
            _autosaveTimer.Stop();
            if (_boundVm is { AutoSaveEnabled: true, HasUnsavedChanges: true })
            {
                await _boundVm.SaveAsync();
            }
        };

        _metricsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _metricsTimer.Tick += (_, _) =>
        {
            _metricsTimer.Stop();
            if (_boundVm is not null)
            {
                var (plain, json) = NoteEditor.ExtractDocument();
                _boundVm.OnEditorContentModified(plain, json);
            }
        };

        NoteEditor.ContentModified += NoteEditor_ContentModified;
        NoteEditor.SpellStatusChanged += status =>
        {
            if (_boundVm is not null) _boundVm.SpellStatusLabel = status;
        };
        NoteEditor.SaveRequested += async (_, _) =>
        {
            _autosaveTimer.Stop();
            _metricsTimer.Stop();
            if (_boundVm is not null)
            {
                await _boundVm.SaveAsync();
            }
        };

        DataContextChanged += DiaryView_DataContextChanged;
        Unloaded += DiaryView_Unloaded;
    }

    private void DiaryView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachVm();

        if (e.NewValue is DiaryViewModel vm)
        {
            _boundVm = vm;
            NoteEditor.ConfigureServices(vm.ImageService, vm.ClipboardService, vm.SpellCheckService, vm.ThumbnailCache);
            NoteEditor.ConfigureDefaults(vm.DefaultNoteFontFamily, vm.DefaultNoteFontSize, vm.ImagesRootDirectory, vm.IsDarkTheme, vm.DefaultTextColorHex);
            vm.CaptureEditorDocumentFunc = () => NoteEditor.ExtractDocument();
            vm.DocumentReloadRequested += OnDocumentReloadRequested;
            vm.ThemeDefaultsChanged += OnThemeDefaultsChanged;

            var (plain, json) = vm.GetCurrentDraftForViewBind();
            NoteEditor.LoadDocument(plain, json);
        }
    }

    private void OnThemeDefaultsChanged()
    {
        if (_boundVm is null) return;
        NoteEditor.ApplyThemeDefaults(
            _boundVm.DefaultNoteFontFamily,
            _boundVm.DefaultNoteFontSize,
            _boundVm.DefaultTextColorHex,
            _boundVm.IsDarkTheme);
    }

    private void OnDocumentReloadRequested(string plainText, string formattingJson)
    {
        _autosaveTimer.Stop();
        _metricsTimer.Stop();

        if (_boundVm is not null)
        {
            NoteEditor.ConfigureDefaults(_boundVm.DefaultNoteFontFamily, _boundVm.DefaultNoteFontSize, _boundVm.ImagesRootDirectory, _boundVm.IsDarkTheme, _boundVm.DefaultTextColorHex);
        }

        NoteEditor.LoadDocument(plainText, formattingJson);
    }

    private void BtnToggleSpellCheck_Click(object sender, RoutedEventArgs e)
    {
        NoteEditor.SpellCheckEnabled = !NoteEditor.SpellCheckEnabled;
    }

    private void NoteEditor_ContentModified(object? sender, EventArgs e)
    {
        if (_boundVm is null) return;

        // Atualiza flag de dirty imediatamente sem serializar JSON a cada tecla (debounce 140ms)
        if (!_boundVm.HasUnsavedChanges)
        {
            _boundVm.HasUnsavedChanges = true;
            _boundVm.SaveStatusLabel = "⚪ Alterações não salvas *";
        }

        _metricsTimer.Stop();
        _metricsTimer.Start();

        if (_boundVm.AutoSaveEnabled)
        {
            _autosaveTimer.Stop();
            _autosaveTimer.Start();
        }
    }

    private void DiaryView_Unloaded(object sender, RoutedEventArgs e)
    {
        _autosaveTimer.Stop();
        _metricsTimer.Stop();

        // Sincroniza rascunho atual no ViewModel em cache antes de ocultar a tela
        if (_boundVm is not null && _boundVm.HasUnsavedChanges)
        {
            var (plain, json) = NoteEditor.ExtractDocument();
            _boundVm.OnEditorContentModified(plain, json);
        }
    }

    private void DetachVm()
    {
        if (_boundVm is not null)
        {
            _boundVm.DocumentReloadRequested -= OnDocumentReloadRequested;
            _boundVm.ThemeDefaultsChanged -= OnThemeDefaultsChanged;
            _boundVm.CaptureEditorDocumentFunc = null;
            _boundVm = null;
        }
    }
}
