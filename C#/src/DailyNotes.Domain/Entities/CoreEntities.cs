namespace DailyNotes.Domain.Entities;

public sealed class DiaryEntry
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public string EntryDate { get; set; } = string.Empty; // YYYY-MM-DD
    public string Content { get; set; } = string.Empty;
    public string ContentNormalized { get; set; } = string.Empty;
    public string FormattingJson { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? AuthorName { get; set; }
    public string? AuthorUsername { get; set; }
}

public sealed class NoteFolder
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public long? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string NameNormalized { get; set; } = string.Empty;
    public bool IgnoreInSearch { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

public sealed class NoteItem
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public long? FolderId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string TitleNormalized { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string ContentNormalized { get; set; } = string.Empty;
    public string FormattingJson { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? FolderName { get; set; }
}

public sealed class NoteImage
{
    public long Id { get; set; }
    public string RelativePath { get; set; } = string.Empty;
    public string OriginalName { get; set; } = string.Empty;
    public string FileHash { get; set; } = string.Empty;
    public string MimeType { get; set; } = "image/png";
    public long FileSize { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed class NoteImageLink
{
    public long Id { get; set; }
    public long ImageId { get; set; }
    public string OwnerType { get; set; } = string.Empty; // "diary" ou "note"
    public long OwnerId { get; set; }
    public string PositionIndex { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed class TaskItem
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string TitleNormalized { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string DescriptionNormalized { get; set; } = string.Empty;
    public string StartDate { get; set; } = string.Empty;
    public string DueDate { get; set; } = string.Empty;
    public string DueTime { get; set; } = string.Empty;
    public string Priority { get; set; } = "media";
    public string Status { get; set; } = "pendente";
    public string Category { get; set; } = string.Empty;
    public string CategoryNormalized { get; set; } = string.Empty;
    public bool ReminderEnabled { get; set; }
    public string? CompletedAt { get; set; }
    public long? LegacyScheduleId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;

    // Campos auxiliares de consulta
    public string LastUpdateNote { get; set; } = string.Empty;
    public string LastUpdateAt { get; set; } = string.Empty;
    public int HistoryCount { get; set; }
    public int ActiveRemindersCount { get; set; }
}

public sealed class TaskHistoryEntry
{
    public long Id { get; set; }
    public long TaskId { get; set; }
    public string StatusAtTime { get; set; } = "pendente";
    public string Note { get; set; } = string.Empty;
    public string NoteNormalized { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed class TaskReminder
{
    public long Id { get; set; }
    public long TaskId { get; set; }
    public string ReminderType { get; set; } = "custom";
    public string RemindDate { get; set; } = string.Empty;
    public string RemindTime { get; set; } = "09:00";
    public int AdvanceMinutes { get; set; }
    public string RepeatInterval { get; set; } = "none";
    public bool IsActive { get; set; } = true;
    public bool IsSent { get; set; }
    public string? LastNotifiedDate { get; set; }
    public string? NotifiedAt { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

public sealed class LegacySchedule
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string TitleNormalized { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string ScheduleDate { get; set; } = string.Empty;
    public string ScheduleTime { get; set; } = "09:00";
    public string Status { get; set; } = "pendente";
    public string Priority { get; set; } = "normal";
    public string RepeatInterval { get; set; } = "none";
    public string? NotifiedAt { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

public sealed class LoginCredentials
{
    public long Id { get; set; } = 1;
    public bool RememberEnabled { get; set; }
    public string Username { get; set; } = string.Empty;
    public string PasswordProtected { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

public sealed class PasswordRecoveryAttempt
{
    public string AttemptKey { get; set; } = string.Empty;
    public int FailedCount { get; set; }
    public double FirstFailedAt { get; set; }
    public double LockedUntil { get; set; }
    public string UpdatedAt { get; set; } = string.Empty;
}

public sealed class BackupSettings
{
    public long Id { get; set; } = 1;
    public bool Enabled { get; set; }
    public string TargetDir { get; set; } = string.Empty;
    public string ScheduleDate { get; set; } = string.Empty;
    public string ScheduleTime { get; set; } = "18:00";
    public bool RepeatDaily { get; set; } = true;
    public int RetentionDays { get; set; } = 7;
    public string LastRunAt { get; set; } = string.Empty;
    public string LastBackupFile { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

public sealed class ImportHistoryEntry
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public string Filename { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string EntryDate { get; set; } = string.Empty;
    public string TargetType { get; set; } = "note";
    public long? FolderId { get; set; }
    public string FolderName { get; set; } = string.Empty;
    public long? NoteId { get; set; }
    public string ImportedAt { get; set; } = string.Empty;
}

public sealed class CustomDictionaryWord
{
    public long Id { get; set; }
    public string Word { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}
