using System.Security.Cryptography;
using DailyNotes.Application.RichEditor;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Infrastructure.Backup;

public sealed record TableMigrationAuditRow(
    string TableName,
    long SourceCount,
    long TargetCount,
    bool Matches);

public sealed record DatabaseMigrationReport(
    bool Success,
    string SourceDatabasePath,
    string BackupDirectory,
    string TargetRootDirectory,
    string TargetDatabasePath,
    bool BackupIntegrityOk,
    bool TargetIntegrityOk,
    int ForeignKeyViolations,
    int ImagesExpected,
    int ImagesCopiedAndVerified,
    IReadOnlyList<TableMigrationAuditRow> TableAudits,
    IReadOnlyList<string> Issues);

/// <summary>
/// Executa backup completo WAL-safe, validação de restaurabilidade, migração não destrutiva
/// de dados e imagens da versão anterior (Python) para a pasta de dados independente do C#
/// e auditoria tabela-a-tabela para detectar qualquer registro não migrado.
/// </summary>
public sealed class DatabaseMigrationTool
{
    private static readonly string[] AuditedTables =
    [
        "users",
        "diaries",
        "note_folders",
        "notes",
        "note_images",
        "note_image_links",
        "tarefas",
        "historico_tarefas",
        "lembretes_tarefas",
        "schedules",
        "import_history",
        "custom_dictionary",
        "CONFIGURACOES",
        "backup_settings",
        "login_credentials",
        "password_recovery_attempts"
    ];

    private readonly ILoggerFactory _loggerFactory;

    public DatabaseMigrationTool(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    public async Task<DatabaseMigrationReport> MigrateAndValidateAsync(
        string sourceDbPath,
        string sourceImagesDir,
        string backupDirectory,
        string targetRootDirectory,
        CancellationToken ct = default)
    {
        var issues = new List<string>();
        var srcDbAbs = Path.GetFullPath(sourceDbPath);
        var srcImgAbs = Path.GetFullPath(sourceImagesDir);
        var backupDirAbs = Path.GetFullPath(backupDirectory);
        var targetRootAbs = Path.GetFullPath(targetRootDirectory);
        var targetDataDir = Path.Combine(targetRootAbs, "data");
        var targetDbPath = Path.Combine(targetDataDir, "diario.db");
        var targetImagesDir = Path.Combine(targetRootAbs, "images");
        var targetLogsDir = Path.Combine(targetRootAbs, "logs");

        if (!File.Exists(srcDbAbs))
        {
            return new DatabaseMigrationReport(
                false, srcDbAbs, backupDirAbs, targetRootAbs, targetDbPath,
                false, false, 0, 0, 0, [], [$"Banco de origem não encontrado: {srcDbAbs}"]);
        }

        // 1. Cria backup completo e isolado antes de qualquer operação no destino
        Directory.CreateDirectory(backupDirAbs);
        var backupDbPath = Path.Combine(backupDirAbs, "diario.db");
        var backupImagesDir = Path.Combine(backupDirAbs, "images");

        await CopySqliteSafelyReadOnlyAsync(srcDbAbs, backupDbPath, ct);
        var (backupOk, backupFks) = await CheckSqliteIntegrityAsync(backupDbPath, ct);
        if (!backupOk || backupFks > 0)
        {
            issues.Add($"Falha na integridade do backup pré-migração (integrity={backupOk}, fkErrors={backupFks}).");
            return new DatabaseMigrationReport(
                false, srcDbAbs, backupDirAbs, targetRootAbs, targetDbPath,
                backupOk, false, backupFks, 0, 0, [], issues);
        }

        // Coleta todas as imagens referenciadas a partir do snapshot de backup (nunca trava a origem)
        var referencedImages = await CollectReferencedImagesAsync(backupDbPath, ct);
        var backupImgVerified = CopyAndVerifyImages(srcImgAbs, backupImagesDir, referencedImages, issues, "backup");

        // 2. Migra de forma não destrutiva para o diretório de produção independente
        Directory.CreateDirectory(targetDataDir);
        Directory.CreateDirectory(targetImagesDir);
        Directory.CreateDirectory(targetLogsDir);

        var tmpTargetDb = $"{targetDbPath}.migrating.{Environment.ProcessId}";
        try
        {
            await CopySqliteSafelyReadOnlyAsync(backupDbPath, tmpTargetDb, ct);
            SqliteConnection.ClearAllPools();
            File.Move(tmpTargetDb, targetDbPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpTargetDb))
            {
                try { File.Delete(tmpTargetDb); } catch { }
            }
        }

        var targetImgVerified = CopyAndVerifyImages(backupImagesDir, targetImagesDir, referencedImages, issues, "destino");

        // 3. Executa DatabaseInitializer C# (colunas incrementais + FTS5 Trigram incremental, sem destruir dados)
        var targetPaths = AppPaths.ForCustomDatabase(targetDbPath, isDevMode: false);
        var factory = new SqliteConnectionFactory(targetPaths);
        var initializer = new DatabaseInitializer(factory, _loggerFactory.CreateLogger<DatabaseInitializer>());
        await initializer.InitializeAsync(ct);

        SqliteConnection.ClearAllPools();

        // 4. Valida integridade física, FKs, FTS5 e compara tabela-a-tabela com o snapshot de origem
        var (targetOk, targetFks) = await CheckSqliteIntegrityAsync(targetDbPath, ct);
        if (!targetOk) issues.Add("PRAGMA integrity_check falhou no banco migrado.");
        if (targetFks > 0) issues.Add($"PRAGMA foreign_key_check encontrou {targetFks} violação(ões).");

        var tableAudits = await AuditTableCountsAsync(backupDbPath, targetDbPath, issues, ct);
        await VerifyFtsSynchronizationAsync(targetDbPath, issues, ct);

        if (backupImgVerified != referencedImages.Count)
        {
            issues.Add($"Imagens no backup divergem: esperadas {referencedImages.Count}, verificadas {backupImgVerified}.");
        }

        if (targetImgVerified != referencedImages.Count)
        {
            issues.Add($"Imagens no destino divergem: esperadas {referencedImages.Count}, verificadas {targetImgVerified}.");
        }

        var success = backupOk && targetOk && targetFks == 0 && issues.Count == 0;
        return new DatabaseMigrationReport(
            success,
            srcDbAbs,
            backupDirAbs,
            targetRootAbs,
            targetDbPath,
            backupOk,
            targetOk,
            targetFks,
            referencedImages.Count,
            targetImgVerified,
            tableAudits,
            issues);
    }

    private static async Task CopySqliteSafelyReadOnlyAsync(string sourceDbPath, string destDbPath, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destDbPath)!);

        // Tenta Online Backup API primeiro; em pastas protegidas (ex.: Program Files sem permissão de criar -shm)
        // faz fallback seguro para cópia binária + validação imediata via SQLite.
        try
        {
            await Task.Run(() =>
            {
                using var source = new SqliteConnection($"Data Source={sourceDbPath};Mode=ReadOnly;Pooling=False");
                using var dest = new SqliteConnection($"Data Source={destDbPath};Mode=ReadWriteCreate;Pooling=False");
                source.Open();
                dest.Open();
                source.BackupDatabase(dest);
            }, ct);
        }
        catch (SqliteException)
        {
            await Task.Run(() =>
            {
                var tmpCopy = $"{destDbPath}.raw.{Environment.ProcessId}";
                try
                {
                    using (var inFs = new FileStream(sourceDbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var outFs = new FileStream(tmpCopy, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        inFs.CopyTo(outFs);
                    }

                    // Normaliza via Online Backup API em pasta gravável para garantir cabeçalho limpo
                    using (var srcConn = new SqliteConnection($"Data Source={tmpCopy};Mode=ReadOnly;Pooling=False"))
                    using (var dstConn = new SqliteConnection($"Data Source={destDbPath};Mode=ReadWriteCreate;Pooling=False"))
                    {
                        srcConn.Open();
                        dstConn.Open();
                        srcConn.BackupDatabase(dstConn);
                    }
                }
                finally
                {
                    SqliteConnection.ClearAllPools();
                    if (File.Exists(tmpCopy))
                    {
                        try { File.Delete(tmpCopy); } catch { }
                    }
                }
            }, ct);
        }
    }

    private static async Task<(bool IntegrityOk, int ForeignKeyViolations)> CheckSqliteIntegrityAsync(string dbPath, CancellationToken ct)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        await conn.OpenAsync(ct);

        var integrity = await conn.ExecuteScalarAsync<string>(new CommandDefinition("PRAGMA integrity_check;", cancellationToken: ct));
        var fkRows = (await conn.QueryAsync(new CommandDefinition("PRAGMA foreign_key_check;", cancellationToken: ct))).ToList();
        return (string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase), fkRows.Count);
    }

    private static async Task<HashSet<string>> CollectReferencedImagesAsync(string dbPath, CancellationToken ct)
    {
        var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        await conn.OpenAsync(ct);

        var tables = (await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT name FROM sqlite_master WHERE type='table'", cancellationToken: ct)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (tables.Contains("note_images"))
        {
            foreach (var r in await conn.QueryAsync<string>(new CommandDefinition(
                         "SELECT relative_path FROM note_images WHERE relative_path != ''", cancellationToken: ct)))
            {
                var norm = RichFormattingCodec.NormalizeRelativeImagePath(r);
                if (!string.IsNullOrEmpty(norm)) refs.Add(norm);
            }
        }

        if (tables.Contains("diaries"))
        {
            foreach (var f in await conn.QueryAsync<string>(new CommandDefinition(
                         "SELECT formatting_json FROM diaries WHERE formatting_json LIKE '%images%'", cancellationToken: ct)))
            {
                foreach (var p in RichFormattingCodec.ExtractImagePaths(f)) refs.Add(p);
            }
        }

        if (tables.Contains("notes"))
        {
            foreach (var f in await conn.QueryAsync<string>(new CommandDefinition(
                         "SELECT formatting_json FROM notes WHERE formatting_json LIKE '%images%'", cancellationToken: ct)))
            {
                foreach (var p in RichFormattingCodec.ExtractImagePaths(f)) refs.Add(p);
            }
        }

        return refs;
    }

    private static int CopyAndVerifyImages(
        string sourceImagesRoot,
        string destImagesRoot,
        HashSet<string> referencedImages,
        List<string> issues,
        string stageLabel)
    {
        var verified = 0;
        Directory.CreateDirectory(destImagesRoot);

        foreach (var rel in referencedImages.OrderBy(r => r, StringComparer.OrdinalIgnoreCase))
        {
            var sub = rel.StartsWith("images/", StringComparison.OrdinalIgnoreCase)
                ? rel["images/".Length..]
                : rel;

            var srcFile = Path.GetFullPath(Path.Combine(sourceImagesRoot, sub.Replace('/', Path.DirectorySeparatorChar)));
            var dstFile = Path.GetFullPath(Path.Combine(destImagesRoot, sub.Replace('/', Path.DirectorySeparatorChar)));

            if (!File.Exists(srcFile))
            {
                issues.Add($"Imagem ausente na origem ({stageLabel}): {rel}");
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
            File.Copy(srcFile, dstFile, overwrite: true);
            File.SetLastWriteTimeUtc(dstFile, File.GetLastWriteTimeUtc(srcFile));

            var srcHash = ComputeSha256(srcFile);
            var dstHash = ComputeSha256(dstFile);
            if (!string.Equals(srcHash, dstHash, StringComparison.Ordinal))
            {
                issues.Add($"Divergência SHA-256 na imagem ({stageLabel}): {rel}");
                continue;
            }

            verified++;
        }

        return verified;
    }

    private static async Task<IReadOnlyList<TableMigrationAuditRow>> AuditTableCountsAsync(
        string sourceDbPath,
        string targetDbPath,
        List<string> issues,
        CancellationToken ct)
    {
        var results = new List<TableMigrationAuditRow>(AuditedTables.Length);

        await using var srcConn = new SqliteConnection($"Data Source={sourceDbPath};Mode=ReadOnly;Pooling=False");
        await using var dstConn = new SqliteConnection($"Data Source={targetDbPath};Mode=ReadOnly;Pooling=False");
        await srcConn.OpenAsync(ct);
        await dstConn.OpenAsync(ct);

        var srcTables = (await srcConn.QueryAsync<string>(new CommandDefinition(
            "SELECT name FROM sqlite_master WHERE type='table'", cancellationToken: ct)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var table in AuditedTables)
        {
            var srcCount = srcTables.Contains(table)
                ? await srcConn.ExecuteScalarAsync<long>(new CommandDefinition($"SELECT COUNT(*) FROM \"{table}\"", cancellationToken: ct))
                : 0L;
            var dstCount = await dstConn.ExecuteScalarAsync<long>(new CommandDefinition($"SELECT COUNT(*) FROM \"{table}\"", cancellationToken: ct));

            // tarefas/historico_tarefas/lembretes_tarefas podem ganhar linhas se houver schedules legados não migrados
            var matches = table is "tarefas" or "historico_tarefas" or "lembretes_tarefas"
                ? dstCount >= srcCount
                : dstCount == srcCount;

            if (!matches)
            {
                issues.Add($"Divergência de contagem na tabela '{table}': origem={srcCount}, destino={dstCount}.");
            }

            results.Add(new TableMigrationAuditRow(table, srcCount, dstCount, matches));
        }

        // Confirma preservação exata de datas extremas e IDs máximos
        var srcMaxDiary = await srcConn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT MAX(entry_date) FROM diaries", cancellationToken: ct));
        var dstMaxDiary = await dstConn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT MAX(entry_date) FROM diaries", cancellationToken: ct));
        if (!string.Equals(srcMaxDiary, dstMaxDiary, StringComparison.Ordinal))
        {
            issues.Add($"Data mais recente do diário divergiu: origem={srcMaxDiary}, destino={dstMaxDiary}.");
        }

        var srcMaxNoteId = await srcConn.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT MAX(id) FROM notes", cancellationToken: ct));
        var dstMaxNoteId = await dstConn.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT MAX(id) FROM notes", cancellationToken: ct));
        if (srcMaxNoteId != dstMaxNoteId)
        {
            issues.Add($"ID máximo de notas divergiu: origem={srcMaxNoteId}, destino={dstMaxNoteId}.");
        }

        return results;
    }

    private static async Task VerifyFtsSynchronizationAsync(string targetDbPath, List<string> issues, CancellationToken ct)
    {
        await using var conn = new SqliteConnection($"Data Source={targetDbPath};Mode=ReadOnly;Pooling=False");
        await conn.OpenAsync(ct);

        var activeDiaries = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM diaries WHERE content_normalized != ''", cancellationToken: ct));
        var indexedDiaries = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM diaries_fts_trigram", cancellationToken: ct));
        if (activeDiaries != indexedDiaries)
        {
            issues.Add($"Índice FTS5 de diários dessincronizado: ativos={activeDiaries}, indexados={indexedDiaries}.");
        }

        var activeNotes = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM notes WHERE title_normalized != '' OR content_normalized != ''", cancellationToken: ct));
        var indexedNotes = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM notes_fts_trigram", cancellationToken: ct));
        if (activeNotes != indexedNotes)
        {
            issues.Add($"Índice FTS5 de notas dessincronizado: ativas={activeNotes}, indexadas={indexedNotes}.");
        }
    }

    private static string ComputeSha256(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }
}
