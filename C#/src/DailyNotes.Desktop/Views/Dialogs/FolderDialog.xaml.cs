using System.Windows;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class FolderDialog : Window
{
    private readonly INoteService _noteService;
    private readonly long _userId;
    private readonly NoteFolder? _editingFolder;
    private readonly long? _initialParentId;

    public NoteFolder? SavedFolder { get; private set; }

    public FolderDialog(INoteService noteService, long userId, long? initialParentId = null, NoteFolder? editingFolder = null)
    {
        InitializeComponent();
        _noteService = noteService;
        _userId = userId;
        _editingFolder = editingFolder;
        _initialParentId = editingFolder is not null ? editingFolder.ParentId : initialParentId;

        if (_editingFolder is null)
        {
            Title = "Nova Pasta";
            TxtHeader.Text = "📁 Criar Nova Pasta";
        }
        else
        {
            Title = $"Editar Pasta — {_editingFolder.Name}";
            TxtHeader.Text = "✏️ Renomear / Mover Pasta";
            TxtFolderName.Text = _editingFolder.Name;
        }

        Loaded += FolderDialog_Loaded;
    }

    private async void FolderDialog_Loaded(object sender, RoutedEventArgs e)
    {
        var options = await _noteService.GetFolderTreeOptionsAsync(_userId, excludeFolderId: _editingFolder?.Id);
        CboParentFolder.ItemsSource = options;
        CboParentFolder.SelectedItem = options.FirstOrDefault(o => o.FolderId == _initialParentId) ?? options.FirstOrDefault();
        TxtFolderName.Focus();
        TxtFolderName.SelectAll();
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        TxtError.Visibility = Visibility.Collapsed;
        var selectedParent = (CboParentFolder.SelectedItem as FolderOptionDto)?.FolderId;

        BtnSave.IsEnabled = false;
        try
        {
            var result = _editingFolder is null
                ? await _noteService.CreateFolderAsync(_userId, TxtFolderName.Text, selectedParent)
                : await _noteService.UpdateFolderAsync(_userId, _editingFolder.Id, TxtFolderName.Text, selectedParent);

            if (!result.Success || result.Value is null)
            {
                TxtError.Text = result.Message;
                TxtError.Visibility = Visibility.Visible;
                return;
            }

            SavedFolder = result.Value;
            DialogResult = true;
            Close();
        }
        finally
        {
            BtnSave.IsEnabled = true;
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
