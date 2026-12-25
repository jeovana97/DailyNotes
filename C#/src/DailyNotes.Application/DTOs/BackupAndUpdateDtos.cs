using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.DTOs;

public sealed record BackupFileItemDto(
    string Filename,
    string FullPath,
    DateTime GeneratedAt,
    string DateIso,
    string WeekdayPt,
    long SizeBytes)
{
    public string DateTimeDisplay => $"{GeneratedAt:dd/MM/yyyy HH:mm} ({WeekdayPt})";
    public string SizeDisplay => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / (1024.0 * 1024.0):F2} MB"
        : $"{Math.Max(1, SizeBytes / 1024.0):F0} KB";
}

public sealed record BackupRunStatsDto(
    string DestinationDbPath,
    string BackupImagesDir,
    int CopiedNew,
    int CopiedModified,
    int SkippedUnchanged,
    int RemovedDeleted,
    int TotalImages,
    int RemovedOldDbFiles);

public sealed record RestoreRunStatsDto(
    string RestoredFromPath,
    string? SafetyBackupPath,
    int RestoredImages,
    int SkippedExistingImages,
    int TotalImages,
    int RemovedObsoleteImages);

public sealed record BatchExportResultDto(
    int ExportedCount,
    int ErrorCount,
    string TargetDirectory,
    string SummaryMessage);

public sealed record UpdateCheckResultDto(
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseName,
    string ReleaseNotes,
    string HtmlUrl,
    string? DownloadUrl,
    string? AssetName,
    long AssetSizeBytes,
    string? ErrorMessage)
{
    public string AssetSizeDisplay => AssetSizeBytes >= 1024 * 1024
        ? $"{AssetSizeBytes / (1024.0 * 1024.0):F1} MB"
        : AssetSizeBytes > 0 ? $"{AssetSizeBytes / 1024.0:F0} KB" : string.Empty;
}
