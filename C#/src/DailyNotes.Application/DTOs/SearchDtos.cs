using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.DTOs;

public sealed record SearchRequestDto(
    string Query = "",
    SearchScope Scope = SearchScope.All,
    string? StartDateIso = null,
    string? EndDateIso = null,
    string? ExactDateIso = null,
    bool OrderDesc = true,
    long? TargetUserId = null,
    int MaxResults = 500,
    SearchQueryMode Mode = SearchQueryMode.Auto,
    long? FolderId = null,
    bool FilterByFolder = false);

public sealed record SearchResultItemDto(
    string SourceType, // "diary" ou "note"
    long ItemId,
    long UserId,
    string AuthorName,
    string AuthorUsername,
    string EntryDateIso,
    string UpdatedAt,
    string Title,
    string FolderPath,
    long? FolderId,
    string Snippet,
    string FullContent)
{
    public bool IsDiary => string.Equals(SourceType, "diary", StringComparison.OrdinalIgnoreCase);
    public bool IsNote => !IsDiary;
    public string SourceBadge => IsDiary ? "📔 Diário" : "📁 Pasta & Arquivos";
    public string OpenButtonLabel => IsDiary ? "📖 Abrir (Leitura)" : "📖 Abrir Nota (Leitura)";
    public string DisplayDateBr => DateFormatterBr.FormatDateBr(EntryDateIso);
    public string UpdatedAtBr => DateFormatterBr.FormatTimestampBr(UpdatedAt);
    public string AuthorLabel => string.IsNullOrWhiteSpace(AuthorName)
        ? $"@{AuthorUsername}"
        : $"{AuthorName} (@{AuthorUsername})";
    public string MetaLine => IsDiary
        ? $"📅 {DisplayDateBr}  •  👤 {AuthorLabel}  •  🕒 Atualizado em {UpdatedAtBr}"
        : $"📁 {FolderPath}  •  👤 {AuthorLabel}  •  🕒 Atualizado em {UpdatedAtBr}";
}

public sealed record SearchResponseDto(
    IReadOnlyList<SearchResultItemDto> Items,
    int TotalCount,
    long ElapsedMilliseconds,
    string InterpretedModeLabel = "",
    string? ValidationError = null,
    string HighlightTermsQuery = "");
