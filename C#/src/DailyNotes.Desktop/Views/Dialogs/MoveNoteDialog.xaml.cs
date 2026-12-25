using System.Windows;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class MoveNoteDialog : Window
{
    private readonly INoteService _noteService;
    private readonly long _userId;
    private long? _initialFolderId;

    public long? SelectedFolderId { get; private set; }

    public MoveNoteDialog(INoteService noteService, long userId, string noteTitle, long? currentFolderId)
    {
        InitializeComponent();
        _noteService = noteService;
        _userId = userId;
        _initialFolderId = currentFolderId;
        TxtNoteTitle.Text = $"Nota: \"{noteTitle}\"";
        Loaded += async (_, _) => await ReloadOptionsAsync(_initialFolderId);
    }

    private async Task ReloadOptionsAsync(long? selectId)
    {
        var options = await _noteService.GetFolderTreeOptionsAsync(_userId);
        CboDestination.ItemsSource = options;
        CboDestination.SelectedItem = options.FirstOrDefault(o => o.FolderId == selectId) ?? options.FirstOrDefault();
    }

    private async void BtnNewFolder_Click(object sender, RoutedEventArgs e)
    {
        var currentParent = (CboDestination.SelectedItem as FolderOptionDto)?.FolderId;
        var dlg = new FolderDialog(_noteService, _userId, currentParent) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.SavedFolder is not null)
        {
            await ReloadOptionsAsync(dlg.SavedFolder.Id);
        }
    }

    private void BtnConfirm_Click(object sender, RoutedEventArgs e)
    {
        SelectedFolderId = (CboDestination.SelectedItem as FolderOptionDto)?.FolderId;
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
