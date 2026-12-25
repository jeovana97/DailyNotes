using DailyNotes.Application.DTOs;
using DailyNotes.Desktop.Views.Dialogs;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Desktop.Services;

public interface IDialogService
{
    void ShowInfo(string title, string message);
    void ShowError(string title, string message);
    bool AskConfirmation(string title, string message);
    UnsavedChangesChoice AskUnsavedChanges(string message);

    Task<bool> ShowRegisterCpfDialogAsync(User user);
    Task<bool> ShowSelfPasswordChangeDialogAsync(User user);
    Task<User?> ShowSwitchUserDialogAsync(User currentUser);
    Task<bool> ShowCreateUserDialogAsync(User requester);
    Task<bool> ShowEditUserDialogAsync(User requester, User targetUser);
    Task<bool> ShowResetPasswordDialogAsync(User requester, User targetUser);

    string? PickColor(string initialHex, string label);
    string? PickProfilePhotoFile();
    string? PickSaveTxtFile(string defaultFileName);
    string? PickSaveCsvFile(string defaultFileName);
    string? PickSaveNoteFile(string defaultTitle);
    void OpenFolderInExplorer(string folderPath);
    void PrintPlainText(string title, string content);

    NoteFolder? ShowFolderDialog(long userId, long? initialParentId = null, NoteFolder? editingFolder = null);
    (bool Confirmed, long? TargetFolderId) ShowMoveNoteDialog(long userId, string noteTitle, long? currentFolderId);
    IgnoreSearchScopeChoice AskIgnoreSearchScope(string folderName, int subfolderCount, bool targetIgnoreState);
    NoteReaderOutcome ShowNoteReaderDialog(User requester, SearchResultItemDto item, string highlightQuery);

    TaskDetailDto? ShowTaskFormDialog(long userId, TaskDetailDto? editingDetail = null, string? initialDueDateIso = null);
    bool ShowTaskDetailDialog(long userId, long taskId);
    void ShowTaskHistoryDialog(TaskItem task);

    string[] PickImportFiles(bool forNotes);
    string? PickFolder(string title, string? initialDirectory = null);
    string? PickSaveBackupDbFile(string defaultFileName, string? initialDirectory = null);
    string? PickOpenBackupDbFile(string? initialDirectory = null);
    void OpenUrlInBrowser(string url);

    void ShowCustomDictionaryDialog();
    void ShowShortcutsDialog();
    void ShowWhatsNewDialog();
    void ShowUpdateCheckDialog();
}
