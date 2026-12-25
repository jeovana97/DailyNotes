using System.Diagnostics;
using System.Text;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.Services;

public interface ISearchService
{
    Task<SearchResponseDto> SearchAsync(User requester, SearchRequestDto request, CancellationToken ct = default);
    Task<OperationResult<string>> ExportResultsToCsvAsync(IReadOnlyList<SearchResultItemDto> results, string destinationFilePath, CancellationToken ct = default);
    string ExtractSnippet(string content, string query, int contextChars = 80);
    string ExtractSnippet(string content, ParsedSearchQuery parsedQuery, int contextChars = 80);
}

public sealed class SearchService : ISearchService
{
    private readonly ISearchRepository _searchRepo;
    private readonly INoteRepository _noteRepo;

    public SearchService(ISearchRepository searchRepo, INoteRepository noteRepo)
    {
        _searchRepo = searchRepo;
        _noteRepo = noteRepo;
    }

    public Task<SearchResponseDto> SearchAsync(
        User requester,
        SearchRequestDto request,
        CancellationToken ct = default)
    {
        // Executa fora da thread da UI para nunca travar a interface mesmo em grandes volumes
        return Task.Run(() => ExecuteSearchCoreAsync(requester, request, ct), ct);
    }

    private async Task<SearchResponseDto> ExecuteSearchCoreAsync(
        User requester,
        SearchRequestDto request,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var parsed = SearchQueryParser.Parse(request.Query, request.Mode);
        if (!parsed.IsValid)
        {
            sw.Stop();
            return new SearchResponseDto(
                Items: [],
                TotalCount: 0,
                ElapsedMilliseconds: sw.ElapsedMilliseconds,
                InterpretedModeLabel: parsed.InterpretedModeLabel,
                ValidationError: parsed.ErrorMessage,
                HighlightTermsQuery: string.Empty);
        }

        ct.ThrowIfCancellationRequested();

        // Isolamento rigoroso de permissão: apenas Admin autorizado pode consultar outros usuários
        long? filterUserId = requester.CanViewOtherDiaries
            ? (request.TargetUserId is > 0 ? request.TargetUserId : null)
            : requester.Id;

        var limit = Math.Clamp(request.MaxResults <= 0 ? 500 : request.MaxResults, 1, 2000);

        var startIso = NormalizeOptionalDate(request.StartDateIso);
        var endIso = NormalizeOptionalDate(request.EndDateIso);
        var exactIso = NormalizeOptionalDate(request.ExactDateIso);

        // Resolve filtro opcional de Pasta (inclui subpastas da pasta escolhida, sempre respeitando ignore_in_search)
        var filterByFolder = request.FilterByFolder || request.FolderId.HasValue;
        var onlyRootFolder = filterByFolder && !request.FolderId.HasValue;
        HashSet<long>? allowedFolderIds = null;

        if (filterByFolder && request.FolderId.HasValue)
        {
            var folderOwnerUserId = filterUserId ?? requester.Id;
            var ownerFolders = await _noteRepo.ListFoldersAsync(folderOwnerUserId, ct);
            var folderSet = new HashSet<long> { request.FolderId.Value };
            foreach (var descId in NoteService.CollectDescendantIds(ownerFolders, request.FolderId.Value))
            {
                folderSet.Add(descId);
            }
            allowedFolderIds = folderSet;
        }

        var rawItems = new List<SearchResultItemDto>();

        // Quando há filtro de pasta específico, o resultado abrange somente Notas & Pastas
        var effectiveScope = filterByFolder && request.Scope == SearchScope.All
            ? SearchScope.Notes
            : request.Scope;

        if (effectiveScope == SearchScope.Diaries)
        {
            if (!filterByFolder)
            {
                rawItems.AddRange(await _searchRepo.SearchDiariesAsync(
                    filterUserId, parsed, startIso, endIso, exactIso, request.OrderDesc, limit, ct));
            }
        }
        else if (effectiveScope == SearchScope.Notes)
        {
            rawItems.AddRange(await _searchRepo.SearchNotesAsync(
                filterUserId, parsed, startIso, endIso, exactIso, request.OrderDesc, limit, allowedFolderIds, onlyRootFolder, ct));
        }
        else
        {
            var diariesTask = _searchRepo.SearchDiariesAsync(
                filterUserId, parsed, startIso, endIso, exactIso, request.OrderDesc, limit, ct);
            var notesTask = _searchRepo.SearchNotesAsync(
                filterUserId, parsed, startIso, endIso, exactIso, request.OrderDesc, limit, allowedFolderIds, onlyRootFolder, ct);

            await Task.WhenAll(diariesTask, notesTask);
            rawItems.AddRange(diariesTask.Result);
            rawItems.AddRange(notesTask.Result);
        }

        ct.ThrowIfCancellationRequested();

        // Ordena unificado por (EntryDateIso, UpdatedAt) conforme direção escolhida
        var ordered = request.OrderDesc
            ? rawItems.OrderByDescending(i => i.EntryDateIso, StringComparer.Ordinal)
                      .ThenByDescending(i => i.UpdatedAt, StringComparer.Ordinal)
                      .Take(limit)
                      .ToList()
            : rawItems.OrderBy(i => i.EntryDateIso, StringComparer.Ordinal)
                      .ThenBy(i => i.UpdatedAt, StringComparer.Ordinal)
                      .Take(limit)
                      .ToList();

        // Enriquece caminhos completos das pastas (uma consulta por userId distinto encontrado nas notas)
        var folderMapsByUser = new Dictionary<long, Dictionary<long, string>>();
        var noteUserIds = ordered.Where(i => i.IsNote && i.FolderId.HasValue).Select(i => i.UserId).Distinct();
        foreach (var uid in noteUserIds)
        {
            var folders = await _noteRepo.ListFoldersAsync(uid, ct);
            folderMapsByUser[uid] = NoteService.BuildFolderPathMap(folders);
        }

        var highlightFragments = parsed.GetHighlightFragments();
        var highlightQuery = string.Join(' ', highlightFragments);

        var enriched = new List<SearchResultItemDto>(ordered.Count);
        foreach (var item in ordered)
        {
            ct.ThrowIfCancellationRequested();

            var folderPath = item.IsDiary
                ? "Diário"
                : item.FolderId.HasValue && folderMapsByUser.TryGetValue(item.UserId, out var map)
                    ? map.GetValueOrDefault(item.FolderId.Value, "Pasta")
                    : "Raiz (Sem pasta)";

            var snippet = item.IsNote && string.IsNullOrWhiteSpace(item.FullContent)
                ? "(Arquivo/Nota sem conteúdo)"
                : ExtractSnippet(item.FullContent, parsed, 80);

            enriched.Add(item with { FolderPath = folderPath, Snippet = snippet });
        }

        sw.Stop();
        return new SearchResponseDto(
            Items: enriched,
            TotalCount: enriched.Count,
            ElapsedMilliseconds: sw.ElapsedMilliseconds,
            InterpretedModeLabel: parsed.InterpretedModeLabel,
            ValidationError: null,
            HighlightTermsQuery: highlightQuery);
    }

    public string ExtractSnippet(string content, string query, int contextChars = 80)
    {
        var parsed = SearchQueryParser.Parse(query, SearchQueryMode.Auto);
        return ExtractSnippet(content, parsed, contextChars);
    }

    public string ExtractSnippet(string content, ParsedSearchQuery parsedQuery, int contextChars = 80)
    {
        if (string.IsNullOrWhiteSpace(content)) return string.Empty;

        var clean = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        var matchPos = -1;
        var matchLen = 0;

        var fragments = parsedQuery.IsValid
            ? parsedQuery.GetHighlightFragments()
            : [TextNormalizer.NormalizeText(parsedQuery.RawQuery)];

        if (fragments.Count > 0)
        {
            var engine = new RichEditor.InNoteSearchEngine();

            // Prioriza frase exata / termos mais longos que ocorram primeiro como prefixo de palavra
            foreach (var frag in fragments.Where(f => !string.IsNullOrEmpty(f)))
            {
                var hits = engine.FindLiteralMatches(clean, frag);
                if (hits.Count == 0) continue;

                var preferred = hits.FirstOrDefault(h =>
                    h.StartOffset == 0 || !char.IsLetterOrDigit(clean[h.StartOffset - 1]));
                var chosen = preferred ?? hits[0];

                if (matchPos < 0 || chosen.StartOffset < matchPos)
                {
                    matchPos = chosen.StartOffset;
                    matchLen = chosen.Length;
                }
            }
        }

        int start;
        int end;
        if (matchPos >= 0)
        {
            start = Math.Max(0, matchPos - contextChars);
            end = Math.Min(clean.Length, matchPos + matchLen + contextChars);
        }
        else
        {
            start = 0;
            end = Math.Min(clean.Length, contextChars * 2);
        }

        var slice = clean[start..end].Replace('\n', ' ').Trim();
        var prefix = start > 0 ? "... " : string.Empty;
        var suffix = end < clean.Length ? " ..." : string.Empty;
        return prefix + slice + suffix;
    }

    public async Task<OperationResult<string>> ExportResultsToCsvAsync(
        IReadOnlyList<SearchResultItemDto> results,
        string destinationFilePath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(destinationFilePath))
        {
            return OperationResult<string>.Fail("Caminho de destino inválido.");
        }

        var sb = new StringBuilder();
        sb.AppendLine("Origem;Título / Pasta;Data;Usuário;Nome Completo;Trecho Encontrado;Última Alteração;Conteúdo Completo");

        foreach (var item in results)
        {
            var origem = item.IsDiary ? "Diário" : "Pasta e Arquivos";
            var titleOrFolder = item.IsDiary
                ? $"Diário {DateFormatterBr.FormatDateBr(item.EntryDateIso)}"
                : $"{item.FolderPath} / {item.Title}";

            var contentFlat = (item.FullContent ?? string.Empty)
                .Replace("\r\n", " ", StringComparison.Ordinal)
                .Replace('\n', ' ')
                .Replace('\r', ' ');

            sb.Append(CsvEscape(origem)).Append(';')
              .Append(CsvEscape(titleOrFolder)).Append(';')
              .Append(CsvEscape(DateFormatterBr.FormatDateBr(item.EntryDateIso))).Append(';')
              .Append(CsvEscape(item.AuthorUsername)).Append(';')
              .Append(CsvEscape(item.AuthorName)).Append(';')
              .Append(CsvEscape(item.Snippet)).Append(';')
              .Append(CsvEscape(DateFormatterBr.FormatTimestampBr(item.UpdatedAt))).Append(';')
              .AppendLine(CsvEscape(contentFlat));
        }

        var dir = Path.GetDirectoryName(destinationFilePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        // UTF-8 com BOM (utf-8-sig) + separador ';' para abertura direta no Excel PT-BR
        await File.WriteAllTextAsync(destinationFilePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct);
        return OperationResult<string>.Ok(destinationFilePath, $"{results.Count} resultado(s) exportado(s) para '{Path.GetFileName(destinationFilePath)}'.");
    }

    private static string CsvEscape(string? value)
    {
        var raw = value ?? string.Empty;
        if (raw.Contains(';') || raw.Contains('"') || raw.Contains('\n') || raw.Contains('\r'))
        {
            return $"\"{raw.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }
        return raw;
    }

    private static string? NormalizeOptionalDate(string? dateIso)
    {
        var clean = (dateIso ?? string.Empty).Trim();
        return DateFormatterBr.TryParseIsoDate(clean, out _) ? clean : null;
    }
}
