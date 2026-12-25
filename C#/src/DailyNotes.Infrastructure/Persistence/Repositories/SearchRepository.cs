using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Rules;
using Dapper;
using Microsoft.Data.Sqlite;

namespace DailyNotes.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositório de Pesquisa Avançada usando <b>SQLite FTS5 Trigram</b> combinado com
/// confirmação SQL 100% parametrizada (<c>instr()</c> / <c>LIKE ... ESCAPE '\'</c>),
/// suporte completo a AND, OR, curinga <c>%</c>, frase exata, exclusão <c>-</c>,
/// filtro por pasta/subpastas, respeito rigoroso a <c>note_folders.ignore_in_search</c>
/// e fallback transparente sem FTS5 em caso de indisponibilidade do índice.
/// </summary>
public sealed class SearchRepository : ISearchRepository
{
    private readonly ISqliteConnectionFactory _connectionFactory;

    public SearchRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    private sealed class DiarySearchRow
    {
        public long Id { get; set; }
        public long UserId { get; set; }
        public string EntryDate { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string ContentNormalized { get; set; } = string.Empty;
        public string UpdatedAt { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
    }

    private sealed class NoteSearchRow
    {
        public long Id { get; set; }
        public long UserId { get; set; }
        public long? FolderId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string TitleNormalized { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string ContentNormalized { get; set; } = string.Empty;
        public string UpdatedAt { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
    }

    public async Task<IReadOnlyList<SearchResultItemDto>> SearchDiariesAsync(
        long? filterUserId,
        ParsedSearchQuery parsedQuery,
        string? startDateIso,
        string? endDateIso,
        string? exactDateIso,
        bool orderDesc,
        int limit,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        var ftsExpr = BuildFts5MatchExpression(parsedQuery);
        var useFts = !string.IsNullOrEmpty(ftsExpr) && await TableExistsAsync(conn, "diaries_fts_trigram", ct);

        try
        {
            return await ExecuteDiaryQueryAsync(conn, filterUserId, parsedQuery, ftsExpr, startDateIso, endDateIso, exactDateIso, orderDesc, limit, useFts, ct);
        }
        catch (SqliteException) when (useFts)
        {
            // Fallback seguro sem FTS5 caso o índice esteja indisponível ou apresente erro
            return await ExecuteDiaryQueryAsync(conn, filterUserId, parsedQuery, null, startDateIso, endDateIso, exactDateIso, orderDesc, limit, useFts: false, ct);
        }
    }

    public async Task<IReadOnlyList<SearchResultItemDto>> SearchNotesAsync(
        long? filterUserId,
        ParsedSearchQuery parsedQuery,
        string? startDateIso,
        string? endDateIso,
        string? exactDateIso,
        bool orderDesc,
        int limit,
        IReadOnlyCollection<long>? allowedFolderIds = null,
        bool onlyRootFolder = false,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        var ftsExpr = BuildFts5MatchExpression(parsedQuery);
        var useFts = !string.IsNullOrEmpty(ftsExpr) && await TableExistsAsync(conn, "notes_fts_trigram", ct);

        try
        {
            return await ExecuteNoteQueryAsync(conn, filterUserId, parsedQuery, ftsExpr, startDateIso, endDateIso, exactDateIso, orderDesc, limit, allowedFolderIds, onlyRootFolder, useFts, ct);
        }
        catch (SqliteException) when (useFts)
        {
            // Fallback seguro sem FTS5 caso o índice esteja indisponível ou apresente erro
            return await ExecuteNoteQueryAsync(conn, filterUserId, parsedQuery, null, startDateIso, endDateIso, exactDateIso, orderDesc, limit, allowedFolderIds, onlyRootFolder, useFts: false, ct);
        }
    }

    private static async Task<IReadOnlyList<SearchResultItemDto>> ExecuteDiaryQueryAsync(
        SqliteConnection conn,
        long? filterUserId,
        ParsedSearchQuery parsedQuery,
        string? ftsExpr,
        string? startDateIso,
        string? endDateIso,
        string? exactDateIso,
        bool orderDesc,
        int limit,
        bool useFts,
        CancellationToken ct)
    {
        var hasShortWordTerm = HasShortWordTerm(parsedQuery);
        var sqlLimit = hasShortWordTerm ? Math.Min(limit * 4, 4000) : limit;

        var where = new List<string> { "d.content_normalized != ''" };
        var p = new DynamicParameters();
        p.Add("Limit", sqlLimit);

        if (filterUserId.HasValue)
        {
            where.Add("d.user_id = @UserId");
            p.Add("UserId", filterUserId.Value);
        }

        if (!string.IsNullOrEmpty(exactDateIso))
        {
            where.Add("d.entry_date = @ExactDate");
            p.Add("ExactDate", exactDateIso);
        }
        else
        {
            if (!string.IsNullOrEmpty(startDateIso))
            {
                where.Add("d.entry_date >= @StartDate");
                p.Add("StartDate", startDateIso);
            }
            if (!string.IsNullOrEmpty(endDateIso))
            {
                where.Add("d.entry_date <= @EndDate");
                p.Add("EndDate", endDateIso);
            }
        }

        if (useFts && !string.IsNullOrEmpty(ftsExpr))
        {
            where.Add("d.id IN (SELECT diary_id FROM diaries_fts_trigram WHERE diaries_fts_trigram MATCH @FtsMatch)");
            p.Add("FtsMatch", ftsExpr);
        }

        AppendTextQueryConditions(parsedQuery, where, p, isNote: false);

        var dir = orderDesc ? "DESC" : "ASC";
        var normColSelect = hasShortWordTerm ? "d.content_normalized AS ContentNormalized," : "'' AS ContentNormalized,";
        var sql = $"""
            SELECT d.id AS Id,
                   d.user_id AS UserId,
                   d.entry_date AS EntryDate,
                   d.content AS Content,
                   {normColSelect}
                   d.updated_at AS UpdatedAt,
                   COALESCE(u.full_name, '') AS FullName,
                   COALESCE(u.username, '') AS Username
            FROM diaries d
            LEFT JOIN users u ON u.id = d.user_id
            WHERE {string.Join(" AND ", where)}
            ORDER BY d.entry_date {dir}, d.updated_at {dir}
            LIMIT @Limit
            """;

        var rows = await conn.QueryAsync<DiarySearchRow>(new CommandDefinition(sql, p, cancellationToken: ct));

        IEnumerable<DiarySearchRow> filtered = rows;
        if (hasShortWordTerm)
        {
            filtered = rows.Where(r => parsedQuery.MatchesNormalizedText(r.ContentNormalized)).Take(limit);
        }

        return filtered.Select(r => new SearchResultItemDto(
            SourceType: "diary",
            ItemId: r.Id,
            UserId: r.UserId,
            AuthorName: r.FullName,
            AuthorUsername: r.Username,
            EntryDateIso: r.EntryDate,
            UpdatedAt: r.UpdatedAt,
            Title: $"Diário — {DateFormatterBr.FormatDateBr(r.EntryDate)}",
            FolderPath: "Diário",
            FolderId: null,
            Snippet: string.Empty,
            FullContent: r.Content)).ToList();
    }

    private static async Task<IReadOnlyList<SearchResultItemDto>> ExecuteNoteQueryAsync(
        SqliteConnection conn,
        long? filterUserId,
        ParsedSearchQuery parsedQuery,
        string? ftsExpr,
        string? startDateIso,
        string? endDateIso,
        string? exactDateIso,
        bool orderDesc,
        int limit,
        IReadOnlyCollection<long>? allowedFolderIds,
        bool onlyRootFolder,
        bool useFts,
        CancellationToken ct)
    {
        var hasShortWordTerm = HasShortWordTerm(parsedQuery);
        var sqlLimit = hasShortWordTerm ? Math.Min(limit * 4, 4000) : limit;

        var where = new List<string>
        {
            "(n.title_normalized != '' OR n.content_normalized != '')",
            "COALESCE(nf.ignore_in_search, 0) = 0"
        };
        var p = new DynamicParameters();
        p.Add("Limit", sqlLimit);

        if (filterUserId.HasValue)
        {
            where.Add("n.user_id = @UserId");
            p.Add("UserId", filterUserId.Value);
        }

        if (onlyRootFolder)
        {
            where.Add("n.folder_id IS NULL");
        }
        else if (allowedFolderIds is { Count: > 0 })
        {
            where.Add("n.folder_id IN @AllowedFolderIds");
            p.Add("AllowedFolderIds", allowedFolderIds);
        }

        if (!string.IsNullOrEmpty(exactDateIso))
        {
            where.Add("n.updated_at >= @ExactStart AND n.updated_at <= @ExactEnd");
            p.Add("ExactStart", exactDateIso);
            p.Add("ExactEnd", $"{exactDateIso} 23:59:59");
        }
        else
        {
            if (!string.IsNullOrEmpty(startDateIso))
            {
                where.Add("n.updated_at >= @StartDate");
                p.Add("StartDate", startDateIso);
            }
            if (!string.IsNullOrEmpty(endDateIso))
            {
                where.Add("n.updated_at <= @EndDate");
                p.Add("EndDate", $"{endDateIso} 23:59:59");
            }
        }

        if (useFts && !string.IsNullOrEmpty(ftsExpr))
        {
            where.Add("n.id IN (SELECT note_id FROM notes_fts_trigram WHERE notes_fts_trigram MATCH @FtsMatch)");
            p.Add("FtsMatch", ftsExpr);
        }

        AppendTextQueryConditions(parsedQuery, where, p, isNote: true);

        var dir = orderDesc ? "DESC" : "ASC";
        var normColsSelect = hasShortWordTerm
            ? "n.title_normalized AS TitleNormalized, n.content_normalized AS ContentNormalized,"
            : "'' AS TitleNormalized, '' AS ContentNormalized,";
        var sql = $"""
            SELECT n.id AS Id,
                   n.user_id AS UserId,
                   n.folder_id AS FolderId,
                   n.title AS Title,
                   n.content AS Content,
                   {normColsSelect}
                   n.updated_at AS UpdatedAt,
                   COALESCE(u.full_name, '') AS FullName,
                   COALESCE(u.username, '') AS Username
            FROM notes n
            LEFT JOIN note_folders nf ON nf.id = n.folder_id
            LEFT JOIN users u ON u.id = n.user_id
            WHERE {string.Join(" AND ", where)}
            ORDER BY n.updated_at {dir}, n.id {dir}
            LIMIT @Limit
            """;

        var rows = await conn.QueryAsync<NoteSearchRow>(new CommandDefinition(sql, p, cancellationToken: ct));

        IEnumerable<NoteSearchRow> filtered = rows;
        if (hasShortWordTerm)
        {
            filtered = rows.Where(r => parsedQuery.MatchesNormalizedText(r.TitleNormalized, r.ContentNormalized)).Take(limit);
        }

        return filtered.Select(r => new SearchResultItemDto(
            SourceType: "note",
            ItemId: r.Id,
            UserId: r.UserId,
            AuthorName: r.FullName,
            AuthorUsername: r.Username,
            EntryDateIso: r.UpdatedAt.Length >= 10 ? r.UpdatedAt[..10] : string.Empty,
            UpdatedAt: r.UpdatedAt,
            Title: r.Title,
            FolderPath: string.Empty,
            FolderId: r.FolderId,
            Snippet: string.Empty,
            FullContent: r.Content)).ToList();
    }

    /// <summary>
    /// Monta uma expressão FTS5 Trigram segura (com frases escapadas entre aspas duplas) em forma normal disjuntiva.
    /// Retorna <c>null</c> quando algum grupo OR não possui fragmentos com 3+ caracteres (evitando falsos negativos).
    /// </summary>
    public static string? BuildFts5MatchExpression(ParsedSearchQuery parsed)
    {
        if (!parsed.IsValid || parsed.PositiveGroups.Count == 0) return null;

        var groupExpressions = new List<string>(parsed.PositiveGroups.Count);
        foreach (var group in parsed.PositiveGroups)
        {
            var frags = group.Terms
                .SelectMany(t => t.GetTrigramFragments())
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (frags.Count == 0)
            {
                // Este ramo OR não pode ser pré-filtrado pelo FTS5 Trigram sem risco de omitir matches curtos
                return null;
            }

            var expr = string.Join(" AND ", frags.Select(EscapeFtsTrigramPhrase));
            if (frags.Count > 1 && parsed.PositiveGroups.Count > 1)
            {
                expr = $"({expr})";
            }

            groupExpressions.Add(expr);
        }

        return string.Join(" OR ", groupExpressions);
    }

    private static void AppendTextQueryConditions(
        ParsedSearchQuery parsed,
        List<string> where,
        DynamicParameters parameters,
        bool isNote)
    {
        var paramIdx = 0;

        // 1. Grupos positivos: OR entre grupos, AND dentro de cada grupo
        if (parsed.PositiveGroups.Count > 0)
        {
            var groupSqls = new List<string>(parsed.PositiveGroups.Count);
            foreach (var group in parsed.PositiveGroups)
            {
                var termSqls = new List<string>(group.Terms.Count);
                foreach (var term in group.Terms)
                {
                    var pName = $"qPos{paramIdx++}";
                    termSqls.Add(BuildSingleConditionSql(term, pName, parameters, isNote, negate: false));
                }

                var combinedGroup = termSqls.Count == 1
                    ? termSqls[0]
                    : $"({string.Join(" AND ", termSqls)})";
                groupSqls.Add(combinedGroup);
            }

            var allPositive = groupSqls.Count == 1
                ? groupSqls[0]
                : $"({string.Join(" OR ", groupSqls)})";
            where.Add(allPositive);
        }

        // 2. Exclusões (-termo): aplicadas com AND NOT sobre todos os campos pesquisáveis
        foreach (var excl in parsed.ExcludedTerms)
        {
            var pName = $"qNeg{paramIdx++}";
            where.Add(BuildSingleConditionSql(excl, pName, parameters, isNote, negate: true));
        }
    }

    private static string BuildSingleConditionSql(
        SearchTermCondition term,
        string paramName,
        DynamicParameters parameters,
        bool isNote,
        bool negate)
    {
        if (term.Kind == SearchTermKind.WildcardSequence)
        {
            parameters.Add(paramName, BuildSafeLikePattern(term.WildcardSegments));

            if (!isNote)
            {
                return negate
                    ? $"d.content_normalized NOT LIKE @{paramName} ESCAPE '\\'"
                    : $"d.content_normalized LIKE @{paramName} ESCAPE '\\'";
            }

            return negate
                ? $"(n.title_normalized NOT LIKE @{paramName} ESCAPE '\\' AND n.content_normalized NOT LIKE @{paramName} ESCAPE '\\' AND (n.title_normalized || ' ' || n.content_normalized) NOT LIKE @{paramName} ESCAPE '\\')"
                : $"(n.title_normalized LIKE @{paramName} ESCAPE '\\' OR n.content_normalized LIKE @{paramName} ESCAPE '\\' OR (n.title_normalized || ' ' || n.content_normalized) LIKE @{paramName} ESCAPE '\\')";
        }

        parameters.Add(paramName, term.NormalizedValue);

        if (!isNote)
        {
            return negate
                ? $"instr(+d.content_normalized, @{paramName}) = 0"
                : $"instr(+d.content_normalized, @{paramName}) > 0";
        }

        return negate
            ? $"(instr(+n.title_normalized, @{paramName}) = 0 AND instr(+n.content_normalized, @{paramName}) = 0)"
            : $"(instr(+n.title_normalized, @{paramName}) > 0 OR instr(+n.content_normalized, @{paramName}) > 0)";
    }

    private static bool HasShortWordTerm(ParsedSearchQuery parsed) =>
        parsed.PositiveGroups.SelectMany(g => g.Terms)
            .Concat(parsed.ExcludedTerms)
            .Any(t => t.Kind == SearchTermKind.WordOrPrefix && t.NormalizedValue.Length <= 2);

    private static string BuildSafeLikePattern(IReadOnlyList<string> segments)
    {
        var escaped = segments.Select(EscapeLikeLiteral);
        return "%" + string.Join("%", escaped) + "%";
    }

    private static string EscapeLikeLiteral(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("%", "\\%", StringComparison.Ordinal)
             .Replace("_", "\\_", StringComparison.Ordinal);

    private static string EscapeFtsTrigramPhrase(string normalizedFragment) =>
        "\"" + normalizedFragment.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static async Task<bool> TableExistsAsync(SqliteConnection conn, string tableName, CancellationToken ct)
    {
        var hit = await conn.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @Name LIMIT 1",
            new { Name = tableName },
            cancellationToken: ct));
        return hit.HasValue;
    }
}
