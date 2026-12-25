using System.IO;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using Dapper;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DailyNotes.Tests.Persistence;

public sealed class DatabaseInitializerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public DatabaseInitializerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "data", "test_diario.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Melhor esforço na limpeza de arquivos temporários
        }
    }

    [Fact]
    public async Task InitializeAsync_DeveCriarTodasAsTabelasFts5TriggersEMigrarSchedulesLegados()
    {
        var paths = AppPaths.ForCustomDatabase(_dbPath);
        var factory = new SqliteConnectionFactory(paths);
        var initializer = new DatabaseInitializer(factory, NullLogger<DatabaseInitializer>.Instance);

        await initializer.InitializeAsync();
        (await initializer.IsFts5TrigramAvailableAsync()).Should().BeTrue();

        await using var conn = await factory.OpenConnectionAsync();

        // Verifica tabelas principais
        var tables = (await conn.QueryAsync<string>(
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'")).ToHashSet(StringComparer.OrdinalIgnoreCase);

        tables.Should().Contain([
            "users", "password_recovery_attempts", "diaries", "note_folders", "notes",
            "custom_dictionary", "import_history", "backup_settings", "login_credentials",
            "schedules", "tarefas", "historico_tarefas", "lembretes_tarefas",
            "note_images", "note_image_links", "CONFIGURACOES",
            "diaries_fts", "diaries_fts_trigram", "notes_fts_trigram"
        ]);

        // Insere usuário + diário + agendamento legado para testar triggers FTS5 e migração idempotente
        var userId = await conn.ExecuteScalarAsync<long>(
            """
            INSERT INTO users (username, full_name, password_hash, role, created_at, updated_at)
            VALUES ('tester', 'Usuário Teste', 'hash', 'admin', '2026-12-18 10:00:00', '2026-12-18 10:00:00');
            SELECT last_insert_rowid();
            """);

        await conn.ExecuteAsync(
            """
            INSERT INTO diaries (user_id, entry_date, content, content_normalized, formatting_json, created_at, updated_at)
            VALUES (@UserId, '2026-12-18', 'Reunião sobre migração C#', 'reuniao sobre migracao c#', '', '2026-12-18 10:00:00', '2026-12-18 10:00:00')
            """,
            new { UserId = userId });

        var trigramHits = await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM diaries_fts_trigram WHERE diaries_fts_trigram MATCH '\"migracao\"'");
        trigramHits.Should().Be(1);

        await conn.ExecuteAsync(
            """
            INSERT INTO schedules (user_id, title, title_normalized, content, schedule_date, schedule_time, status, priority, repeat_interval, created_at, updated_at)
            VALUES (@UserId, 'Pagar boleto', 'pagar boleto', 'Conta de luz', '2026-12-20', '14:30', 'pendente', 'normal', 'none', '2026-12-18 10:00:00', '2026-12-18 10:00:00')
            """,
            new { UserId = userId });

        // Reexecuta InitializeAsync para validar migração idempotente de schedules -> tarefas
        await initializer.InitializeAsync();
        await initializer.InitializeAsync(); // 2ª execução não deve duplicar

        var tasksCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM tarefas");
        var histCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM historico_tarefas");
        var remCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM lembretes_tarefas");

        tasksCount.Should().Be(1);
        histCount.Should().Be(1);
        remCount.Should().Be(1);
    }
}
