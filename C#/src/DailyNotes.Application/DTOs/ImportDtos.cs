namespace DailyNotes.Application.DTOs;

public sealed record DocumentReadResultDto(
    string Content,
    string FormatOrEncoding,
    string FormattingJson);

public sealed record ImportItemResultDto(
    string Status, // "imported" | "skipped" | "error"
    string Filename,
    string FilePath,
    string TargetDescription,
    string Message,
    long? NoteId = null,
    string? EntryDateIso = null);

public sealed record ImportProgressDto(
    int CurrentIndex,
    int TotalFiles,
    string CurrentFilename);

public sealed record ImportBatchResultDto(
    int Total,
    int Imported,
    int Skipped,
    int Errors,
    string TargetSummary,
    long? LastNoteId,
    IReadOnlyList<ImportItemResultDto> Details);

public sealed record LastImportInfoDto(
    string Filename,
    string FilePath,
    string TargetType,
    long? FolderId,
    string FolderName,
    long? NoteId,
    string EntryDateIso,
    string DateBr,
    string ImportedAt);
