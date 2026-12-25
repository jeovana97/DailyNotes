using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Services;

public interface IBackupService
{
    Task<BackupSettings> GetAutoBackupSettingsAsync(CancellationToken ct = default);

    Task<OperationResult<BackupSettings>> SaveAutoBackupSettingsAsync(
        bool enabled,
        string targetDir,
        string scheduleDateIso,
        string scheduleTimeHm,
        bool repeatDaily = true,
        int retentionDays = 7,
        CancellationToken ct = default);

    IReadOnlyList<BackupFileItemDto> ListManagedBackups(string targetDir);

    Task<OperationResult<BackupRunStatsDto>> CreateDatabaseBackupAsync(
        string destinationDbPath,
        int? retentionDaysOverride = null,
        DateTime? referenceNow = null,
        CancellationToken ct = default);

    Task<OperationResult<BackupRunStatsDto>?> CheckAndRunDueAutoBackupAsync(
        DateTime? now = null,
        CancellationToken ct = default);

    Task<OperationResult<RestoreRunStatsDto>> RestoreDatabaseBackupAsync(
        string backupDbPath,
        string? backupImagesDir = null,
        CancellationToken ct = default);

    IReadOnlyList<string> CleanupOldBackups(
        string targetDir,
        int retentionDays = 7,
        DateTime? now = null,
        string? keepFile = null);

    Task<OperationResult<BatchExportResultDto>> ExportDiaryEntriesToFolderAsync(
        User requester,
        long targetUserId,
        string targetDirectory,
        CancellationToken ct = default);
}

public interface IUpdateService
{
    string CurrentVersion { get; }
    string ReleasesPageUrl { get; }

    Task<UpdateCheckResultDto> CheckForUpdatesAsync(CancellationToken ct = default);

    Task<OperationResult<string>> DownloadInstallerAsync(
        string downloadUrl,
        string destinationFilePath,
        IProgress<double>? progress = null,
        CancellationToken ct = default);
}
