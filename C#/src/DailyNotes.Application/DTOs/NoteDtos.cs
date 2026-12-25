namespace DailyNotes.Application.DTOs;

/// <summary>
/// Projeção leve para listagem de notas na árvore lateral (sem carregar <c>content</c> nem <c>formatting_json</c>
/// na RAM — essencial para notas extensas como a de 230 KB).
/// </summary>
public sealed record NoteSummaryDto(
    long Id,
    long UserId,
    long? FolderId,
    string Title,
    string CreatedAt,
    string UpdatedAt,
    string? FolderName);

/// <summary>
/// Opção desambiguada de pasta identificada estritamente por ID (suporta pastas homônimas em níveis distintos).
/// </summary>
public sealed record FolderOptionDto(
    long? FolderId,
    string DisplayLabel,
    string FullPath,
    int Depth,
    bool IgnoreInSearch);
