using System.Diagnostics;
using System.IO;
using System.Windows;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.Views.Dialogs;
using DailyNotes.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace DailyNotes.Desktop.Services;

public sealed class WpfDialogService : IDialogService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IAuthenticationService _authService;
    private readonly INoteService _noteService;

    public WpfDialogService(
        IServiceProvider serviceProvider,
        IAuthenticationService authService,
        INoteService noteService)
    {
        _serviceProvider = serviceProvider;
        _authService = authService;
        _noteService = noteService;
    }

    private static Window? ActiveOwner =>
        System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
        ?? System.Windows.Application.Current?.MainWindow;

    public void ShowInfo(string title, string message) =>
        MessageBox.Show(ActiveOwner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public void ShowError(string title, string message) =>
        MessageBox.Show(ActiveOwner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public bool AskConfirmation(string title, string message) =>
        MessageBox.Show(ActiveOwner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public UnsavedChangesChoice AskUnsavedChanges(string message)
    {
        var dlg = new UnsavedChangesDialog(message) { Owner = ActiveOwner };
        dlg.ShowDialog();
        return dlg.Choice;
    }

    public Task<bool> ShowRegisterCpfDialogAsync(User user)
    {
        var dlg = new RegisterCpfDialog(_authService, user) { Owner = ActiveOwner };
        return Task.FromResult(dlg.ShowDialog() == true);
    }

    public Task<bool> ShowSelfPasswordChangeDialogAsync(User user)
    {
        var dlg = new SelfPasswordChangeDialog(_authService, user) { Owner = ActiveOwner };
        var ok = dlg.ShowDialog() == true;
        if (ok) ShowInfo("Senha Atualizada", "Sua senha foi alterada com sucesso!");
        return Task.FromResult(ok);
    }

    public Task<User?> ShowSwitchUserDialogAsync(User currentUser)
    {
        var dlg = new SwitchUserDialog(_authService) { Owner = ActiveOwner };
        return Task.FromResult(dlg.ShowDialog() == true ? dlg.AuthenticatedUser : null);
    }

    public Task<bool> ShowCreateUserDialogAsync(User requester)
    {
        var dlg = new UserFormDialog(_authService, requester) { Owner = ActiveOwner };
        return Task.FromResult(dlg.ShowDialog() == true);
    }

    public Task<bool> ShowEditUserDialogAsync(User requester, User targetUser)
    {
        var dlg = new UserFormDialog(_authService, requester, targetUser) { Owner = ActiveOwner };
        return Task.FromResult(dlg.ShowDialog() == true);
    }

    public Task<bool> ShowResetPasswordDialogAsync(User requester, User targetUser)
    {
        var dlg = new ResetPasswordDialog(_authService, requester, targetUser) { Owner = ActiveOwner };
        var ok = dlg.ShowDialog() == true;
        if (ok) ShowInfo("Senha Redefinida", $"A senha de '{targetUser.Username}' foi redefinida com sucesso!");
        return Task.FromResult(ok);
    }

    public string? PickColor(string initialHex, string label)
    {
        var dlg = new ColorPickerDialog(initialHex, label) { Owner = ActiveOwner };
        return dlg.ShowDialog() == true ? dlg.SelectedHex : null;
    }

    public string? PickProfilePhotoFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Selecionar Foto de Perfil",
            Filter = "Imagens (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png",
            CheckFileExists = true,
            Multiselect = false
        };

        return dlg.ShowDialog(ActiveOwner) == true ? dlg.FileName : null;
    }

    public string? PickSaveTxtFile(string defaultFileName)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Exportar Anotação para TXT",
            Filter = "Arquivo de Texto (*.txt)|*.txt",
            FileName = defaultFileName,
            DefaultExt = ".txt",
            AddExtension = true
        };

        return dlg.ShowDialog(ActiveOwner) == true ? dlg.FileName : null;
    }

    public string? PickSaveCsvFile(string defaultFileName)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Exportar Resultados da Pesquisa (CSV)",
            Filter = "Planilha CSV (*.csv)|*.csv",
            FileName = defaultFileName,
            DefaultExt = ".csv",
            AddExtension = true
        };

        return dlg.ShowDialog(ActiveOwner) == true ? dlg.FileName : null;
    }

    public void OpenFolderInExplorer(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{folderPath}\"",
            UseShellExecute = true
        });
    }

    public string? PickSaveNoteFile(string defaultTitle)
    {
        var safe = string.Concat((defaultTitle ?? "nota").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dlg = new SaveFileDialog
        {
            Title = "Exportar Nota",
            Filter = "Texto (*.txt)|*.txt|SQL (*.sql)|*.sql|XML (*.xml)|*.xml|Script Batch (*.bat)|*.bat|Todos (*.*)|*.*",
            FileName = safe,
            DefaultExt = ".txt",
            AddExtension = true
        };

        return dlg.ShowDialog(ActiveOwner) == true ? dlg.FileName : null;
    }

    public NoteFolder? ShowFolderDialog(long userId, long? initialParentId = null, NoteFolder? editingFolder = null)
    {
        var dlg = new FolderDialog(_noteService, userId, initialParentId, editingFolder) { Owner = ActiveOwner };
        return dlg.ShowDialog() == true ? dlg.SavedFolder : null;
    }

    public (bool Confirmed, long? TargetFolderId) ShowMoveNoteDialog(long userId, string noteTitle, long? currentFolderId)
    {
        var dlg = new MoveNoteDialog(_noteService, userId, noteTitle, currentFolderId) { Owner = ActiveOwner };
        return dlg.ShowDialog() == true ? (true, dlg.SelectedFolderId) : (false, null);
    }

    public IgnoreSearchScopeChoice AskIgnoreSearchScope(string folderName, int subfolderCount, bool targetIgnoreState)
    {
        var dlg = new IgnoreSearchScopeDialog(folderName, subfolderCount, targetIgnoreState) { Owner = ActiveOwner };
        dlg.ShowDialog();
        return dlg.Choice;
    }

    public NoteReaderOutcome ShowNoteReaderDialog(User requester, SearchResultItemDto item, string highlightQuery)
    {
        var dlg = new NoteReaderDialog(
            requester,
            item,
            highlightQuery,
            _serviceProvider.GetRequiredService<IDiaryService>(),
            _noteService,
            _serviceProvider.GetRequiredService<IImageService>(),
            _serviceProvider.GetRequiredService<IRichClipboardService>(),
            _serviceProvider.GetRequiredService<ISpellCheckService>(),
            _serviceProvider.GetRequiredService<ImageThumbnailCache>(),
            _serviceProvider.GetRequiredService<IThemeManager>(),
            this,
            _serviceProvider.GetRequiredService<IAppPaths>())
        {
            Owner = ActiveOwner
        };

        dlg.ShowDialog();
        return dlg.Outcome;
    }

    public TaskDetailDto? ShowTaskFormDialog(long userId, TaskDetailDto? editingDetail = null, string? initialDueDateIso = null)
    {
        var taskService = _serviceProvider.GetRequiredService<ITaskService>();
        var dlg = new TaskFormDialog(taskService, userId, editingDetail, initialDueDateIso) { Owner = ActiveOwner };
        return dlg.ShowDialog() == true ? dlg.SavedDetail : null;
    }

    public bool ShowTaskDetailDialog(long userId, long taskId)
    {
        var taskService = _serviceProvider.GetRequiredService<ITaskService>();
        var reminderService = _serviceProvider.GetRequiredService<ITaskReminderService>();
        var dlg = new TaskDetailDialog(taskService, reminderService, this, userId, taskId) { Owner = ActiveOwner };
        dlg.ShowDialog();
        return dlg.WasChanged;
    }

    public void ShowTaskHistoryDialog(TaskItem task)
    {
        var taskService = _serviceProvider.GetRequiredService<ITaskService>();
        var dlg = new TaskHistoryDialog(taskService, task) { Owner = ActiveOwner };
        dlg.ShowDialog();
    }

    public string[] PickImportFiles(bool forNotes)
    {
        var dlg = new OpenFileDialog
        {
            Title = forNotes ? "Selecionar Documentos para Notas & Pastas" : "Selecionar Arquivos Datados para o Diário",
            Filter = forNotes
                ? "Documentos suportados (*.txt;*.docx;*.doc;*.sql;*.xml;*.bat)|*.txt;*.docx;*.doc;*.sql;*.xml;*.bat|Todos (*.*)|*.*"
                : "Documentos suportados (*.txt;*.docx;*.doc)|*.txt;*.docx;*.doc|Todos (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };

        return dlg.ShowDialog(ActiveOwner) == true ? dlg.FileNames : [];
    }

    public string? PickFolder(string title, string? initialDirectory = null)
    {
        var dlg = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dlg.InitialDirectory = initialDirectory;
        }

        return dlg.ShowDialog(ActiveOwner) == true ? dlg.FolderName : null;
    }

    public string? PickSaveBackupDbFile(string defaultFileName, string? initialDirectory = null)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Salvar Backup do Banco de Dados (.db + imagens)",
            Filter = "Banco SQLite (*.db)|*.db",
            FileName = defaultFileName,
            DefaultExt = ".db",
            AddExtension = true
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dlg.InitialDirectory = initialDirectory;
        }

        return dlg.ShowDialog(ActiveOwner) == true ? dlg.FileName : null;
    }

    public string? PickOpenBackupDbFile(string? initialDirectory = null)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Selecionar Arquivo de Backup (.db) para Restaurar",
            Filter = "Banco SQLite (*.db)|*.db|Todos (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dlg.InitialDirectory = initialDirectory;
        }

        return dlg.ShowDialog(ActiveOwner) == true ? dlg.FileName : null;
    }

    public void OpenUrlInBrowser(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError("Abrir Navegador", $"Não foi possível abrir o endereço:\n{ex.Message}");
        }
    }

    public void ShowCustomDictionaryDialog()
    {
        var repo = _serviceProvider.GetRequiredService<ICustomDictionaryRepository>();
        var spell = _serviceProvider.GetRequiredService<ISpellCheckService>();
        var dlg = new CustomDictionaryDialog(repo, spell) { Owner = ActiveOwner };
        dlg.ShowDialog();
    }

    public void ShowShortcutsDialog()
    {
        var dlg = new ShortcutsDialog { Owner = ActiveOwner };
        dlg.ShowDialog();
    }

    public void ShowWhatsNewDialog()
    {
        var paths = _serviceProvider.GetRequiredService<IAppPaths>();
        var dlg = new WhatsNewDialog(paths) { Owner = ActiveOwner };
        dlg.ShowDialog();
    }

    public void ShowUpdateCheckDialog()
    {
        var upd = _serviceProvider.GetRequiredService<IUpdateService>();
        var dlg = new UpdateCheckDialog(upd, this) { Owner = ActiveOwner };
        dlg.ShowDialog();
    }

    public void PrintPlainText(string title, string content)
    {
        try
        {
            var safeName = string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var tmpPath = Path.Combine(Path.GetTempPath(), $"DailyNotes_Print_{safeName}.txt");
            File.WriteAllText(tmpPath, content, System.Text.Encoding.UTF8);

            Process.Start(new ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = $"/p \"{tmpPath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowError("Erro ao Imprimir", $"Não foi possível enviar o documento para impressão:\n{ex.Message}");
        }
    }
}
