using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.RichEditor;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;
using DailyNotes.Infrastructure.Persistence;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Infrastructure.Backup;

/// <summary>
/// Motor de Backup Incremental em 2 fases + Retenção Semanal + Restauração WAL-Safe
/// + Exportação em lote TXT, 100% interoperável com o formato <c>.backup_manifest.json</c> do Python
/// e aprimorado para preservar imagens referenciadas por TODOS os backups retidos na janela de 7 dias.
/// </summary>
public sealed partial class BackupService : IBackupService
{
    public const int DefaultRetentionDays = 7;
    public const string ManifestFilename = ".backup_manifest.json";

    private static readonly string[] WeekdaysPt =
    [
        "Domingo", "Segunda-feira", "Terça-feira", "Quarta-feira",
        "Quinta-feira", "Sexta-feira", "Sábado"
    ];

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly IAppPaths _paths;
    private readonly ISqliteConnectionFactory _connectionFactory;
    private readonly IDatabaseInitializer _dbInitializer;
    private readonly IImageService _imageService;
    private readonly ILogger<BackupService> _logger;

    private sealed class BackupManifestDto
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("completed")] public bool Completed { get; set; } = true;
        [JsonPropertyName("backup_file")] public string BackupFile { get; set; } = string.Empty;
        [JsonPropertyName("updated_at")] public string UpdatedAt { get; set; } = string.Empty;
        [JsonPropertyName("files")] public Dictionary<string, BackupManifestFileEntry> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class BackupManifestFileEntry
    {
        [JsonPropertyName("relative_path")] public string RelativePath { get; set; } = string.Empty;
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("mtime_ns")] public long MtimeNs { get; set; }
        [JsonPropertyName("sha256")] public string Sha256 { get; set; } = string.Empty;
    }

    public BackupService(
        IAppPaths paths,
        ISqliteConnectionFactory connectionFactory,
        IDatabaseInitializer dbInitializer,
        IImageService imageService,
        ILogger<BackupService> logger)
    {
        _paths = paths;
        _connectionFactory = connectionFactory;
        _dbInitializer = dbInitializer;
        _imageService = imageService;
        _logger = logger;
    }

    public async Task<BackupSettings> GetAutoBackupSettingsAsync(CancellationToken ct = default)
    {
        var defaultDir = Path.Combine(_paths.DataDirectory, "backups");
        var defaults = new BackupSettings
        {
            Id = 1,
            Enabled = false,
            TargetDir = defaultDir,
            ScheduleDate = DateFormatterBr.TodayIso(),
            ScheduleTime = "18:00",
            RepeatDaily = true,
            RetentionDays = DefaultRetentionDays
        };

        try
        {
            await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
            var row = await conn.QuerySingleOrDefaultAsync<BackupSettings>(new CommandDefinition(
                """
                SELECT id AS Id,
                       enabled AS Enabled,
                       COALESCE(target_dir, '') AS TargetDir,
                       COALESCE(schedule_date, '') AS ScheduleDate,
                       COALESCE(schedule_time, '18:00') AS ScheduleTime,
                       repeat_daily AS RepeatDaily,
                       COALESCE(retention_days, 7) AS RetentionDays,
                       COALESCE(last_run_at, '') AS LastRunAt,
                       COALESCE(last_backup_file, '') AS LastBackupFile,
                       COALESCE(updated_at, '') AS UpdatedAt
                FROM backup_settings
                WHERE id = 1
                """,
                cancellationToken: ct));

            if (row is null) return defaults;
            if (string.IsNullOrWhiteSpace(row.TargetDir)) row.TargetDir = defaultDir;
            if (string.IsNullOrWhiteSpace(row.ScheduleDate)) row.ScheduleDate = DateFormatterBr.TodayIso();
            if (string.IsNullOrWhiteSpace(row.ScheduleTime)) row.ScheduleTime = "18:00";
            row.RetentionDays = Math.Max(1, row.RetentionDays <= 0 ? DefaultRetentionDays : row.RetentionDays);
            return row;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao ler backup_settings; retornando padrão.");
            return defaults;
        }
    }

    public async Task<OperationResult<BackupSettings>> SaveAutoBackupSettingsAsync(
        bool enabled,
        string targetDir,
        string scheduleDateIso,
        string scheduleTimeHm,
        bool repeatDaily = true,
        int retentionDays = DefaultRetentionDays,
        CancellationToken ct = default)
    {
        var cleanDir = (targetDir ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanDir))
        {
            return OperationResult<BackupSettings>.Fail("Informe a pasta onde os backups serão salvos.");
        }

        try
        {
            Directory.CreateDirectory(cleanDir);
        }
        catch (Exception ex)
        {
            return OperationResult<BackupSettings>.Fail($"Não foi possível acessar ou criar a pasta de destino:\n{ex.Message}");
        }

        var (okTime, normTime) = TaskService.ValidateOptionalTimeHm(scheduleTimeHm, "18:00");
        if (!okTime) return OperationResult<BackupSettings>.Fail(normTime);

        var (okDate, normDate) = TaskService.ValidateOptionalDateIso(scheduleDateIso, "Data inicial do backup");
        if (!okDate) return OperationResult<BackupSettings>.Fail(normDate);
        if (string.IsNullOrEmpty(normDate)) normDate = DateFormatterBr.TodayIso();

        var safeRetention = Math.Clamp(retentionDays <= 0 ? DefaultRetentionDays : retentionDays, 1, 90);
        var nowTs = DateFormatterBr.CurrentTimestamp();

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var exists = await conn.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT 1 FROM backup_settings WHERE id = 1", cancellationToken: ct));

        if (exists.HasValue)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE backup_settings
                SET enabled = @Enabled, target_dir = @TargetDir, schedule_date = @ScheduleDate,
                    schedule_time = @ScheduleTime, repeat_daily = @RepeatDaily,
                    retention_days = @RetentionDays, updated_at = @UpdatedAt
                WHERE id = 1
                """,
                new
                {
                    Enabled = enabled ? 1 : 0,
                    TargetDir = cleanDir,
                    ScheduleDate = normDate,
                    ScheduleTime = normTime,
                    RepeatDaily = repeatDaily ? 1 : 0,
                    RetentionDays = safeRetention,
                    UpdatedAt = nowTs
                },
                cancellationToken: ct));
        }
        else
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO backup_settings (
                    id, enabled, target_dir, schedule_date, schedule_time,
                    repeat_daily, retention_days, last_run_at, last_backup_file, updated_at
                )
                VALUES (1, @Enabled, @TargetDir, @ScheduleDate, @ScheduleTime, @RepeatDaily, @RetentionDays, '', '', @UpdatedAt)
                """,
                new
                {
                    Enabled = enabled ? 1 : 0,
                    TargetDir = cleanDir,
                    ScheduleDate = normDate,
                    ScheduleTime = normTime,
                    RepeatDaily = repeatDaily ? 1 : 0,
                    RetentionDays = safeRetention,
                    UpdatedAt = nowTs
                },
                cancellationToken: ct));
        }

        CleanupOldBackups(cleanDir, safeRetention);
        var saved = await GetAutoBackupSettingsAsync(ct);
        var stateTxt = enabled ? "ATIVADO" : "DESATIVADO";
        return OperationResult<BackupSettings>.Ok(
            saved,
            $"Backup automático ({stateTxt}) salvo com sucesso! Retenção configurada: últimos {safeRetention} dia(s).");
    }

    public static bool IsManagedBackupFilename(string filename) =>
        filename.StartsWith("backup_diario", StringComparison.OrdinalIgnoreCase) &&
        filename.EndsWith(".db", StringComparison.OrdinalIgnoreCase);

    public static DateTime ExtractBackupDateTime(string filePath)
    {
        var name = Path.GetFileName(filePath);
        var match = BackupDateTimeRegex().Match(name);
        if (match.Success)
        {
            var datePart = match.Groups[1].Value;
            var timePart = match.Groups[2].Success ? match.Groups[2].Value : "000000";
            if (DateTime.TryParseExact(
                    $"{datePart}_{timePart}",
                    "yyyyMMdd_HHmmss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var dt))
            {
                return dt;
            }
        }

        return File.Exists(filePath) ? File.GetLastWriteTime(filePath) : DateTime.Now;
    }

    public IReadOnlyList<BackupFileItemDto> ListManagedBackups(string targetDir)
    {
        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir)) return [];

        var items = new List<BackupFileItemDto>();
        foreach (var file in Directory.EnumerateFiles(targetDir))
        {
            var name = Path.GetFileName(file);
            if (!IsManagedBackupFilename(name)) continue;

            var dt = ExtractBackupDateTime(file);
            var size = new FileInfo(file).Length;
            items.Add(new BackupFileItemDto(
                Filename: name,
                FullPath: Path.GetFullPath(file),
                GeneratedAt: dt,
                DateIso: dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                WeekdayPt: WeekdaysPt[(int)dt.DayOfWeek],
                SizeBytes: size));
        }

        return items
            .OrderByDescending(i => i.GeneratedAt)
            .ThenByDescending(i => i.Filename, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<string> CleanupOldBackups(
        string targetDir,
        int retentionDays = DefaultRetentionDays,
        DateTime? now = null,
        string? keepFile = null)
    {
        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir)) return [];

        var safeRetention = Math.Max(1, retentionDays);
        var refDate = DateOnly.FromDateTime(now ?? DateTime.Now);
        var oldestAllowed = refDate.AddDays(-(safeRetention - 1));
        var keepNorm = !string.IsNullOrWhiteSpace(keepFile) ? Path.GetFullPath(keepFile) : null;

        var backups = ListManagedBackups(targetDir).ToList();
        if (keepNorm is not null)
        {
            backups = backups
                .OrderByDescending(b => string.Equals(b.FullPath, keepNorm, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(b => b.GeneratedAt)
                .ThenByDescending(b => b.Filename, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var removed = new List<string>();
        var seenDates = new HashSet<DateOnly>();
        var keptCount = 0;

        foreach (var item in backups)
        {
            var fileDate = DateOnly.FromDateTime(item.GeneratedAt);
            var isKeep = keepNorm is not null && string.Equals(item.FullPath, keepNorm, StringComparison.OrdinalIgnoreCase);

            var shouldDelete = !isKeep &&
                               (fileDate < oldestAllowed || seenDates.Contains(fileDate) || keptCount >= safeRetention);

            if (shouldDelete)
            {
                try
                {
                    File.Delete(item.FullPath);
                    removed.Add(item.FullPath);
                    _logger.LogInformation("Backup antigo removido pela retenção de {Days}d: {File}", safeRetention, item.Filename);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Não foi possível remover backup antigo {File}.", item.FullPath);
                }
            }
            else
            {
                seenDates.Add(fileDate);
                keptCount++;
            }
        }

        return removed;
    }

    public async Task<OperationResult<BackupRunStatsDto>> CreateDatabaseBackupAsync(
        string destinationDbPath,
        int? retentionDaysOverride = null,
        DateTime? referenceNow = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(destinationDbPath))
        {
            return OperationResult<BackupRunStatsDto>.Fail("Caminho de destino do backup não informado.");
        }

        var destAbs = Path.GetFullPath(destinationDbPath);
        var destDir = Path.GetDirectoryName(destAbs)!;
        var backupImagesDir = Path.Combine(destDir, "images");
        var tmpDbPath = $"{destAbs}.tmp.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}";

        try
        {
            Directory.CreateDirectory(destDir);

            // FASE 1: Snapshot consistente WAL-safe via Online Backup API do SQLite
            await BackupSqliteDatabaseAsync(_paths.DatabasePath, tmpDbPath, ct);

            var snapshotRefs = await CollectImagePathsFromDatabaseAsync(tmpDbPath, ct);

            // FASE 2: Cópia incremental das imagens (somente novas ou modificadas; nada apagado ainda)
            var (newManifestFiles, copiedNew, copiedModified, skippedUnchanged) =
                await Task.Run(() => StageIncrementalImages(snapshotRefs, backupImagesDir, ct), ct);

            // FASE 3: Verificação de integridade + promoção atômica do .db e gravação do manifesto
            VerifyStagedImages(newManifestFiles, backupImagesDir);
            File.Move(tmpDbPath, destAbs, overwrite: true);

            if (newManifestFiles.Count > 0 || Directory.Exists(backupImagesDir))
            {
                WriteManifestAtomic(backupImagesDir, Path.GetFileName(destAbs), newManifestFiles);
            }

            // FASE 4: Se for backup gerenciado, rotaciona os .db primeiro e poda imagens preservando
            // a UNIÃO das imagens referenciadas por TODOS os .db mantidos na janela de retenção!
            var removedOldDbs = 0;
            var expectedSubpaths = new HashSet<string>(newManifestFiles.Keys, StringComparer.OrdinalIgnoreCase);

            if (IsManagedBackupFilename(Path.GetFileName(destAbs)))
            {
                var settings = await GetAutoBackupSettingsAsync(ct);
                var retention = retentionDaysOverride ?? settings.RetentionDays;
                var fileDt = referenceNow ?? ExtractBackupDateTime(destAbs);

                var prunedDbs = CleanupOldBackups(destDir, retention, fileDt, keepFile: destAbs);
                removedOldDbs = prunedDbs.Count;

                // Preserva as imagens referenciadas por qualquer backup retido na pasta (evita quebrar restauração de backups D-1..D-6!)
                var retainedDbs = ListManagedBackups(destDir);
                foreach (var retained in retainedDbs)
                {
                    if (string.Equals(retained.FullPath, destAbs, StringComparison.OrdinalIgnoreCase)) continue;
                    var refs = await CollectImagePathsFromDatabaseAsync(retained.FullPath, ct);
                    foreach (var r in refs)
                    {
                        var sub = RelativePathToSubpath(r);
                        if (!string.IsNullOrEmpty(sub)) expectedSubpaths.Add(sub);
                    }
                }
            }

            var removedDeleted = PruneUnreferencedBackupImages(expectedSubpaths, backupImagesDir);

            var stats = new BackupRunStatsDto(
                DestinationDbPath: destAbs,
                BackupImagesDir: backupImagesDir,
                CopiedNew: copiedNew,
                CopiedModified: copiedModified,
                SkippedUnchanged: skippedUnchanged,
                RemovedDeleted: removedDeleted,
                TotalImages: newManifestFiles.Count,
                RemovedOldDbFiles: removedOldDbs);

            var imgSummary = stats.TotalImages > 0 || stats.RemovedDeleted > 0
                ? $"\n\nImagens (incremental): {stats.CopiedNew} nova(s), {stats.CopiedModified} modificada(s), {stats.SkippedUnchanged} mantida(s), {stats.RemovedDeleted} removida(s)."
                : string.Empty;

            return OperationResult<BackupRunStatsDto>.Ok(
                stats,
                $"Backup realizado com sucesso em:\n{destAbs}{imgSummary}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro ao criar backup em {Dest}.", destAbs);
            TryDeleteFile(tmpDbPath);
            return OperationResult<BackupRunStatsDto>.Fail($"Falha ao realizar backup: {ex.Message}");
        }
    }

    public async Task<OperationResult<BackupRunStatsDto>?> CheckAndRunDueAutoBackupAsync(
        DateTime? now = null,
        CancellationToken ct = default)
    {
        var settings = await GetAutoBackupSettingsAsync(ct);
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.TargetDir)) return null;

        var refDt = now ?? DateTime.Now;
        var todayIso = refDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var nowHm = refDt.ToString("HH:mm", CultureInfo.InvariantCulture);

        // Verifica se já executou hoje
        if (!string.IsNullOrWhiteSpace(settings.LastRunAt) &&
            settings.LastRunAt.StartsWith(todayIso, StringComparison.Ordinal))
        {
            return null;
        }

        // Verifica se atingiu data/horário agendado
        if (string.CompareOrdinal(todayIso, settings.ScheduleDate) < 0) return null;
        if (!settings.RepeatDaily && !string.Equals(todayIso, settings.ScheduleDate, StringComparison.Ordinal)) return null;
        if (string.CompareOrdinal(nowHm, settings.ScheduleTime) < 0) return null;

        var fileName = $"backup_diario_auto_{refDt:yyyyMMdd_HHmmss}.db";
        var destPath = Path.Combine(settings.TargetDir, fileName);

        var res = await CreateDatabaseBackupAsync(destPath, settings.RetentionDays, refDt, ct);
        if (res.Success)
        {
            var nowTs = refDt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE backup_settings
                SET last_run_at = @LastRun, last_backup_file = @LastFile,
                    enabled = CASE WHEN repeat_daily = 0 THEN 0 ELSE enabled END,
                    updated_at = @LastRun
                WHERE id = 1
                """,
                new { LastRun = nowTs, LastFile = destPath },
                cancellationToken: ct));
        }

        return res;
    }

    public async Task<OperationResult<RestoreRunStatsDto>> RestoreDatabaseBackupAsync(
        string backupDbPath,
        string? backupImagesDir = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(backupDbPath) || !File.Exists(backupDbPath))
        {
            return OperationResult<RestoreRunStatsDto>.Fail("Arquivo de backup não encontrado.");
        }

        var backupAbs = Path.GetFullPath(backupDbPath);

        // 1. Valida estrutura mínima do arquivo SQLite
        try
        {
            await using var testConn = new SqliteConnection($"Data Source={backupAbs};Mode=ReadOnly;Pooling=False");
            await testConn.OpenAsync(ct);
            var tables = (await testConn.QueryAsync<string>(new CommandDefinition(
                "SELECT name FROM sqlite_master WHERE type='table' AND name IN ('users', 'diaries')",
                cancellationToken: ct))).ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (!tables.Contains("users") || !tables.Contains("diaries"))
            {
                return OperationResult<RestoreRunStatsDto>.Fail(
                    "O arquivo selecionado não é um backup válido do Anotações Inteligente (tabelas obrigatórias ausentes).");
            }
        }
        catch (Exception ex)
        {
            return OperationResult<RestoreRunStatsDto>.Fail($"Arquivo corrompido ou formato SQLite inválido: {ex.Message}");
        }

        // 2. Pré-verificação das imagens referenciadas pelo backup
        var bkpDir = Path.GetDirectoryName(backupAbs)!;
        var srcImagesDir = !string.IsNullOrWhiteSpace(backupImagesDir)
            ? Path.GetFullPath(backupImagesDir)
            : Path.Combine(bkpDir, "images");

        var backupRefs = await CollectImagePathsFromDatabaseAsync(backupAbs, ct);
        var missing = new List<string>();
        foreach (var relPath in backupRefs.OrderBy(r => r, StringComparer.OrdinalIgnoreCase))
        {
            var srcAbs = ResolveUnderDir(srcImagesDir, relPath);
            if (string.IsNullOrEmpty(srcAbs) || !File.Exists(srcAbs))
            {
                missing.Add(relPath);
            }
        }

        if (missing.Count > 0)
        {
            var sample = string.Join("\n", missing.Take(5).Select(p => $"• {p}"));
            var extra = missing.Count > 5 ? $"\n... e mais {missing.Count - 5} imagem(ns)." : string.Empty;
            return OperationResult<RestoreRunStatsDto>.Fail(
                $"Não foi possível restaurar o backup porque imagens vinculadas estão ausentes em '{srcImagesDir}':\n\n{sample}{extra}");
        }

        // 3. Cópia preventiva WAL-safe do banco atual via SQLite Online Backup API
        string? safetyCopyPath = null;
        if (File.Exists(_paths.DatabasePath))
        {
            safetyCopyPath = $"{_paths.DatabasePath}.safety_{DateTime.Now:yyyyMMdd_HHmmss}.bak";
            try
            {
                await BackupSqliteDatabaseAsync(_paths.DatabasePath, safetyCopyPath, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Não foi possível gerar cópia preventiva antes da restauração.");
                safetyCopyPath = null;
            }
        }

        // 4. Restaura imagens preservando estrutura relativa YYYY/MM/... (sem apagar locais ainda)
        var restoredImages = 0;
        var skippedExisting = 0;
        try
        {
            if (backupRefs.Count > 0) Directory.CreateDirectory(_paths.ImagesDirectory);

            foreach (var relPath in backupRefs.OrderBy(r => r, StringComparer.OrdinalIgnoreCase))
            {
                var srcAbs = ResolveUnderDir(srcImagesDir, relPath)!;
                var destAbs = ResolveUnderDir(_paths.ImagesDirectory, relPath)
                              ?? throw new IOException($"Caminho de imagem inválido na restauração: {relPath}");

                var needCopy = true;
                if (File.Exists(destAbs) && new FileInfo(srcAbs).Length == new FileInfo(destAbs).Length)
                {
                    if (string.Equals(ComputeSha256File(srcAbs), ComputeSha256File(destAbs), StringComparison.OrdinalIgnoreCase))
                    {
                        needCopy = false;
                    }
                }

                if (needCopy)
                {
                    CopyFileAtomic(srcAbs, destAbs);
                    restoredImages++;
                }
                else
                {
                    skippedExisting++;
                }
            }

            // 5. Restauração atômica do SQLite via Online Backup API + migrações + reconstrução de vínculos
            await BackupSqliteDatabaseAsync(backupAbs, _paths.DatabasePath, ct);
            SqliteConnection.ClearAllPools();
            await _dbInitializer.InitializeAsync(ct);

            var removedObsolete = await _imageService.CleanupUnlinkedImagesAsync(ct);
            var stats = new RestoreRunStatsDto(
                RestoredFromPath: backupAbs,
                SafetyBackupPath: safetyCopyPath,
                RestoredImages: restoredImages,
                SkippedExistingImages: skippedExisting,
                TotalImages: backupRefs.Count,
                RemovedObsoleteImages: removedObsolete);

            var msg = backupRefs.Count > 0
                ? $"Banco de dados e {backupRefs.Count} imagem(ns) restaurados com sucesso! ({restoredImages} restaurada(s), {skippedExisting} já idêntica(s))."
                : "Banco de dados restaurado com sucesso!";

            return OperationResult<RestoreRunStatsDto>.Ok(stats, msg);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro durante a restauração do backup {Backup}.", backupAbs);
            return OperationResult<RestoreRunStatsDto>.Fail($"Erro ao restaurar banco de dados: {ex.Message}");
        }
    }

    public async Task<OperationResult<BatchExportResultDto>> ExportDiaryEntriesToFolderAsync(
        User requester,
        long targetUserId,
        string targetDirectory,
        CancellationToken ct = default)
    {
        if (requester.Id != targetUserId && !requester.CanViewOtherDiaries)
        {
            return OperationResult<BatchExportResultDto>.Fail("Você não tem permissão para exportar o diário deste usuário.");
        }

        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            return OperationResult<BatchExportResultDto>.Fail("Informe a pasta de destino para a exportação.");
        }

        Directory.CreateDirectory(targetDirectory);

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var entries = (await conn.QueryAsync<(string EntryDate, string Content)>(new CommandDefinition(
            """
            SELECT entry_date, COALESCE(content, '')
            FROM diaries
            WHERE user_id = @UserId AND content != ''
            ORDER BY entry_date ASC
            """,
            new { UserId = targetUserId },
            cancellationToken: ct))).ToList();

        var exported = 0;
        var errors = 0;
        foreach (var (entryDate, content) in entries)
        {
            ct.ThrowIfCancellationRequested();
            var parts = entryDate.Split('-');
            var fileName = parts.Length == 3
                ? $"{parts[2]} {parts[1]} {parts[0]}.txt"
                : $"{entryDate}.txt";

            try
            {
                await File.WriteAllTextAsync(Path.Combine(targetDirectory, fileName), content, Encoding.UTF8, ct);
                exported++;
            }
            catch
            {
                errors++;
            }
        }

        var summary = $"{exported} anotação(ões) do Diário exportada(s) em '{targetDirectory}'" +
                      (errors > 0 ? $" ({errors} erro(s))." : ".");
        return OperationResult<BatchExportResultDto>.Ok(
            new BatchExportResultDto(exported, errors, targetDirectory, summary),
            summary);
    }

    // =========================================================================
    // Helpers internos de Snapshot, Manifesto, SHA-256 e Poda Segura
    // =========================================================================

    private static async Task BackupSqliteDatabaseAsync(string sourceDbPath, string destinationDbPath, CancellationToken ct)
    {
        await Task.Run(() =>
        {
            using var source = new SqliteConnection($"Data Source={sourceDbPath};Mode=ReadOnly;Pooling=False");
            using var dest = new SqliteConnection($"Data Source={destinationDbPath};Mode=ReadWriteCreate;Pooling=False");
            source.Open();
            dest.Open();
            source.BackupDatabase(dest);
        }, ct);
    }

    private async Task<HashSet<string>> CollectImagePathsFromDatabaseAsync(string dbPath, CancellationToken ct)
    {
        var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(dbPath)) return refs;

        try
        {
            await using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
            await conn.OpenAsync(ct);

            var tables = (await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT name FROM sqlite_master WHERE type='table'", cancellationToken: ct)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (tables.Contains("note_images"))
            {
                var rels = await conn.QueryAsync<string>(new CommandDefinition(
                    "SELECT relative_path FROM note_images WHERE relative_path != ''", cancellationToken: ct));
                foreach (var r in rels)
                {
                    var norm = RichFormattingCodec.NormalizeRelativeImagePath(r);
                    if (!string.IsNullOrEmpty(norm)) refs.Add(norm);
                }
            }

            if (tables.Contains("diaries"))
            {
                var fmts = await conn.QueryAsync<string>(new CommandDefinition(
                    "SELECT formatting_json FROM diaries WHERE formatting_json LIKE '%images%'", cancellationToken: ct));
                foreach (var f in fmts)
                {
                    foreach (var p in RichFormattingCodec.ExtractImagePaths(f)) refs.Add(p);
                }
            }

            if (tables.Contains("notes"))
            {
                var fmts = await conn.QueryAsync<string>(new CommandDefinition(
                    "SELECT formatting_json FROM notes WHERE formatting_json LIKE '%images%'", cancellationToken: ct));
                foreach (var f in fmts)
                {
                    foreach (var p in RichFormattingCodec.ExtractImagePaths(f)) refs.Add(p);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Aviso ao coletar referências de imagem em {Db}.", dbPath);
        }

        return refs;
    }

    private (Dictionary<string, BackupManifestFileEntry> Files, int CopiedNew, int CopiedModified, int SkippedUnchanged)
        StageIncrementalImages(HashSet<string> snapshotRefs, string backupImagesDir, CancellationToken ct)
    {
        var prevManifest = LoadManifest(backupImagesDir);
        var newFiles = new Dictionary<string, BackupManifestFileEntry>(StringComparer.OrdinalIgnoreCase);
        int copiedNew = 0, copiedModified = 0, skippedUnchanged = 0;

        if (snapshotRefs.Count > 0) Directory.CreateDirectory(backupImagesDir);

        foreach (var relPath in snapshotRefs.OrderBy(r => r, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var srcAbs = ResolveUnderDir(_paths.ImagesDirectory, relPath);
            var destAbs = ResolveUnderDir(backupImagesDir, relPath);
            if (string.IsNullOrEmpty(srcAbs) || string.IsNullOrEmpty(destAbs) || !File.Exists(srcAbs))
            {
                _logger.LogWarning("Imagem referenciada não encontrada na origem: {RelPath}", relPath);
                continue;
            }

            var srcInfo = new FileInfo(srcAbs);
            var srcSize = srcInfo.Length;
            var srcMtimeNs = ToUnixTimeNanoseconds(srcInfo.LastWriteTimeUtc);
            var subpath = RelativePathToSubpath(relPath);

            string sha256;
            if (!File.Exists(destAbs))
            {
                CopyFileAtomic(srcAbs, destAbs);
                sha256 = ComputeSha256File(destAbs);
                copiedNew++;
            }
            else
            {
                var destInfo = new FileInfo(destAbs);
                var destSize = destInfo.Length;
                var destMtimeNs = ToUnixTimeNanoseconds(destInfo.LastWriteTimeUtc);
                prevManifest.TryGetValue(subpath, out var prevEntry);

                var unchanged = false;
                sha256 = string.Empty;

                if (srcSize == destSize)
                {
                    if (prevEntry is not null &&
                        prevEntry.Size == srcSize &&
                        prevEntry.MtimeNs == srcMtimeNs &&
                        destMtimeNs == srcMtimeNs &&
                        !string.IsNullOrWhiteSpace(prevEntry.Sha256))
                    {
                        unchanged = true;
                        sha256 = prevEntry.Sha256;
                    }
                    else
                    {
                        var srcHash = ComputeSha256File(srcAbs);
                        var destHash = ComputeSha256File(destAbs);
                        sha256 = srcHash;
                        unchanged = string.Equals(srcHash, destHash, StringComparison.OrdinalIgnoreCase);
                    }
                }

                if (unchanged)
                {
                    skippedUnchanged++;
                }
                else
                {
                    CopyFileAtomic(srcAbs, destAbs);
                    sha256 = ComputeSha256File(destAbs);
                    copiedModified++;
                }
            }

            var finalDestInfo = new FileInfo(destAbs);
            newFiles[subpath] = new BackupManifestFileEntry
            {
                RelativePath = relPath,
                Size = finalDestInfo.Length,
                MtimeNs = ToUnixTimeNanoseconds(finalDestInfo.LastWriteTimeUtc),
                Sha256 = sha256
            };
        }

        return (newFiles, copiedNew, copiedModified, skippedUnchanged);
    }

    private static void VerifyStagedImages(Dictionary<string, BackupManifestFileEntry> expected, string backupImagesDir)
    {
        foreach (var (subpath, meta) in expected)
        {
            var relPath = !string.IsNullOrWhiteSpace(meta.RelativePath) ? meta.RelativePath : $"images/{subpath}";
            var destAbs = ResolveUnderDir(backupImagesDir, relPath);
            if (string.IsNullOrEmpty(destAbs) || !File.Exists(destAbs))
            {
                throw new IOException($"Verificação do backup falhou: imagem ausente no destino ({relPath}).");
            }
            if (new FileInfo(destAbs).Length != meta.Size)
            {
                throw new IOException($"Verificação do backup falhou: tamanho divergente ({relPath}).");
            }
        }
    }

    private static int PruneUnreferencedBackupImages(HashSet<string> expectedSubpaths, string backupImagesDir)
    {
        if (!Directory.Exists(backupImagesDir)) return 0;

        var removed = 0;
        var baseAbs = Path.GetFullPath(backupImagesDir);

        foreach (var file in Directory.EnumerateFiles(baseAbs, "*", SearchOption.AllDirectories).ToList())
        {
            var fname = Path.GetFileName(file);
            if (string.Equals(fname, ManifestFilename, StringComparison.OrdinalIgnoreCase) ||
                fname.Contains(".tmp.", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var sub = Path.GetRelativePath(baseAbs, file).Replace('\\', '/');
            if (!expectedSubpaths.Contains(sub))
            {
                try
                {
                    File.Delete(file);
                    removed++;
                }
                catch
                {
                }
            }
        }

        RemoveEmptySubdirs(baseAbs);
        return removed;
    }

    private static void RemoveEmptySubdirs(string rootDir)
    {
        foreach (var dir in Directory.EnumerateDirectories(rootDir, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                }
            }
            catch
            {
            }
        }
    }

    private static Dictionary<string, BackupManifestFileEntry> LoadManifest(string backupImagesDir)
    {
        var path = Path.Combine(backupImagesDir, ManifestFilename);
        if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var dto = JsonSerializer.Deserialize<BackupManifestDto>(File.ReadAllText(path, Encoding.UTF8), ManifestJsonOptions);
            return dto?.Files ?? new(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void WriteManifestAtomic(string backupImagesDir, string backupDbFilename, Dictionary<string, BackupManifestFileEntry> files)
    {
        Directory.CreateDirectory(backupImagesDir);
        var manifestPath = Path.Combine(backupImagesDir, ManifestFilename);
        var tmpPath = $"{manifestPath}.tmp.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}";

        var dto = new BackupManifestDto
        {
            Version = 1,
            Completed = true,
            BackupFile = backupDbFilename,
            UpdatedAt = DateFormatterBr.CurrentTimestamp(),
            Files = files
        };

        try
        {
            var json = JsonSerializer.Serialize(dto, ManifestJsonOptions);
            File.WriteAllText(tmpPath, json, Encoding.UTF8);
            File.Move(tmpPath, manifestPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tmpPath);
        }
    }

    private static void CopyFileAtomic(string srcAbs, string destAbs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
        var tmpPath = $"{destAbs}.tmp.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}";
        try
        {
            File.Copy(srcAbs, tmpPath, overwrite: true);
            File.SetLastWriteTimeUtc(tmpPath, File.GetLastWriteTimeUtc(srcAbs));
            File.Move(tmpPath, destAbs, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tmpPath);
        }
    }

    private static string RelativePathToSubpath(string relPath)
    {
        var clean = RichFormattingCodec.NormalizeRelativeImagePath(relPath);
        return clean.StartsWith("images/", StringComparison.OrdinalIgnoreCase)
            ? clean["images/".Length..]
            : clean;
    }

    private static string? ResolveUnderDir(string baseImagesDir, string relPath)
    {
        var sub = RelativePathToSubpath(relPath);
        if (string.IsNullOrEmpty(sub)) return null;

        var baseFull = Path.GetFullPath(baseImagesDir);
        var candidate = Path.GetFullPath(Path.Combine(baseFull, sub.Replace('/', Path.DirectorySeparatorChar)));
        return candidate.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase) ? candidate : null;
    }

    private static string ComputeSha256File(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static long ToUnixTimeNanoseconds(DateTime utcTime) =>
        (utcTime.Ticks - DateTime.UnixEpoch.Ticks) * 100L;

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    [GeneratedRegex(@"(\d{8})(?:_(\d{6}))?")]
    private static partial Regex BackupDateTimeRegex();
}
