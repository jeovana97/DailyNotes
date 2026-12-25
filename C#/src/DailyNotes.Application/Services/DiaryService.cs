using System.Text;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.RichEditor;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Application.Services;

public interface IDiaryService
{
    Task<DiaryEntry?> GetEntryByDateAsync(User requester, long targetUserId, string entryDateIso, CancellationToken ct = default);

    Task<OperationResult<DiaryEntry>> SaveEntryAsync(
        User requester,
        long targetUserId,
        string entryDateIso,
        string content,
        string? formattingJson = null,
        CancellationToken ct = default);

    Task<OperationResult> DeleteEntryAsync(User requester, long targetUserId, string entryDateIso, CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetDatesWithNotesAsync(User requester, long targetUserId, int? year = null, int? month = null, CancellationToken ct = default);

    Task<(string? PreviousDate, string? NextDate)> GetAdjacentDatesAsync(User requester, long targetUserId, string currentDateIso, CancellationToken ct = default);

    Task<OperationResult<string>> ExportEntryToTxtAsync(DiaryEntry entry, string destinationFilePath, CancellationToken ct = default);

    (int Words, int Chars, int Images) ComputeMetrics(string? content, string? formattingJson);
}

public sealed class DiaryService : IDiaryService
{
    private readonly IDiaryRepository _diaryRepo;
    private readonly IImageService? _imageService;
    private readonly ILogger<DiaryService> _logger;

    public DiaryService(
        IDiaryRepository diaryRepo,
        ILogger<DiaryService> logger,
        IImageService? imageService = null)
    {
        _diaryRepo = diaryRepo;
        _logger = logger;
        _imageService = imageService;
    }

    private static bool CanAccessTargetUser(User requester, long targetUserId) =>
        requester.Id == targetUserId || requester.CanViewOtherDiaries;

    public async Task<DiaryEntry?> GetEntryByDateAsync(
        User requester,
        long targetUserId,
        string entryDateIso,
        CancellationToken ct = default)
    {
        if (!CanAccessTargetUser(requester, targetUserId))
        {
            return null;
        }

        if (!DateFormatterBr.TryParseIsoDate(entryDateIso, out _))
        {
            return null;
        }

        return await _diaryRepo.GetByDateAsync(targetUserId, entryDateIso.Trim(), ct);
    }

    public async Task<OperationResult<DiaryEntry>> SaveEntryAsync(
        User requester,
        long targetUserId,
        string entryDateIso,
        string content,
        string? formattingJson = null,
        CancellationToken ct = default)
    {
        if (!CanAccessTargetUser(requester, targetUserId))
        {
            return OperationResult<DiaryEntry>.Fail("Você não tem permissão para alterar o diário deste usuário.");
        }

        var cleanDate = (entryDateIso ?? string.Empty).Trim();
        if (!DateFormatterBr.TryParseIsoDate(cleanDate, out _))
        {
            return OperationResult<DiaryEntry>.Fail("Data inválida para o diário (esperado AAAA-MM-DD).");
        }

        var normalizedContent = (content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var contentNorm = TextNormalizer.NormalizeText(normalizedContent);
        var now = DateFormatterBr.CurrentTimestamp();

        var saved = await _diaryRepo.UpsertAsync(
            targetUserId,
            cleanDate,
            normalizedContent,
            contentNorm,
            formattingJson,
            now,
            ct);

        if (_imageService is not null && formattingJson is not null)
        {
            var images = RichFormattingCodec.Parse(string.Empty, formattingJson).Images;
            await _imageService.SyncOwnerImagesAsync("diary", saved.Id, images, ct);
        }

        _logger.LogInformation("Diário salvo (UserId={UserId}, Data={Date}, Chars={Chars})",
            targetUserId, cleanDate, normalizedContent.Length);

        return OperationResult<DiaryEntry>.Ok(saved, "Anotação salva com sucesso!");
    }

    public async Task<OperationResult> DeleteEntryAsync(
        User requester,
        long targetUserId,
        string entryDateIso,
        CancellationToken ct = default)
    {
        if (!CanAccessTargetUser(requester, targetUserId))
        {
            return OperationResult.Fail("Você não tem permissão para excluir o diário deste usuário.");
        }

        var deleted = await _diaryRepo.DeleteAsync(targetUserId, entryDateIso.Trim(), ct);
        return deleted
            ? OperationResult.Ok("Anotação removida com sucesso.")
            : OperationResult.Fail("Nenhuma anotação encontrada para esta data.");
    }

    public async Task<IReadOnlyList<string>> GetDatesWithNotesAsync(
        User requester,
        long targetUserId,
        int? year = null,
        int? month = null,
        CancellationToken ct = default)
    {
        if (!CanAccessTargetUser(requester, targetUserId))
        {
            return [];
        }

        return await _diaryRepo.GetDatesWithNotesAsync(targetUserId, year, month, ct);
    }

    public async Task<(string? PreviousDate, string? NextDate)> GetAdjacentDatesAsync(
        User requester,
        long targetUserId,
        string currentDateIso,
        CancellationToken ct = default)
    {
        if (!CanAccessTargetUser(requester, targetUserId) || !DateFormatterBr.TryParseIsoDate(currentDateIso, out _))
        {
            return (null, null);
        }

        return await _diaryRepo.GetAdjacentDatesAsync(targetUserId, currentDateIso.Trim(), ct);
    }

    public async Task<OperationResult<string>> ExportEntryToTxtAsync(
        DiaryEntry entry,
        string destinationFilePath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(destinationFilePath))
        {
            return OperationResult<string>.Fail("Caminho de destino inválido.");
        }

        var sb = new StringBuilder();
        sb.AppendLine("====================================================");
        sb.AppendLine($"Anotações Inteligente — Diário do Dia {DateFormatterBr.FormatDateBr(entry.EntryDate)}");
        if (!string.IsNullOrWhiteSpace(entry.AuthorName))
        {
            sb.AppendLine($"Usuário: {entry.AuthorName}");
        }
        if (!string.IsNullOrWhiteSpace(entry.UpdatedAt))
        {
            sb.AppendLine($"Última atualização: {DateFormatterBr.FormatTimestampBr(entry.UpdatedAt)}");
        }
        sb.AppendLine("====================================================");
        sb.AppendLine();
        sb.Append(entry.Content ?? string.Empty);

        var dir = Path.GetDirectoryName(destinationFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllTextAsync(destinationFilePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);
        return OperationResult<string>.Ok(destinationFilePath, $"Anotação exportada para '{Path.GetFileName(destinationFilePath)}'.");
    }

    public (int Words, int Chars, int Images) ComputeMetrics(string? content, string? formattingJson)
    {
        var text = content ?? string.Empty;
        var chars = text.Length;
        var words = 0;
        var inWord = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                words++;
            }
        }

        var images = RichFormattingCodec.CountImagesInJson(formattingJson);
        return (words, chars, images);
    }
}
