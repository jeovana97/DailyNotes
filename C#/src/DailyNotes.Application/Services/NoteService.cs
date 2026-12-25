using System.Text;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.RichEditor;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Application.Services;

public interface INoteService
{
    Task<NoteFolder?> GetFolderAsync(long userId, long folderId, CancellationToken ct = default);
    Task<IReadOnlyList<NoteFolder>> ListFoldersAsync(long userId, CancellationToken ct = default);
    Task<Dictionary<long, string>> GetFolderPathMapAsync(long userId, CancellationToken ct = default);
    Task<IReadOnlyList<FolderOptionDto>> GetFolderTreeOptionsAsync(long userId, long? excludeFolderId = null, CancellationToken ct = default);
    Task<IReadOnlyList<long>> GetDescendantFolderIdsAsync(long userId, long folderId, CancellationToken ct = default);

    Task<OperationResult<NoteFolder>> CreateFolderAsync(long userId, string name, long? parentId = null, CancellationToken ct = default);
    Task<OperationResult<NoteFolder>> UpdateFolderAsync(long userId, long folderId, string newName, long? newParentId, CancellationToken ct = default);
    Task<OperationResult<NoteFolder>> MoveFolderAsync(long userId, long folderId, long? newParentId, CancellationToken ct = default);
    Task<OperationResult<int>> SetFolderIgnoreInSearchAsync(long userId, long folderId, bool ignoreInSearch, bool includeSubfolders = false, CancellationToken ct = default);
    Task<OperationResult> DeleteFolderAsync(long userId, long folderId, CancellationToken ct = default);

    Task<NoteItem?> GetNoteAsync(long userId, long noteId, CancellationToken ct = default);
    Task<NoteItem?> GetNoteByTitleInFolderAsync(long userId, long? folderId, string title, CancellationToken ct = default);
    Task<IReadOnlyList<NoteSummaryDto>> ListNoteSummariesAsync(long userId, long? folderId = null, bool filterByFolder = false, CancellationToken ct = default);
    Task<IReadOnlyList<NoteSummaryDto>> SearchNotesByTitleAsync(long userId, string query, CancellationToken ct = default);

    Task<OperationResult<NoteItem>> SaveNoteAsync(
        long userId,
        long? noteId,
        long? folderId,
        string title,
        string content,
        string? formattingJson = null,
        CancellationToken ct = default);

    Task<OperationResult> MoveNoteAsync(long userId, long noteId, long? targetFolderId, CancellationToken ct = default);
    Task<OperationResult> DeleteNoteAsync(long userId, long noteId, CancellationToken ct = default);
    Task<OperationResult<string>> ExportNoteAsync(NoteItem note, string destinationPath, CancellationToken ct = default);
}

public sealed class NoteService : INoteService
{
    private readonly INoteRepository _repo;
    private readonly IImageService? _imageService;
    private readonly ILogger<NoteService> _logger;

    public NoteService(
        INoteRepository repo,
        ILogger<NoteService> logger,
        IImageService? imageService = null)
    {
        _repo = repo;
        _logger = logger;
        _imageService = imageService;
    }

    public Task<NoteFolder?> GetFolderAsync(long userId, long folderId, CancellationToken ct = default) =>
        _repo.GetFolderByIdAsync(userId, folderId, ct);

    public Task<IReadOnlyList<NoteFolder>> ListFoldersAsync(long userId, CancellationToken ct = default) =>
        _repo.ListFoldersAsync(userId, ct);

    public async Task<Dictionary<long, string>> GetFolderPathMapAsync(long userId, CancellationToken ct = default)
    {
        var folders = await _repo.ListFoldersAsync(userId, ct);
        return BuildFolderPathMap(folders);
    }

    public async Task<IReadOnlyList<long>> GetDescendantFolderIdsAsync(long userId, long folderId, CancellationToken ct = default)
    {
        var folders = await _repo.ListFoldersAsync(userId, ct);
        return CollectDescendantIds(folders, folderId);
    }

    public async Task<IReadOnlyList<FolderOptionDto>> GetFolderTreeOptionsAsync(
        long userId,
        long? excludeFolderId = null,
        CancellationToken ct = default)
    {
        var folders = await _repo.ListFoldersAsync(userId, ct);
        var excluded = new HashSet<long>();
        if (excludeFolderId.HasValue)
        {
            excluded.Add(excludeFolderId.Value);
            foreach (var d in CollectDescendantIds(folders, excludeFolderId.Value))
            {
                excluded.Add(d);
            }
        }

        var pathMap = BuildFolderPathMap(folders);
        var byParent = folders
            .Where(f => !excluded.Contains(f.Id))
            .GroupBy(f => f.ParentId ?? -1)
            .ToDictionary(g => g.Key, g => g.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList());

        // Identifica nomes repetidos para desambiguação (paridade com note_service.py)
        var nameCounts = folders
            .Where(f => !excluded.Contains(f.Id))
            .GroupBy(f => f.NameNormalized, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var options = new List<FolderOptionDto>
        {
            new(null, "📁 Sem pasta (Raiz)", "Raiz", 0, false)
        };

        var usedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Traverse(long parentKey, int depth)
        {
            if (!byParent.TryGetValue(parentKey, out var children)) return;

            foreach (var folder in children)
            {
                var fullPath = pathMap.GetValueOrDefault(folder.Id, folder.Name);
                var ignoreTag = folder.IgnoreInSearch ? " 🚫" : string.Empty;
                var label = depth == 0
                    ? (nameCounts.GetValueOrDefault(folder.NameNormalized) > 1
                        ? $"📁 {folder.Name} (Raiz){ignoreTag}"
                        : $"📁 {folder.Name}{ignoreTag}")
                    : $"{new string(' ', depth * 2)}↳ 📂 {fullPath}{ignoreTag}";

                if (!usedLabels.Add(label))
                {
                    label = $"{label} [#{folder.Id}]";
                    usedLabels.Add(label);
                }

                options.Add(new FolderOptionDto(folder.Id, label, fullPath, depth, folder.IgnoreInSearch));
                Traverse(folder.Id, depth + 1);
            }
        }

        Traverse(-1, 0);
        return options;
    }

    public async Task<OperationResult<NoteFolder>> CreateFolderAsync(
        long userId,
        string name,
        long? parentId = null,
        CancellationToken ct = default)
    {
        var cleanName = (name ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanName))
        {
            return OperationResult<NoteFolder>.Fail("Informe um nome para a pasta.");
        }

        if (parentId.HasValue)
        {
            var parent = await _repo.GetFolderByIdAsync(userId, parentId.Value, ct);
            if (parent is null)
            {
                return OperationResult<NoteFolder>.Fail("A pasta pai selecionada não existe.");
            }
        }

        var nameNorm = TextNormalizer.NormalizeText(cleanName);
        var sibling = await _repo.GetSiblingFolderByNormalizedNameAsync(userId, parentId, nameNorm, null, ct);
        if (sibling is not null)
        {
            return OperationResult<NoteFolder>.Fail("Já existe uma pasta com este nome neste mesmo nível.");
        }

        var now = DateFormatterBr.CurrentTimestamp();
        var folder = new NoteFolder
        {
            UserId = userId,
            ParentId = parentId,
            Name = cleanName,
            NameNormalized = nameNorm,
            IgnoreInSearch = false,
            CreatedAt = now,
            UpdatedAt = now
        };

        folder.Id = await _repo.InsertFolderAsync(folder, ct);
        _logger.LogInformation("Pasta criada: {Name} (Id={FolderId}, ParentId={ParentId})", folder.Name, folder.Id, folder.ParentId);
        return OperationResult<NoteFolder>.Ok(folder, $"Pasta '{folder.Name}' criada com sucesso!");
    }

    public async Task<OperationResult<NoteFolder>> UpdateFolderAsync(
        long userId,
        long folderId,
        string newName,
        long? newParentId,
        CancellationToken ct = default)
    {
        var existing = await _repo.GetFolderByIdAsync(userId, folderId, ct);
        if (existing is null)
        {
            return OperationResult<NoteFolder>.Fail("Pasta não encontrada.");
        }

        var cleanName = (newName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanName))
        {
            return OperationResult<NoteFolder>.Fail("Informe um nome válido para a pasta.");
        }

        // Proteção contra ciclos (estritamente por ID!)
        if (newParentId.HasValue)
        {
            if (newParentId.Value == folderId)
            {
                return OperationResult<NoteFolder>.Fail("Uma pasta não pode ser movida para dentro de si mesma.");
            }

            var allFolders = await _repo.ListFoldersAsync(userId, ct);
            if (!allFolders.Any(f => f.Id == newParentId.Value))
            {
                return OperationResult<NoteFolder>.Fail("A pasta de destino selecionada não existe.");
            }

            var descendants = CollectDescendantIds(allFolders, folderId);
            if (descendants.Contains(newParentId.Value))
            {
                return OperationResult<NoteFolder>.Fail("Não é possível mover uma pasta para dentro de uma de suas próprias subpastas.");
            }
        }

        var nameNorm = TextNormalizer.NormalizeText(cleanName);
        var sibling = await _repo.GetSiblingFolderByNormalizedNameAsync(userId, newParentId, nameNorm, excludeFolderId: folderId, ct);
        if (sibling is not null)
        {
            return OperationResult<NoteFolder>.Fail("Já existe outra pasta com este nome no destino escolhido.");
        }

        var now = DateFormatterBr.CurrentTimestamp();
        await _repo.UpdateFolderAsync(userId, folderId, cleanName, nameNorm, newParentId, now, ct);

        existing.Name = cleanName;
        existing.NameNormalized = nameNorm;
        existing.ParentId = newParentId;
        existing.UpdatedAt = now;
        return OperationResult<NoteFolder>.Ok(existing, "Pasta atualizada com sucesso!");
    }

    public async Task<OperationResult<NoteFolder>> MoveFolderAsync(
        long userId,
        long folderId,
        long? newParentId,
        CancellationToken ct = default)
    {
        var existing = await _repo.GetFolderByIdAsync(userId, folderId, ct);
        if (existing is null)
        {
            return OperationResult<NoteFolder>.Fail("Pasta não encontrada.");
        }

        return await UpdateFolderAsync(userId, folderId, existing.Name, newParentId, ct);
    }

    public async Task<OperationResult<int>> SetFolderIgnoreInSearchAsync(
        long userId,
        long folderId,
        bool ignoreInSearch,
        bool includeSubfolders = false,
        CancellationToken ct = default)
    {
        var existing = await _repo.GetFolderByIdAsync(userId, folderId, ct);
        if (existing is null)
        {
            return OperationResult<int>.Fail("Pasta não encontrada.");
        }

        var targetIds = new List<long> { folderId };
        if (includeSubfolders)
        {
            var allFolders = await _repo.ListFoldersAsync(userId, ct);
            targetIds.AddRange(CollectDescendantIds(allFolders, folderId));
        }

        await _repo.UpdateFoldersIgnoreInSearchAsync(userId, targetIds, ignoreInSearch, DateFormatterBr.CurrentTimestamp(), ct);

        var actionText = ignoreInSearch ? "ignorada(s) na Pesquisa Avançada" : "incluída(s) novamente na Pesquisa Avançada";
        return OperationResult<int>.Ok(targetIds.Count, $"{targetIds.Count} pasta(s) {actionText}.");
    }

    public async Task<OperationResult> DeleteFolderAsync(long userId, long folderId, CancellationToken ct = default)
    {
        var deleted = await _repo.DeleteFolderAsync(userId, folderId, ct);
        if (!deleted)
        {
            return OperationResult.Fail("Pasta não encontrada.");
        }

        if (_imageService is not null)
        {
            _ = Task.Run(() => _imageService.CleanupUnlinkedImagesAsync(CancellationToken.None));
        }

        return OperationResult.Ok("Pasta e conteúdos vinculados excluídos com sucesso.");
    }

    public Task<NoteItem?> GetNoteAsync(long userId, long noteId, CancellationToken ct = default) =>
        _repo.GetNoteByIdAsync(userId, noteId, ct);

    public Task<NoteItem?> GetNoteByTitleInFolderAsync(long userId, long? folderId, string title, CancellationToken ct = default) =>
        _repo.GetNoteByTitleInFolderAsync(userId, folderId, TextNormalizer.NormalizeText(title), ct);

    public Task<IReadOnlyList<NoteSummaryDto>> ListNoteSummariesAsync(
        long userId,
        long? folderId = null,
        bool filterByFolder = false,
        CancellationToken ct = default) =>
        _repo.ListNoteSummariesAsync(userId, folderId, filterByFolder, ct);

    public Task<IReadOnlyList<NoteSummaryDto>> SearchNotesByTitleAsync(
        long userId,
        string query,
        CancellationToken ct = default)
    {
        var norm = TextNormalizer.NormalizeText(query);
        if (string.IsNullOrEmpty(norm))
        {
            return _repo.ListNoteSummariesAsync(userId, null, false, ct);
        }

        return _repo.SearchNoteSummariesByTitleAsync(userId, norm, ct);
    }

    public async Task<OperationResult<NoteItem>> SaveNoteAsync(
        long userId,
        long? noteId,
        long? folderId,
        string title,
        string content,
        string? formattingJson = null,
        CancellationToken ct = default)
    {
        var cleanTitle = (title ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanTitle))
        {
            return OperationResult<NoteItem>.Fail("Informe um nome/título para a nota.");
        }

        if (folderId.HasValue)
        {
            var folder = await _repo.GetFolderByIdAsync(userId, folderId.Value, ct);
            if (folder is null)
            {
                return OperationResult<NoteItem>.Fail("A pasta selecionada não existe.");
            }
        }

        var normContentText = (content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var now = DateFormatterBr.CurrentTimestamp();

        var item = new NoteItem
        {
            Id = noteId ?? 0,
            UserId = userId,
            FolderId = folderId,
            Title = cleanTitle,
            TitleNormalized = TextNormalizer.NormalizeText(cleanTitle),
            Content = normContentText,
            ContentNormalized = TextNormalizer.NormalizeText(normContentText),
            FormattingJson = formattingJson ?? string.Empty,
            CreatedAt = now,
            UpdatedAt = now
        };

        if (noteId.HasValue && noteId.Value > 0)
        {
            await _repo.UpdateNoteAsync(item, preserveExistingFormatting: formattingJson is null, ct);
        }
        else
        {
            item.Id = await _repo.InsertNoteAsync(item, ct);
        }

        if (_imageService is not null && formattingJson is not null)
        {
            var images = RichFormattingCodec.Parse(string.Empty, formattingJson).Images;
            await _imageService.SyncOwnerImagesAsync("note", item.Id, images, ct);
        }

        var saved = await _repo.GetNoteByIdAsync(userId, item.Id, ct) ?? item;
        return OperationResult<NoteItem>.Ok(saved, "Nota salva com sucesso!");
    }

    public async Task<OperationResult> MoveNoteAsync(
        long userId,
        long noteId,
        long? targetFolderId,
        CancellationToken ct = default)
    {
        try
        {
            if (targetFolderId.HasValue)
            {
                var folder = await _repo.GetFolderByIdAsync(userId, targetFolderId.Value, ct);
                if (folder is null)
                {
                    return OperationResult.Fail("A pasta de destino não foi encontrada.");
                }
            }

            // Movimentação cirúrgica e transacional O(1): altera apenas folder_id + updated_at,
            // preservando ID, conteúdo, formatação, imagens, histórico e índice FTS5.
            var moved = await _repo.MoveNoteOnlyAsync(userId, noteId, targetFolderId, DateFormatterBr.CurrentTimestamp(), ct);
            if (!moved)
            {
                return OperationResult.Fail("Nota não encontrada ou não foi possível mover para a pasta de destino.");
            }

            _logger.LogInformation("Nota movida: NoteId={NoteId}, TargetFolderId={TargetFolderId}", noteId, targetFolderId);
            return OperationResult.Ok("Nota movida com sucesso!");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro ao mover nota NoteId={NoteId} para TargetFolderId={TargetFolderId}", noteId, targetFolderId);
            return OperationResult.Fail("Ocorreu um erro ao mover a nota. Ela foi mantida na pasta original.");
        }
    }

    public async Task<OperationResult> DeleteNoteAsync(long userId, long noteId, CancellationToken ct = default)
    {
        var deleted = await _repo.DeleteNoteAsync(userId, noteId, ct);
        if (!deleted)
        {
            return OperationResult.Fail("Nota não encontrada.");
        }

        if (_imageService is not null)
        {
            _ = Task.Run(() => _imageService.CleanupUnlinkedImagesAsync(CancellationToken.None));
        }

        return OperationResult.Ok("Nota excluída com sucesso.");
    }

    public async Task<OperationResult<string>> ExportNoteAsync(NoteItem note, string destinationPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return OperationResult<string>.Fail("Caminho de destino inválido.");
        }

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        await File.WriteAllTextAsync(destinationPath, note.Content ?? string.Empty, new UTF8Encoding(false), ct);
        return OperationResult<string>.Ok(destinationPath, $"Nota exportada para '{Path.GetFileName(destinationPath)}'.");
    }

    // =========================================================================
    // Helpers de Árvore de Pastas em Memória (sem N+1)
    // =========================================================================

    public static Dictionary<long, string> BuildFolderPathMap(IReadOnlyList<NoteFolder> folders)
    {
        var byId = folders.ToDictionary(f => f.Id);
        var cache = new Dictionary<long, string>(folders.Count);

        string ResolvePath(long id, HashSet<long> visiting)
        {
            if (cache.TryGetValue(id, out var cached)) return cached;
            if (!byId.TryGetValue(id, out var folder)) return string.Empty;
            if (!visiting.Add(id)) return folder.Name; // guarda contra ciclos corruptos legados

            var path = folder.ParentId.HasValue && byId.ContainsKey(folder.ParentId.Value)
                ? $"{ResolvePath(folder.ParentId.Value, visiting)} / {folder.Name}"
                : folder.Name;

            cache[id] = path;
            return path;
        }

        foreach (var f in folders)
        {
            ResolvePath(f.Id, []);
        }

        return cache;
    }

    public static List<long> CollectDescendantIds(IReadOnlyList<NoteFolder> folders, long rootFolderId)
    {
        var childrenByParent = folders
            .Where(f => f.ParentId.HasValue)
            .GroupBy(f => f.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(f => f.Id).ToList());

        var result = new List<long>();
        var queue = new Queue<long>();
        var visited = new HashSet<long> { rootFolderId };
        queue.Enqueue(rootFolderId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!childrenByParent.TryGetValue(current, out var children)) continue;

            foreach (var childId in children)
            {
                if (visited.Add(childId))
                {
                    result.Add(childId);
                    queue.Enqueue(childId);
                }
            }
        }

        return result;
    }
}
