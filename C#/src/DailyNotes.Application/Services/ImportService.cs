using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Application.Services;

public interface IImportService
{
    Task<LastImportInfoDto?> GetLastImportAsync(long userId, CancellationToken ct = default);
    Task<int> CountImportsAsync(long userId, CancellationToken ct = default);

    Task<ImportItemResultDto> ImportNoteFileAsync(
        User requester,
        string filePath,
        long? targetFolderId,
        ConflictResolution conflict = ConflictResolution.Skip,
        CancellationToken ct = default);

    Task<ImportBatchResultDto> ImportFolderToNotesAsync(
        User requester,
        string folderPath,
        long? targetFolderId,
        ConflictResolution conflict = ConflictResolution.Skip,
        IProgress<ImportProgressDto>? progress = null,
        CancellationToken ct = default);

    Task<ImportItemResultDto> ImportDiaryFileAsync(
        User requester,
        string filePath,
        ConflictResolution conflict = ConflictResolution.Skip,
        string? explicitDateIso = null,
        CancellationToken ct = default);

    Task<ImportBatchResultDto> ImportFolderToDiaryAsync(
        User requester,
        string folderPath,
        ConflictResolution conflict = ConflictResolution.Skip,
        IProgress<ImportProgressDto>? progress = null,
        CancellationToken ct = default);
}

public sealed class ImportService : IImportService
{
    public static readonly string[] SupportedNoteExtensions = [".txt", ".xml", ".bat", ".sql", ".doc", ".docx"];
    public static readonly string[] SupportedDiaryExtensions = [".txt", ".doc", ".docx"];

    private readonly IDocumentReader _reader;
    private readonly IDiaryService _diaryService;
    private readonly INoteService _noteService;
    private readonly IImportHistoryRepository _historyRepo;
    private readonly ILogger<ImportService> _logger;

    public ImportService(
        IDocumentReader reader,
        IDiaryService diaryService,
        INoteService noteService,
        IImportHistoryRepository historyRepo,
        ILogger<ImportService> logger)
    {
        _reader = reader;
        _diaryService = diaryService;
        _noteService = noteService;
        _historyRepo = historyRepo;
        _logger = logger;
    }

    public async Task<LastImportInfoDto?> GetLastImportAsync(long userId, CancellationToken ct = default)
    {
        var last = await _historyRepo.GetLastImportAsync(userId, ct);
        if (last is null) return null;

        var targetType = string.IsNullOrWhiteSpace(last.TargetType)
            ? (!string.IsNullOrWhiteSpace(last.EntryDate) ? "diary" : "note")
            : last.TargetType;

        return new LastImportInfoDto(
            Filename: last.Filename,
            FilePath: last.FilePath,
            TargetType: targetType,
            FolderId: last.FolderId,
            FolderName: string.IsNullOrWhiteSpace(last.FolderName) ? "Raiz (Sem pasta)" : last.FolderName,
            NoteId: last.NoteId,
            EntryDateIso: last.EntryDate,
            DateBr: DateFormatterBr.FormatDateBr(last.EntryDate),
            ImportedAt: DateFormatterBr.FormatTimestampBr(last.ImportedAt));
    }

    public Task<int> CountImportsAsync(long userId, CancellationToken ct = default) =>
        _historyRepo.CountImportsAsync(userId, ct);

    public async Task<ImportItemResultDto> ImportNoteFileAsync(
        User requester,
        string filePath,
        long? targetFolderId,
        ConflictResolution conflict = ConflictResolution.Skip,
        CancellationToken ct = default)
    {
        var filename = Path.GetFileName(filePath);
        var noteTitle = Path.GetFileNameWithoutExtension(filename).Trim();
        if (string.IsNullOrEmpty(noteTitle)) noteTitle = filename;

        var pathMap = await _noteService.GetFolderPathMapAsync(requester.Id, ct);
        var folderLabel = targetFolderId.HasValue
            ? pathMap.GetValueOrDefault(targetFolderId.Value, "Raiz (Sem pasta)")
            : "Raiz (Sem pasta)";

        DocumentReadResultDto read;
        try
        {
            read = await _reader.ReadDocumentAsync(filePath, ct);
        }
        catch (Exception ex)
        {
            return new ImportItemResultDto("error", filename, filePath, folderLabel, $"Erro ao ler arquivo: {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(read.Content))
        {
            return new ImportItemResultDto("skipped", filename, filePath, folderLabel, "Arquivo ignorado: conteúdo vazio.");
        }

        var existing = await _noteService.GetNoteByTitleInFolderAsync(requester.Id, targetFolderId, noteTitle, ct);
        if (existing is not null)
        {
            if (conflict == ConflictResolution.Skip)
            {
                return new ImportItemResultDto("skipped", filename, filePath, folderLabel,
                    $"Nota '{noteTitle}' já existe em '{folderLabel}'. Ignorado conforme política.", existing.Id);
            }

            if (conflict == ConflictResolution.Replace)
            {
                var rep = await _noteService.SaveNoteAsync(
                    requester.Id, existing.Id, targetFolderId, noteTitle, read.Content, read.FormattingJson, ct);
                if (!rep.Success || rep.Value is null)
                {
                    return new ImportItemResultDto("error", filename, filePath, folderLabel, rep.Message);
                }

                await RecordHistoryAsync(requester.Id, filename, filePath, string.Empty, "note", targetFolderId, folderLabel, rep.Value.Id, ct);
                return new ImportItemResultDto("imported", filename, filePath, folderLabel,
                    $"Nota '{noteTitle}' substituída com sucesso ({read.FormatOrEncoding}).", rep.Value.Id);
            }

            // Merge
            var nowStr = DateFormatterBr.CurrentTimestamp();
            var merged = $"{existing.Content.TrimEnd()}\n\n--- CONTEÚDO IMPORTADO ({filename} em {nowStr}) ---\n\n{read.Content.Trim()}";
            var mrg = await _noteService.SaveNoteAsync(requester.Id, existing.Id, targetFolderId, noteTitle, merged, null, ct);
            if (!mrg.Success || mrg.Value is null)
            {
                return new ImportItemResultDto("error", filename, filePath, folderLabel, mrg.Message);
            }

            await RecordHistoryAsync(requester.Id, filename, filePath, string.Empty, "note", targetFolderId, folderLabel, mrg.Value.Id, ct);
            return new ImportItemResultDto("imported", filename, filePath, folderLabel,
                $"Nota '{noteTitle}' mesclada com sucesso em '{folderLabel}'.", mrg.Value.Id);
        }

        var saved = await _noteService.SaveNoteAsync(requester.Id, null, targetFolderId, noteTitle, read.Content, read.FormattingJson, ct);
        if (!saved.Success || saved.Value is null)
        {
            return new ImportItemResultDto("error", filename, filePath, folderLabel, saved.Message);
        }

        await RecordHistoryAsync(requester.Id, filename, filePath, string.Empty, "note", targetFolderId, folderLabel, saved.Value.Id, ct);
        return new ImportItemResultDto("imported", filename, filePath, folderLabel,
            $"Nota '{noteTitle}' importada em '{folderLabel}' ({read.FormatOrEncoding}).", saved.Value.Id);
    }

    public async Task<ImportBatchResultDto> ImportFolderToNotesAsync(
        User requester,
        string folderPath,
        long? targetFolderId,
        ConflictResolution conflict = ConflictResolution.Skip,
        IProgress<ImportProgressDto>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            throw new DirectoryNotFoundException($"Pasta não encontrada: {folderPath}");
        }

        var files = Directory.EnumerateFiles(folderPath)
            .Where(f =>
            {
                var name = Path.GetFileName(f);
                return !name.StartsWith("~$", StringComparison.Ordinal) &&
                       SupportedNoteExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
            })
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();

        var pathMap = await _noteService.GetFolderPathMapAsync(requester.Id, ct);
        var folderLabel = targetFolderId.HasValue
            ? pathMap.GetValueOrDefault(targetFolderId.Value, "Raiz (Sem pasta)")
            : "Raiz (Sem pasta)";

        var details = new List<ImportItemResultDto>(files.Count);
        int imported = 0, skipped = 0, errors = 0;
        long? lastNoteId = null;

        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var fp = files[i];
            progress?.Report(new ImportProgressDto(i + 1, files.Count, Path.GetFileName(fp)));

            var res = await ImportNoteFileAsync(requester, fp, targetFolderId, conflict, ct);
            details.Add(res);
            switch (res.Status)
            {
                case "imported":
                    imported++;
                    if (res.NoteId.HasValue) lastNoteId = res.NoteId;
                    break;
                case "skipped": skipped++; break;
                default: errors++; break;
            }
        }

        return new ImportBatchResultDto(files.Count, imported, skipped, errors, folderLabel, lastNoteId, details);
    }

    public async Task<ImportItemResultDto> ImportDiaryFileAsync(
        User requester,
        string filePath,
        ConflictResolution conflict = ConflictResolution.Skip,
        string? explicitDateIso = null,
        CancellationToken ct = default)
    {
        var filename = Path.GetFileName(filePath);
        var dateIso = !string.IsNullOrWhiteSpace(explicitDateIso)
            ? explicitDateIso.Trim()
            : DateFormatterBr.ParseDateFromFilename(filename);

        if (string.IsNullOrWhiteSpace(dateIso) || !DateFormatterBr.TryParseIsoDate(dateIso, out _))
        {
            return new ImportItemResultDto("error", filename, filePath, "Diário",
                "Nome do arquivo não contém data reconhecida (ex.: '01 10 2026.txt' ou '2026-10-01.docx').");
        }

        var dateBr = DateFormatterBr.FormatDateBr(dateIso);

        DocumentReadResultDto read;
        try
        {
            read = await _reader.ReadDocumentAsync(filePath, ct);
        }
        catch (Exception ex)
        {
            return new ImportItemResultDto("error", filename, filePath, $"Diário ({dateBr})", $"Erro ao ler arquivo: {ex.Message}", null, dateIso);
        }

        if (string.IsNullOrWhiteSpace(read.Content))
        {
            return new ImportItemResultDto("skipped", filename, filePath, $"Diário ({dateBr})", "Arquivo ignorado: conteúdo vazio.", null, dateIso);
        }

        var existing = await _diaryService.GetEntryByDateAsync(requester, requester.Id, dateIso, ct);
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.Content))
        {
            if (conflict == ConflictResolution.Skip)
            {
                return new ImportItemResultDto("skipped", filename, filePath, $"Diário ({dateBr})",
                    $"Anotação de {dateBr} já existe. Ignorado conforme política.", null, dateIso);
            }

            if (conflict == ConflictResolution.Replace)
            {
                var rep = await _diaryService.SaveEntryAsync(requester, requester.Id, dateIso, read.Content, read.FormattingJson, ct);
                if (!rep.Success) return new ImportItemResultDto("error", filename, filePath, $"Diário ({dateBr})", rep.Message, null, dateIso);

                await RecordHistoryAsync(requester.Id, filename, filePath, dateIso, "diary", null, string.Empty, null, ct);
                return new ImportItemResultDto("imported", filename, filePath, $"Diário ({dateBr})",
                    $"Anotação de {dateBr} substituída com sucesso ({read.FormatOrEncoding}).", null, dateIso);
            }

            var nowStr = DateFormatterBr.CurrentTimestamp();
            var merged = $"{existing.Content.TrimEnd()}\n\n--- CONTEÚDO IMPORTADO ({filename} em {nowStr}) ---\n\n{read.Content.Trim()}";
            var mrg = await _diaryService.SaveEntryAsync(requester, requester.Id, dateIso, merged, null, ct);
            if (!mrg.Success) return new ImportItemResultDto("error", filename, filePath, $"Diário ({dateBr})", mrg.Message, null, dateIso);

            await RecordHistoryAsync(requester.Id, filename, filePath, dateIso, "diary", null, string.Empty, null, ct);
            return new ImportItemResultDto("imported", filename, filePath, $"Diário ({dateBr})",
                $"Anotação de {dateBr} mesclada com sucesso.", null, dateIso);
        }

        var saved = await _diaryService.SaveEntryAsync(requester, requester.Id, dateIso, read.Content, read.FormattingJson, ct);
        if (!saved.Success) return new ImportItemResultDto("error", filename, filePath, $"Diário ({dateBr})", saved.Message, null, dateIso);

        await RecordHistoryAsync(requester.Id, filename, filePath, dateIso, "diary", null, string.Empty, null, ct);
        return new ImportItemResultDto("imported", filename, filePath, $"Diário ({dateBr})",
            $"Anotação de {dateBr} importada com sucesso ({read.FormatOrEncoding}).", null, dateIso);
    }

    public async Task<ImportBatchResultDto> ImportFolderToDiaryAsync(
        User requester,
        string folderPath,
        ConflictResolution conflict = ConflictResolution.Skip,
        IProgress<ImportProgressDto>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            throw new DirectoryNotFoundException($"Pasta não encontrada: {folderPath}");
        }

        var files = Directory.EnumerateFiles(folderPath)
            .Where(f =>
            {
                var name = Path.GetFileName(f);
                return !name.StartsWith("~$", StringComparison.Ordinal) &&
                       SupportedDiaryExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
            })
            .OrderBy(f => DateFormatterBr.ParseDateFromFilename(Path.GetFileName(f)) ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();

        var details = new List<ImportItemResultDto>(files.Count);
        int imported = 0, skipped = 0, errors = 0;

        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var fp = files[i];
            progress?.Report(new ImportProgressDto(i + 1, files.Count, Path.GetFileName(fp)));

            var res = await ImportDiaryFileAsync(requester, fp, conflict, null, ct);
            details.Add(res);
            switch (res.Status)
            {
                case "imported": imported++; break;
                case "skipped": skipped++; break;
                default: errors++; break;
            }
        }

        return new ImportBatchResultDto(files.Count, imported, skipped, errors, "Diário do Dia", null, details);
    }

    private async Task RecordHistoryAsync(
        long userId,
        string filename,
        string filePath,
        string entryDateIso,
        string targetType,
        long? folderId,
        string folderName,
        long? noteId,
        CancellationToken ct)
    {
        try
        {
            await _historyRepo.RecordImportAsync(new ImportHistoryEntry
            {
                UserId = userId,
                Filename = filename,
                FilePath = filePath,
                EntryDate = entryDateIso,
                TargetType = targetType,
                FolderId = folderId,
                FolderName = folderName,
                NoteId = noteId,
                ImportedAt = DateFormatterBr.CurrentTimestamp()
            }, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Não foi possível gravar import_history para '{Filename}'.", filename);
        }
    }
}
