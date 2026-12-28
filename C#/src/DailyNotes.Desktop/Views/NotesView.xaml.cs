using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DailyNotes.Desktop.ViewModels;

namespace DailyNotes.Desktop.Views;

public partial class NotesView : UserControl
{
    private const string NoteDragDataFormat = "DailyNotes.ExplorerNoteDrag";

    private readonly DispatcherTimer _autosaveTimer;
    private readonly DispatcherTimer _metricsTimer;
    private readonly DispatcherTimer _searchDebounceTimer;
    private readonly DispatcherTimer _autoExpandFolderTimer;
    private readonly DispatcherTimer _moveFeedbackTimer;
    private NotesViewModel? _boundVm;

    private Point _dragStartPoint;
    private ExplorerTreeRow? _dragCandidateRow;
    private bool _didDragInCurrentPress;
    private long? _pendingAutoExpandFolderId;

    internal bool IsAutosaveTimerRunning => _autosaveTimer.IsEnabled;

    public NotesView()
    {
        InitializeComponent();

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _autosaveTimer.Tick += async (_, _) =>
        {
            _autosaveTimer.Stop();
            if (_boundVm is { AutoSaveEnabled: true, HasUnsavedChanges: true } &&
                !string.IsNullOrWhiteSpace(_boundVm.NoteTitle))
            {
                await _boundVm.SaveNoteAsync(silent: true);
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

        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            _boundVm?.ApplyTitleSearchFilter();
        };

        // Auto-expansão de pasta recolhida ao segurar uma nota sobre ela durante o arraste
        _autoExpandFolderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _autoExpandFolderTimer.Tick += (_, _) =>
        {
            _autoExpandFolderTimer.Stop();
            if (_pendingAutoExpandFolderId.HasValue && _boundVm is not null)
            {
                _boundVm.ExpandFolderForDrag(_pendingAutoExpandFolderId.Value);
            }
            _pendingAutoExpandFolderId = null;
        };

        // Limpa automaticamente o banner de confirmação visual e o realce da nota recém-movida
        _moveFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _moveFeedbackTimer.Tick += (_, _) =>
        {
            _moveFeedbackTimer.Stop();
            _boundVm?.ClearMoveFeedback();
        };

        NoteEditor.ContentModified += NoteEditor_ContentModified;
        NoteEditor.SpellStatusChanged += status =>
        {
            if (_boundVm is not null) _boundVm.SpellStatusLabel = status;
        };
        NoteEditor.SaveRequested += async (_, _) => await ExecuteManualSaveAsync();

        DataContextChanged += NotesView_DataContextChanged;
        Unloaded += NotesView_Unloaded;
    }

    private async Task ExecuteManualSaveAsync()
    {
        _autosaveTimer.Stop();
        _metricsTimer.Stop();
        if (_boundVm is not null)
        {
            await _boundVm.SaveNoteAsync(silent: false);
        }
    }

    private void RestartAutosaveTimerIfEligible()
    {
        _autosaveTimer.Stop();
        if (_boundVm is { AutoSaveEnabled: true, HasUnsavedChanges: true } &&
            !string.IsNullOrWhiteSpace(_boundVm.NoteTitle))
        {
            _autosaveTimer.Start();
        }
    }

    private void OnAutoSaveRequested() => RestartAutosaveTimerIfEligible();

    private void OnAutoSaveCancelRequested() => _autosaveTimer.Stop();

    private void NotesView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachVm();

        if (e.NewValue is NotesViewModel vm)
        {
            _boundVm = vm;
            NoteEditor.ConfigureServices(vm.ImageService, vm.ClipboardService, vm.SpellCheckService, vm.ThumbnailCache);
            NoteEditor.ConfigureDefaults(vm.DefaultNoteFontFamily, vm.DefaultNoteFontSize, vm.ImagesRootDirectory, vm.IsDarkTheme, vm.DefaultTextColorHex);
            vm.CaptureEditorDocumentFunc = () => NoteEditor.ExtractDocument();
            vm.DocumentReloadRequested += OnDocumentReloadRequested;
            vm.NoteMovedVisualFeedbackRequested += OnNoteMovedVisualFeedbackRequested;
            vm.AutoSaveRequested += OnAutoSaveRequested;
            vm.AutoSaveCancelRequested += OnAutoSaveCancelRequested;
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

    private void OnNoteMovedVisualFeedbackRequested(long movedNoteId)
    {
        _moveFeedbackTimer.Stop();
        _moveFeedbackTimer.Start();

        if (_boundVm is null) return;
        var movedRow = _boundVm.VisibleTreeRows.FirstOrDefault(r => !r.IsFolder && r.Id == movedNoteId);
        if (movedRow is not null)
        {
            ExplorerList.ScrollIntoView(movedRow);
        }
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

    private void NoteEditor_ContentModified(object? sender, EventArgs e)
    {
        if (_boundVm is null) return;

        if (!_boundVm.HasUnsavedChanges)
        {
            _boundVm.HasUnsavedChanges = true;
            _boundVm.SaveStatusLabel = "⚪ Alterações não salvas *";
        }

        _metricsTimer.Stop();
        _metricsTimer.Start();

        RestartAutosaveTimerIfEligible();
    }

    private async void TxtNoteTitle_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            await ExecuteManualSaveAsync();
        }
    }

    private async void ExplorerList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ExplorerList.SelectedItem is ExplorerTreeRow row && _boundVm is not null)
        {
            e.Handled = true;
            await _boundVm.ActivateTreeRowAsync(row);
        }
    }

    private void TxtSearchTitle_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private async void ExplorerRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidateRow = null;
        if (_didDragInCurrentPress)
        {
            _didDragInCurrentPress = false;
            return;
        }

        if (HasAncestor<ButtonBase>(e.OriginalSource as DependencyObject)) return;

        if (sender is FrameworkElement { DataContext: ExplorerTreeRow row } && _boundVm is not null)
        {
            await _boundVm.ActivateTreeRowAsync(row);
        }
    }

    private void ExplorerList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _didDragInCurrentPress = false;
        _dragCandidateRow = null;

        if (e.OriginalSource is not DependencyObject source) return;
        if (HasAncestor<ButtonBase>(source) || HasAncestor<ScrollBar>(source)) return;

        var row = FindExplorerRow(source);
        if (row is { IsFolder: false })
        {
            _dragStartPoint = e.GetPosition(ExplorerList);
            _dragCandidateRow = row;
        }
    }

    private void ExplorerList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragCandidateRow = null;
            return;
        }

        if (_dragCandidateRow is null || _boundVm is null) return;

        var currentPos = e.GetPosition(ExplorerList);
        var dx = Math.Abs(currentPos.X - _dragStartPoint.X);
        var dy = Math.Abs(currentPos.Y - _dragStartPoint.Y);

        if (dx < SystemParameters.MinimumHorizontalDragDistance &&
            dy < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var rowToDrag = _dragCandidateRow;
        _dragCandidateRow = null;
        _didDragInCurrentPress = true;

        var dragData = new DataObject();
        dragData.SetData(NoteDragDataFormat, rowToDrag);

        _moveFeedbackTimer.Stop();
        _boundVm.BeginNoteDrag(rowToDrag);
        try
        {
            DragDrop.DoDragDrop(ExplorerList, dragData, DragDropEffects.Move);
        }
        finally
        {
            CancelAutoExpandFolderTimer();
            _boundVm.EndNoteDrag();
        }
    }

    private void ExplorerList_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (_boundVm is null || !TryExtractDraggedNote(e.Data, out var draggedNote))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Handled = true;
        AutoScrollExplorerIfNeeded(e.GetPosition(ExplorerList));

        var hitRow = FindExplorerRow(e.OriginalSource as DependencyObject);
        long? targetFolderId;

        if (hitRow is { IsFolder: true })
        {
            targetFolderId = hitRow.Id;
            if (!hitRow.IsExpanded && hitRow.HasChildren)
            {
                ScheduleAutoExpandFolder(hitRow.Id);
            }
            else
            {
                CancelAutoExpandFolderTimer();
            }
        }
        else if (hitRow is { IsFolder: false })
        {
            CancelAutoExpandFolderTimer();
            targetFolderId = hitRow.FolderId;
        }
        else
        {
            // Área vazia da lista -> soltar na Raiz (Sem pasta)
            CancelAutoExpandFolderTimer();
            targetFolderId = null;
        }

        var canDrop = _boundVm.CanDropNoteOnTarget(draggedNote.Id, draggedNote.FolderId, targetFolderId);
        _boundVm.UpdateDragTarget(targetFolderId, isOverAnyDropZone: true);
        e.Effects = canDrop ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void ExplorerList_DragLeave(object sender, DragEventArgs e)
    {
        if (_boundVm is null || !e.Data.GetDataPresent(NoteDragDataFormat)) return;

        var pos = e.GetPosition(ExplorerList);
        var outside = pos.X < 0 || pos.Y < 0 || pos.X > ExplorerList.ActualWidth || pos.Y > ExplorerList.ActualHeight;
        if (!outside) return;

        CancelAutoExpandFolderTimer();
        _boundVm.UpdateDragTarget(null, isOverAnyDropZone: false);
    }

    private async void ExplorerList_Drop(object sender, DragEventArgs e)
    {
        CancelAutoExpandFolderTimer();

        if (_boundVm is null || !TryExtractDraggedNote(e.Data, out var draggedNote)) return;

        e.Handled = true;
        var hitRow = FindExplorerRow(e.OriginalSource as DependencyObject);
        long? targetFolderId = hitRow switch
        {
            { IsFolder: true } folder => folder.Id,
            { IsFolder: false } note => note.FolderId,
            _ => null
        };

        if (!_boundVm.CanDropNoteOnTarget(draggedNote.Id, draggedNote.FolderId, targetFolderId))
        {
            return;
        }

        await _boundVm.MoveNoteByDragDropAsync(draggedNote.Id, targetFolderId);
    }

    private void BtnRootFolder_DragOver(object sender, DragEventArgs e)
    {
        CancelAutoExpandFolderTimer();

        if (_boundVm is null || !TryExtractDraggedNote(e.Data, out var draggedNote))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Handled = true;
        var canDrop = _boundVm.CanDropNoteOnTarget(draggedNote.Id, draggedNote.FolderId, null);
        _boundVm.UpdateDragTarget(null, isOverAnyDropZone: true);
        e.Effects = canDrop ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void BtnRootFolder_DragLeave(object sender, DragEventArgs e)
    {
        if (_boundVm is null || !e.Data.GetDataPresent(NoteDragDataFormat)) return;
        _boundVm.UpdateDragTarget(null, isOverAnyDropZone: false);
    }

    private async void BtnRootFolder_Drop(object sender, DragEventArgs e)
    {
        CancelAutoExpandFolderTimer();

        if (_boundVm is null || !TryExtractDraggedNote(e.Data, out var draggedNote)) return;

        e.Handled = true;
        if (!_boundVm.CanDropNoteOnTarget(draggedNote.Id, draggedNote.FolderId, null))
        {
            return;
        }

        await _boundVm.MoveNoteByDragDropAsync(draggedNote.Id, null);
    }

    private void ScheduleAutoExpandFolder(long folderId)
    {
        if (_pendingAutoExpandFolderId == folderId && _autoExpandFolderTimer.IsEnabled) return;
        _pendingAutoExpandFolderId = folderId;
        _autoExpandFolderTimer.Stop();
        _autoExpandFolderTimer.Start();
    }

    private void CancelAutoExpandFolderTimer()
    {
        _autoExpandFolderTimer.Stop();
        _pendingAutoExpandFolderId = null;
    }

    private void AutoScrollExplorerIfNeeded(Point positionInExplorer)
    {
        const double edgeZone = 28;
        const double step = 12;

        if (positionInExplorer.Y >= edgeZone && positionInExplorer.Y <= ExplorerList.ActualHeight - edgeZone)
        {
            return;
        }

        var sv = FindDescendant<ScrollViewer>(ExplorerList);
        if (sv is null) return;

        if (positionInExplorer.Y < edgeZone && sv.VerticalOffset > 0)
        {
            sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset - step));
        }
        else if (positionInExplorer.Y > ExplorerList.ActualHeight - edgeZone && sv.VerticalOffset < sv.ScrollableHeight)
        {
            sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, sv.VerticalOffset + step));
        }
    }

    private static bool TryExtractDraggedNote(IDataObject data, out ExplorerTreeRow draggedNote)
    {
        if (data.GetDataPresent(NoteDragDataFormat) &&
            data.GetData(NoteDragDataFormat) is ExplorerTreeRow { IsFolder: false } row)
        {
            draggedNote = row;
            return true;
        }

        draggedNote = null!;
        return false;
    }

    private static ExplorerTreeRow? FindExplorerRow(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: ExplorerTreeRow row })
            {
                return row;
            }
            current = GetParentObject(current);
        }
        return null;
    }

    private static bool HasAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        var current = source;
        while (current is not null)
        {
            if (current is T) return true;
            current = GetParentObject(current);
        }
        return false;
    }

    private static DependencyObject? GetParentObject(DependencyObject child)
    {
        if (child is ContentElement ce)
        {
            var parent = ContentOperations.GetParent(ce);
            if (parent is not null) return parent;
            return ce is FrameworkContentElement fce ? fce.Parent : null;
        }
        return VisualTreeHelper.GetParent(child);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void ExplorerRowOptions_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { DataContext: ExplorerTreeRow row } btn)
        {
            var menu = BuildContextMenuForRow(row);
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        }
    }

    private void ExplorerRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ExplorerTreeRow row } fe)
        {
            fe.ContextMenu = BuildContextMenuForRow(row);
        }
    }

    private ContextMenu BuildContextMenuForRow(ExplorerTreeRow row)
    {
        var menu = new ContextMenu();
        if (_boundVm is null) return menu;

        if (row.IsFolder)
        {
            var miNewNote = new MenuItem { Header = "📄 Nova Nota nesta Pasta" };
            miNewNote.Click += async (_, _) => await _boundVm.NewNoteInFolderAsync(row.Id);
            menu.Items.Add(miNewNote);

            var miNewSub = new MenuItem { Header = "📁 Nova Subpasta" };
            miNewSub.Click += async (_, _) => await _boundVm.CreateFolderInParentAsync(row.Id);
            menu.Items.Add(miNewSub);

            menu.Items.Add(new Separator());

            var miIgnore = new MenuItem
            {
                Header = row.IgnoreInSearch
                    ? "✔ Ignorar na Pesquisa (clique p/ reativar)"
                    : "☐ Ignorar na Pesquisa Avançada"
            };
            miIgnore.Click += (_, _) => _boundVm.ToggleFolderIgnoreInSearchCommand.Execute(row);
            menu.Items.Add(miIgnore);

            var miEdit = new MenuItem { Header = "✏️ Renomear / Mover Pasta..." };
            miEdit.Click += (_, _) => _boundVm.EditFolderCommand.Execute(row);
            menu.Items.Add(miEdit);

            menu.Items.Add(new Separator());

            var miDel = new MenuItem { Header = "🗑️ Excluir Pasta" };
            miDel.Click += (_, _) => _boundVm.DeleteFolderCommand.Execute(row);
            menu.Items.Add(miDel);
        }
        else
        {
            var miOpen = new MenuItem { Header = "📖 Abrir Nota" };
            miOpen.Click += async (_, _) => await _boundVm.ActivateTreeRowAsync(row);
            menu.Items.Add(miOpen);

            var miMove = new MenuItem { Header = "📂 Mover de Pasta..." };
            miMove.Click += (_, _) => _boundVm.MoveNoteRowCommand.Execute(row);
            menu.Items.Add(miMove);

            menu.Items.Add(new Separator());

            var miDel = new MenuItem { Header = "🗑️ Excluir Nota" };
            miDel.Click += (_, _) => _boundVm.DeleteNoteRowCommand.Execute(row);
            menu.Items.Add(miDel);
        }

        return menu;
    }

    private void BtnToggleSpellCheck_Click(object sender, RoutedEventArgs e) =>
        NoteEditor.SpellCheckEnabled = !NoteEditor.SpellCheckEnabled;

    private void NotesView_Unloaded(object sender, RoutedEventArgs e)
    {
        _autosaveTimer.Stop();
        _metricsTimer.Stop();
        _searchDebounceTimer.Stop();
        CancelAutoExpandFolderTimer();
        _moveFeedbackTimer.Stop();
        _dragCandidateRow = null;
        _didDragInCurrentPress = false;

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
            _boundVm.NoteMovedVisualFeedbackRequested -= OnNoteMovedVisualFeedbackRequested;
            _boundVm.AutoSaveRequested -= OnAutoSaveRequested;
            _boundVm.AutoSaveCancelRequested -= OnAutoSaveCancelRequested;
            _boundVm.ThemeDefaultsChanged -= OnThemeDefaultsChanged;
            _boundVm.CaptureEditorDocumentFunc = null;
            _boundVm = null;
        }
    }
}
