using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Entities;
using Dapper;

namespace DailyNotes.Infrastructure.Persistence.Repositories;

public sealed class DiaryRepository : IDiaryRepository
{
    private const string DiarySelectColumns = """
        d.id AS Id,
        d.user_id AS UserId,
        d.entry_date AS EntryDate,
        d.content AS Content,
        d.content_normalized AS ContentNormalized,
        d.formatting_json AS FormattingJson,
        d.created_at AS CreatedAt,
        d.updated_at AS UpdatedAt,
        u.full_name AS AuthorName,
        u.username AS AuthorUsername
        """;

    private readonly ISqliteConnectionFactory _connectionFactory;

    public DiaryRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<DiaryEntry?> GetByDateAsync(long userId, string entryDateIso, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<DiaryEntry>(new CommandDefinition(
            $"""
            SELECT {DiarySelectColumns}
            FROM diaries d
            LEFT JOIN users u ON u.id = d.user_id
            WHERE d.user_id = @UserId AND d.entry_date = @EntryDate
            """,
            new { UserId = userId, EntryDate = entryDateIso },
            cancellationToken: ct));
    }

    public async Task<DiaryEntry> UpsertAsync(
        long userId,
        string entryDateIso,
        string content,
        string contentNormalized,
        string? formattingJson,
        string nowTimestamp,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        if (formattingJson is null)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO diaries (user_id, entry_date, content, content_normalized, formatting_json, created_at, updated_at)
                VALUES (@UserId, @EntryDate, @Content, @ContentNormalized, '', @Now, @Now)
                ON CONFLICT(user_id, entry_date) DO UPDATE SET
                    content = excluded.content,
                    content_normalized = excluded.content_normalized,
                    updated_at = excluded.updated_at
                """,
                new
                {
                    UserId = userId,
                    EntryDate = entryDateIso,
                    Content = content,
                    ContentNormalized = contentNormalized,
                    Now = nowTimestamp
                },
                cancellationToken: ct));
        }
        else
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO diaries (user_id, entry_date, content, content_normalized, formatting_json, created_at, updated_at)
                VALUES (@UserId, @EntryDate, @Content, @ContentNormalized, @FormattingJson, @Now, @Now)
                ON CONFLICT(user_id, entry_date) DO UPDATE SET
                    content = excluded.content,
                    content_normalized = excluded.content_normalized,
                    formatting_json = excluded.formatting_json,
                    updated_at = excluded.updated_at
                """,
                new
                {
                    UserId = userId,
                    EntryDate = entryDateIso,
                    Content = content,
                    ContentNormalized = contentNormalized,
                    FormattingJson = formattingJson,
                    Now = nowTimestamp
                },
                cancellationToken: ct));
        }

        return (await conn.QueryFirstOrDefaultAsync<DiaryEntry>(new CommandDefinition(
            $"""
            SELECT {DiarySelectColumns}
            FROM diaries d
            LEFT JOIN users u ON u.id = d.user_id
            WHERE d.user_id = @UserId AND d.entry_date = @EntryDate
            """,
            new { UserId = userId, EntryDate = entryDateIso },
            cancellationToken: ct)))!;
    }

    public async Task<bool> DeleteAsync(long userId, string entryDateIso, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM diaries WHERE user_id = @UserId AND entry_date = @EntryDate",
            new { UserId = userId, EntryDate = entryDateIso },
            cancellationToken: ct));
        return affected > 0;
    }

    public async Task<IReadOnlyList<string>> GetDatesWithNotesAsync(
        long userId,
        int? year = null,
        int? month = null,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        if (year.HasValue && month.HasValue)
        {
            var start = $"{year.Value:0000}-{month.Value:00}-01";
            var end = $"{year.Value:0000}-{month.Value:00}-{DateTime.DaysInMonth(year.Value, month.Value):00}";

            var monthRows = await conn.QueryAsync<string>(new CommandDefinition(
                """
                SELECT entry_date
                FROM diaries
                WHERE user_id = @UserId
                  AND entry_date >= @Start AND entry_date <= @End
                  AND (TRIM(content) != '' OR formatting_json LIKE '%"images":%')
                ORDER BY entry_date ASC
                """,
                new { UserId = userId, Start = start, End = end },
                cancellationToken: ct));
            return monthRows.ToList();
        }

        var allRows = await conn.QueryAsync<string>(new CommandDefinition(
            """
            SELECT entry_date
            FROM diaries
            WHERE user_id = @UserId
              AND (TRIM(content) != '' OR formatting_json LIKE '%"images":%')
            ORDER BY entry_date DESC
            """,
            new { UserId = userId },
            cancellationToken: ct));
        return allRows.ToList();
    }

    public async Task<(string? PreviousDate, string? NextDate)> GetAdjacentDatesAsync(
        long userId,
        string currentDateIso,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        var prev = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            """
            SELECT MAX(entry_date)
            FROM diaries
            WHERE user_id = @UserId
              AND entry_date < @CurrentDate
              AND (TRIM(content) != '' OR formatting_json LIKE '%"images":%')
            """,
            new { UserId = userId, CurrentDate = currentDateIso },
            cancellationToken: ct));

        var next = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            """
            SELECT MIN(entry_date)
            FROM diaries
            WHERE user_id = @UserId
              AND entry_date > @CurrentDate
              AND (TRIM(content) != '' OR formatting_json LIKE '%"images":%')
            """,
            new { UserId = userId, CurrentDate = currentDateIso },
            cancellationToken: ct));

        return (prev, next);
    }
}
