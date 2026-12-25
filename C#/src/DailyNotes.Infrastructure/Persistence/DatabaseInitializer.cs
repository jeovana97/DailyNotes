using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Infrastructure.Persistence;

/// <summary>
/// Inicializa o banco SQLite uma única vez no startup, garantindo schema, migrações incrementais
/// de bancos legados, FTS5 trigram e migração idempotente de agendamentos legados para tarefas.
/// </summary>
public sealed class DatabaseInitializer : IDatabaseInitializer
{
    private readonly ISqliteConnectionFactory _connectionFactory;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(
        ISqliteConnectionFactory connectionFactory,
        ILogger<DatabaseInitializer> logger)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await conn.ExecuteAsync(new CommandDefinition(DatabaseSchemaSql.CoreTablesDdl, transaction: tx, cancellationToken: ct));

        await EnsureIncrementalColumnsAsync(conn, tx, ct);
        await BackfillNormalizedContentAsync(conn, tx, ct);

        await conn.ExecuteAsync(new CommandDefinition(DatabaseSchemaSql.IndexesAndImageTriggersDdl, transaction: tx, cancellationToken: ct));

        await MigrateLegacySchedulesToTasksAsync(conn, tx, ct);

        try
        {
            await conn.ExecuteAsync(new CommandDefinition(DatabaseSchemaSql.Fts5StandardDdl, transaction: tx, cancellationToken: ct));
        }
        catch (SqliteException ex)
        {
            _logger.LogWarning(ex, "FTS5 padrão indisponível nesta versão do SQLite.");
        }

        try
        {
            await conn.ExecuteAsync(new CommandDefinition(DatabaseSchemaSql.Fts5TrigramDdl, transaction: tx, cancellationToken: ct));
            await SyncTrigramTablesIncrementallyAsync(conn, tx, ct);
        }
        catch (SqliteException ex)
        {
            _logger.LogWarning(ex, "FTS5 trigram indisponível nesta versão do SQLite.");
        }

        await tx.CommitAsync(ct);
        _logger.LogInformation("Banco de dados SQLite inicializado e verificado com sucesso.");
    }

    public async Task<bool> IsFts5TrigramAvailableAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var count = await conn.ExecuteScalarAsync<int>(
            new CommandDefinition(
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('diaries_fts_trigram', 'notes_fts_trigram')",
                cancellationToken: ct));
        return count == 2;
    }

    private static async Task EnsureIncrementalColumnsAsync(SqliteConnection conn, System.Data.Common.DbTransaction tx, CancellationToken ct)
    {
        await EnsureColumnsAsync(conn, tx, "CONFIGURACOES",
        [
            ("USER_ID", "INTEGER NOT NULL DEFAULT 0"),
            ("TEMA", "TEXT NOT NULL DEFAULT 'claro'"),
            ("COR_FUNDO", "TEXT NOT NULL DEFAULT '#F8FAFC'"),
            ("COR_PAINEL", "TEXT NOT NULL DEFAULT '#FFFFFF'"),
            ("COR_MENU", "TEXT NOT NULL DEFAULT '#F1F5F9'"),
            ("COR_BOTAO", "TEXT NOT NULL DEFAULT '#E2E8F0'"),
            ("COR_TEXTO", "TEXT NOT NULL DEFAULT '#0F172A'"),
            ("COR_DESTAQUE", "TEXT NOT NULL DEFAULT '#2563EB'"),
            ("COR_BORDA", "TEXT NOT NULL DEFAULT '#CBD5E1'"),
            ("FONTE_GERAL", "TEXT NOT NULL DEFAULT 'Segoe UI'"),
            ("TAMANHO_FONTE", "INTEGER NOT NULL DEFAULT 13"),
            ("ESTILO_FONTE_GERAL", "TEXT NOT NULL DEFAULT 'normal'"),
            ("FONTE_ANOTACAO", "TEXT NOT NULL DEFAULT 'Segoe UI'"),
            ("TAMANHO_FONTE_ANOTACAO", "INTEGER NOT NULL DEFAULT 15"),
            ("ESTILO_FONTE_ANOTACAO", "TEXT NOT NULL DEFAULT 'normal'"),
            ("TAMANHO_FONTE_MENU", "INTEGER NOT NULL DEFAULT 13"),
            ("FOTO_PERFIL", "TEXT NOT NULL DEFAULT ''"),
            ("MENU_RECOLHIDO", "INTEGER NOT NULL DEFAULT 0"),
            ("DATA_ALTERACAO", "TEXT NOT NULL DEFAULT ''")
        ], ct);

        await EnsureColumnsAsync(conn, tx, "users",
        [
            ("theme_preference", "TEXT NOT NULL DEFAULT 'dark'"),
            ("cpf_hash", "TEXT DEFAULT NULL"),
            ("cpf_lookup_digest", "TEXT DEFAULT NULL"),
            ("cpf_last2", "TEXT NOT NULL DEFAULT ''")
        ], ct);

        await EnsureColumnsAsync(conn, tx, "backup_settings",
        [
            ("retention_days", "INTEGER NOT NULL DEFAULT 7")
        ], ct);

        await EnsureColumnsAsync(conn, tx, "diaries",
        [
            ("formatting_json", "TEXT NOT NULL DEFAULT ''")
        ], ct);

        await EnsureColumnsAsync(conn, tx, "note_folders",
        [
            ("ignore_in_search", "INTEGER NOT NULL DEFAULT 0")
        ], ct);

        await EnsureColumnsAsync(conn, tx, "notes",
        [
            ("formatting_json", "TEXT NOT NULL DEFAULT ''"),
            ("content_normalized", "TEXT NOT NULL DEFAULT ''")
        ], ct);
    }

    private static async Task EnsureColumnsAsync(
        SqliteConnection conn,
        System.Data.Common.DbTransaction tx,
        string tableName,
        (string Name, string Definition)[] expectedColumns,
        CancellationToken ct)
    {
        var existing = (await conn.QueryAsync<string>(
            new CommandDefinition($"SELECT name FROM pragma_table_info('{tableName}')", transaction: tx, cancellationToken: ct)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, def) in expectedColumns)
        {
            if (!existing.Contains(name))
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    $"ALTER TABLE {tableName} ADD COLUMN {name} {def}",
                    transaction: tx,
                    cancellationToken: ct));
            }
        }
    }

    private static async Task BackfillNormalizedContentAsync(SqliteConnection conn, System.Data.Common.DbTransaction tx, CancellationToken ct)
    {
        var missingNotes = (await conn.QueryAsync<(long Id, string Content)>(
            new CommandDefinition("SELECT id, content FROM notes WHERE content != '' AND content_normalized = ''", transaction: tx, cancellationToken: ct))).ToList();

        foreach (var item in missingNotes)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE notes SET content_normalized = @Norm WHERE id = @Id",
                new { Norm = TextNormalizer.NormalizeText(item.Content), item.Id },
                transaction: tx,
                cancellationToken: ct));
        }

        var missingDiaries = (await conn.QueryAsync<(long Id, string Content)>(
            new CommandDefinition("SELECT id, content FROM diaries WHERE content != '' AND content_normalized = ''", transaction: tx, cancellationToken: ct))).ToList();

        foreach (var item in missingDiaries)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE diaries SET content_normalized = @Norm WHERE id = @Id",
                new { Norm = TextNormalizer.NormalizeText(item.Content), item.Id },
                transaction: tx,
                cancellationToken: ct));
        }
    }

    /// <summary>
    /// Sincroniza de forma incremental e não destrutiva (O(N)) os índices FTS5 Trigram
    /// com as tabelas físicas <c>diaries</c> e <c>notes</c>, inserindo apenas registros faltantes
    /// e removendo eventuais órfãos sem reconstruir o índice nem tocar nas anotações.
    /// </summary>
    private static async Task SyncTrigramTablesIncrementallyAsync(SqliteConnection conn, System.Data.Common.DbTransaction tx, CancellationToken ct)
    {
        // 1. Diário -> diaries_fts_trigram
        var indexedDiaryIds = (await conn.QueryAsync<long>(
            new CommandDefinition("SELECT diary_id FROM diaries_fts_trigram", transaction: tx, cancellationToken: ct)))
            .ToHashSet();
        var activeDiaryIds = (await conn.QueryAsync<long>(
            new CommandDefinition("SELECT id FROM diaries WHERE content_normalized != ''", transaction: tx, cancellationToken: ct)))
            .ToHashSet();

        if (!indexedDiaryIds.SetEquals(activeDiaryIds))
        {
            var orphanDiaryIds = indexedDiaryIds.Except(activeDiaryIds).ToList();
            foreach (var batch in orphanDiaryIds.Chunk(400))
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "DELETE FROM diaries_fts_trigram WHERE diary_id IN @Ids",
                    new { Ids = batch },
                    transaction: tx,
                    cancellationToken: ct));
            }

            var missingDiaryIds = activeDiaryIds.Except(indexedDiaryIds).ToList();
            if (indexedDiaryIds.Count == 0 && missingDiaryIds.Count == activeDiaryIds.Count && missingDiaryIds.Count > 0)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO diaries_fts_trigram(diary_id, content_norm)
                    SELECT id, content_normalized FROM diaries WHERE content_normalized != ''
                    """,
                    transaction: tx,
                    cancellationToken: ct));
            }
            else
            {
                foreach (var batch in missingDiaryIds.Chunk(400))
                {
                    await conn.ExecuteAsync(new CommandDefinition(
                        """
                        INSERT INTO diaries_fts_trigram(diary_id, content_norm)
                        SELECT id, content_normalized FROM diaries
                        WHERE id IN @Ids AND content_normalized != ''
                        """,
                        new { Ids = batch },
                        transaction: tx,
                        cancellationToken: ct));
                }
            }
        }

        // 2. Notas -> notes_fts_trigram
        var indexedNoteIds = (await conn.QueryAsync<long>(
            new CommandDefinition("SELECT note_id FROM notes_fts_trigram", transaction: tx, cancellationToken: ct)))
            .ToHashSet();
        var activeNoteIds = (await conn.QueryAsync<long>(
            new CommandDefinition("SELECT id FROM notes WHERE title_normalized != '' OR content_normalized != ''", transaction: tx, cancellationToken: ct)))
            .ToHashSet();

        if (!indexedNoteIds.SetEquals(activeNoteIds))
        {
            var orphanNoteIds = indexedNoteIds.Except(activeNoteIds).ToList();
            foreach (var batch in orphanNoteIds.Chunk(400))
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "DELETE FROM notes_fts_trigram WHERE note_id IN @Ids",
                    new { Ids = batch },
                    transaction: tx,
                    cancellationToken: ct));
            }

            var missingNoteIds = activeNoteIds.Except(indexedNoteIds).ToList();
            if (indexedNoteIds.Count == 0 && missingNoteIds.Count == activeNoteIds.Count && missingNoteIds.Count > 0)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO notes_fts_trigram(note_id, title_norm, content_norm)
                    SELECT id, title_normalized, content_normalized
                    FROM notes
                    WHERE title_normalized != '' OR content_normalized != ''
                    """,
                    transaction: tx,
                    cancellationToken: ct));
            }
            else
            {
                foreach (var batch in missingNoteIds.Chunk(400))
                {
                    await conn.ExecuteAsync(new CommandDefinition(
                        """
                        INSERT INTO notes_fts_trigram(note_id, title_norm, content_norm)
                        SELECT id, title_normalized, content_normalized
                        FROM notes
                        WHERE id IN @Ids AND (title_normalized != '' OR content_normalized != '')
                        """,
                        new { Ids = batch },
                        transaction: tx,
                        cancellationToken: ct));
                }
            }
        }
    }

    private sealed class LegacyScheduleRow
    {
        public long Id { get; set; }
        public long UserId { get; set; }
        public string? Title { get; set; }
        public string? Content { get; set; }
        public string? ScheduleDate { get; set; }
        public string? ScheduleTime { get; set; }
        public string? Status { get; set; }
        public string? Priority { get; set; }
        public string? RepeatInterval { get; set; }
        public string? NotifiedAt { get; set; }
        public string? CreatedAt { get; set; }
        public string? UpdatedAt { get; set; }
    }

    private async Task MigrateLegacySchedulesToTasksAsync(SqliteConnection conn, System.Data.Common.DbTransaction tx, CancellationToken ct)
    {
        var legacyRows = (await conn.QueryAsync<LegacyScheduleRow>(new CommandDefinition(
            """
            SELECT s.id AS Id, s.user_id AS UserId, s.title AS Title, s.content AS Content,
                   s.schedule_date AS ScheduleDate, s.schedule_time AS ScheduleTime,
                   s.status AS Status, s.priority AS Priority, s.repeat_interval AS RepeatInterval,
                   s.notified_at AS NotifiedAt, s.created_at AS CreatedAt, s.updated_at AS UpdatedAt
            FROM schedules s
            LEFT JOIN tarefas t ON t.legacy_schedule_id = s.id
            WHERE t.id IS NULL
            ORDER BY s.id ASC
            """,
            transaction: tx,
            cancellationToken: ct))).ToList();

        if (legacyRows.Count == 0)
        {
            return;
        }

        foreach (var row in legacyRows)
        {
            var title = string.IsNullOrWhiteSpace(row.Title) ? $"Agendamento #{row.Id}" : row.Title.Trim();
            var description = (row.Content ?? string.Empty).Trim();
            var dueDate = (row.ScheduleDate ?? string.Empty).Trim();
            var dueTime = (row.ScheduleTime ?? string.Empty).Trim();
            var createdAt = (row.CreatedAt ?? DateFormatterBr.CurrentTimestamp()).Trim();
            var updatedAt = string.IsNullOrWhiteSpace(row.UpdatedAt) ? createdAt : row.UpdatedAt.Trim();
            var startDate = createdAt.Length >= 10 ? createdAt[..10] : dueDate;

            var priority = DomainEnumParser.NormalizeTaskPriority(row.Priority);
            var rawStatus = (row.Status ?? "pendente").Trim().ToLowerInvariant();
            var status = DomainEnumParser.NormalizeTaskStatus(rawStatus);
            var completedAt = status == "concluida" ? updatedAt : null;
            var repeat = DomainEnumParser.NormalizeRepeatInterval(row.RepeatInterval);

            var isSent = rawStatus == "notificado" || !string.IsNullOrWhiteSpace(row.NotifiedAt) ? 1 : 0;
            var isActive = status is "pendente" or "em_andamento" ? 1 : 0;

            var newTaskId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
                """
                INSERT INTO tarefas (
                    user_id, title, title_normalized, description, description_normalized,
                    start_date, due_date, due_time, priority, status,
                    category, category_normalized, reminder_enabled,
                    completed_at, legacy_schedule_id, created_at, updated_at
                )
                VALUES (
                    @UserId, @Title, @TitleNorm, @Desc, @DescNorm,
                    @StartDate, @DueDate, @DueTime, @Priority, @Status,
                    '', '', 1,
                    @CompletedAt, @LegacyId, @CreatedAt, @UpdatedAt
                );
                SELECT last_insert_rowid();
                """,
                new
                {
                    row.UserId,
                    Title = title,
                    TitleNorm = TextNormalizer.NormalizeText(title),
                    Desc = description,
                    DescNorm = TextNormalizer.NormalizeText(description),
                    StartDate = startDate,
                    DueDate = dueDate,
                    DueTime = dueTime,
                    Priority = priority,
                    Status = status,
                    CompletedAt = completedAt,
                    LegacyId = row.Id,
                    CreatedAt = createdAt,
                    UpdatedAt = updatedAt
                },
                transaction: tx,
                cancellationToken: ct));

            const string histNote = "Tarefa migrada automaticamente de agendamento anterior.";
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO historico_tarefas (task_id, status_at_time, note, note_normalized, created_at)
                VALUES (@TaskId, @Status, @Note, @NoteNorm, @CreatedAt)
                """,
                new
                {
                    TaskId = newTaskId,
                    Status = status,
                    Note = histNote,
                    NoteNorm = TextNormalizer.NormalizeText(histNote),
                    CreatedAt = createdAt
                },
                transaction: tx,
                cancellationToken: ct));

            if (!string.IsNullOrEmpty(dueDate))
            {
                var lastNotifiedDate = !string.IsNullOrWhiteSpace(row.NotifiedAt) && row.NotifiedAt.Length >= 10
                    ? row.NotifiedAt[..10]
                    : null;

                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO lembretes_tarefas (
                        task_id, reminder_type, remind_date, remind_time,
                        advance_minutes, repeat_interval, is_active, is_sent,
                        last_notified_date, notified_at, created_at, updated_at
                    )
                    VALUES (
                        @TaskId, 'custom', @RemindDate, @RemindTime,
                        0, @Repeat, @IsActive, @IsSent,
                        @LastNotifiedDate, @NotifiedAt, @CreatedAt, @UpdatedAt
                    )
                    """,
                    new
                    {
                        TaskId = newTaskId,
                        RemindDate = dueDate,
                        RemindTime = string.IsNullOrEmpty(dueTime) ? "09:00" : dueTime,
                        Repeat = repeat,
                        IsActive = isActive,
                        IsSent = isSent,
                        LastNotifiedDate = lastNotifiedDate,
                        row.NotifiedAt,
                        CreatedAt = createdAt,
                        UpdatedAt = updatedAt
                    },
                    transaction: tx,
                    cancellationToken: ct));
            }
        }

        _logger.LogInformation("Migrados {Count} agendamento(s) legado(s) para o Gerenciador de Tarefas.", legacyRows.Count);
    }
}
