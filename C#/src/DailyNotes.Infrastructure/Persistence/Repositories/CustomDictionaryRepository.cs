using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Entities;
using Dapper;

namespace DailyNotes.Infrastructure.Persistence.Repositories;

public sealed class CustomDictionaryRepository : ICustomDictionaryRepository
{
    private readonly ISqliteConnectionFactory _connectionFactory;

    public CustomDictionaryRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<IReadOnlyList<CustomDictionaryWord>> ListAllAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<CustomDictionaryWord>(new CommandDefinition(
            "SELECT id AS Id, word AS Word, created_at AS CreatedAt FROM custom_dictionary ORDER BY word COLLATE NOCASE ASC",
            cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<bool> AddWordAsync(string word, string createdAt, CancellationToken ct = default)
    {
        var clean = (word ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return false;

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            "INSERT OR IGNORE INTO custom_dictionary (word, created_at) VALUES (@Word, @CreatedAt)",
            new { Word = clean, CreatedAt = createdAt },
            cancellationToken: ct));
        return affected > 0;
    }

    public async Task<bool> RemoveWordAsync(string word, CancellationToken ct = default)
    {
        var clean = (word ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return false;

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM custom_dictionary WHERE word = @Word COLLATE NOCASE",
            new { Word = clean },
            cancellationToken: ct));
        return affected > 0;
    }
}
