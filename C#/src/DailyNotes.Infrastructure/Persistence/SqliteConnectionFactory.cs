using System.Collections.Concurrent;
using DailyNotes.Application.Abstractions;
using Microsoft.Data.Sqlite;

namespace DailyNotes.Infrastructure.Persistence;

public interface ISqliteConnectionFactory
{
    Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct = default);
    void ResetWalCache();
}

/// <summary>
/// Fábrica otimizada de conexões SQLite com WAL inicializado 1x por caminho,
/// chaves estrangeiras habilitadas, cache em RAM (32 MB) e timeout de contenção.
/// </summary>
public sealed class SqliteConnectionFactory : ISqliteConnectionFactory
{
    private readonly IAppPaths _paths;
    private readonly ConcurrentDictionary<string, byte> _walInitializedPaths = new(StringComparer.OrdinalIgnoreCase);

    public SqliteConnectionFactory(IAppPaths paths)
    {
        _paths = paths;
    }

    public void ResetWalCache() => _walInitializedPaths.Clear();

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct = default)
    {
        var dbPath = _paths.DatabasePath;
        var isMemory = string.Equals(dbPath, ":memory:", StringComparison.OrdinalIgnoreCase);

        if (!isMemory)
        {
            var dir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 20,
            Pooling = !isMemory
        };

        var conn = new SqliteConnection(builder.ToString());
        await conn.OpenAsync(ct);

        using var pragmaCmd = conn.CreateCommand();
        var needsWal = !isMemory && _walInitializedPaths.TryAdd(Path.GetFullPath(dbPath), 1);

        pragmaCmd.CommandText = needsWal
            ? """
              PRAGMA foreign_keys = ON;
              PRAGMA temp_store = MEMORY;
              PRAGMA cache_size = -32000;
              PRAGMA busy_timeout = 20000;
              PRAGMA journal_mode = WAL;
              PRAGMA synchronous = NORMAL;
              """
            : """
              PRAGMA foreign_keys = ON;
              PRAGMA temp_store = MEMORY;
              PRAGMA cache_size = -32000;
              PRAGMA busy_timeout = 20000;
              PRAGMA synchronous = NORMAL;
              """;

        await pragmaCmd.ExecuteNonQueryAsync(ct);
        return conn;
    }
}
