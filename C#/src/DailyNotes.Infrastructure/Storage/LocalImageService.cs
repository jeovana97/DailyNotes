using System.Collections.Concurrent;
using System.Security.Cryptography;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.RichEditor;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;
using DailyNotes.Infrastructure.Persistence;
using Dapper;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Infrastructure.Storage;

/// <summary>
/// Armazenamento externo de imagens das anotações em <c>images/YYYY/MM/&lt;hash24&gt;.&lt;ext&gt;</c>
/// com deduplicação SHA-256, escrita atômica, validação de assinatura binária, proteção de sessão
/// e sincronização relacional (<c>note_images</c> / <c>note_image_links</c>).
/// </summary>
public sealed class LocalImageService : IImageService
{
    private readonly IAppPaths _paths;
    private readonly ISqliteConnectionFactory _connectionFactory;
    private readonly ILogger<LocalImageService> _logger;
    private readonly ConcurrentDictionary<string, byte> _pendingPaths = new(StringComparer.OrdinalIgnoreCase);

    public string ImagesRootDirectory => _paths.ImagesDirectory;

    public LocalImageService(
        IAppPaths paths,
        ISqliteConnectionFactory connectionFactory,
        ILogger<LocalImageService> logger)
    {
        _paths = paths;
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    public void RegisterPendingPath(string relativePath)
    {
        var norm = RichFormattingCodec.NormalizeRelativeImagePath(relativePath);
        if (!string.IsNullOrEmpty(norm))
        {
            _pendingPaths.TryAdd(norm, 1);
        }
    }

    public void UnregisterPendingPaths(IEnumerable<string> relativePaths)
    {
        foreach (var p in relativePaths)
        {
            var norm = RichFormattingCodec.NormalizeRelativeImagePath(p);
            if (!string.IsNullOrEmpty(norm))
            {
                _pendingPaths.TryRemove(norm, out _);
            }
        }
    }

    public string ResolveAbsolutePath(string relativePath)
    {
        var norm = RichFormattingCodec.NormalizeRelativeImagePath(relativePath);
        if (string.IsNullOrEmpty(norm)) return string.Empty;

        var sub = norm.StartsWith("images/", StringComparison.OrdinalIgnoreCase)
            ? norm["images/".Length..]
            : norm;

        var rootFull = Path.GetFullPath(_paths.ImagesDirectory);
        var combined = Path.GetFullPath(Path.Combine(rootFull, sub.Replace('/', Path.DirectorySeparatorChar)));

        // Proteção estrita contra path traversal
        if (!combined.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return combined;
    }

    public async Task<OperationResult<NoteImage>> ImportImageFileAsync(string sourceFilePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            return OperationResult<NoteImage>.Fail("Arquivo de imagem não encontrado.");
        }

        var bytes = await File.ReadAllBytesAsync(sourceFilePath, ct);
        return await ImportImageBytesAsync(bytes, Path.GetFileName(sourceFilePath), ct);
    }

    public async Task<OperationResult<NoteImage>> ImportImageBytesAsync(
        byte[] imageBytes,
        string? originalName = null,
        CancellationToken ct = default)
    {
        if (imageBytes is null || imageBytes.Length < 12)
        {
            return OperationResult<NoteImage>.Fail("Dados de imagem vazios ou inválidos.");
        }

        if (!TryInspectImageHeader(imageBytes, out var ext, out var mime, out var width, out var height))
        {
            return OperationResult<NoteImage>.Fail("Formato de imagem não suportado. Use PNG, JPG, GIF, BMP ou WEBP.");
        }

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(imageBytes));
        var cleanName = string.IsNullOrWhiteSpace(originalName)
            ? $"print_{DateTime.Now:yyyyMMdd_HHmmss}{ext}"
            : Path.GetFileName(originalName.Trim());

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        // 1. Deduplicação SHA-256 + auto-cura se o arquivo físico sumiu ou divergiu
        var existing = await conn.QueryFirstOrDefaultAsync<NoteImage>(new CommandDefinition(
            """
            SELECT id AS Id, relative_path AS RelativePath, original_name AS OriginalName,
                   file_hash AS FileHash, mime_type AS MimeType, file_size AS FileSize,
                   width AS Width, height AS Height, created_at AS CreatedAt
            FROM note_images
            WHERE file_hash = @Hash
            ORDER BY id ASC LIMIT 1
            """,
            new { Hash = sha256 },
            cancellationToken: ct));

        if (existing is not null)
        {
            var existingAbs = ResolveAbsolutePath(existing.RelativePath);
            if (!string.IsNullOrEmpty(existingAbs))
            {
                var needsRewrite = !File.Exists(existingAbs) || new FileInfo(existingAbs).Length != imageBytes.Length;
                if (needsRewrite)
                {
                    await WriteFileAtomicallyAsync(existingAbs, imageBytes, ct);
                }

                RegisterPendingPath(existing.RelativePath);
                return OperationResult<NoteImage>.Ok(existing);
            }
        }

        // 2. Novo caminho POSIX: images/YYYY/MM/<hash24>.<ext> (ou 64 chars se houver colisão)
        var now = DateTime.Now;
        var year = now.ToString("yyyy");
        var month = now.ToString("MM");
        var relPath = $"images/{year}/{month}/{sha256[..24]}{ext}";
        var absPath = ResolveAbsolutePath(relPath);

        if (File.Exists(absPath))
        {
            var diskHash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(absPath, ct)));
            if (!string.Equals(diskHash, sha256, StringComparison.Ordinal))
            {
                relPath = $"images/{year}/{month}/{sha256}{ext}";
                absPath = ResolveAbsolutePath(relPath);
            }
        }

        await WriteFileAtomicallyAsync(absPath, imageBytes, ct);

        var createdAt = DateFormatterBr.CurrentTimestamp();
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO note_images (relative_path, original_name, file_hash, mime_type, file_size, width, height, created_at)
            VALUES (@RelativePath, @OriginalName, @FileHash, @MimeType, @FileSize, @Width, @Height, @CreatedAt)
            ON CONFLICT(relative_path) DO UPDATE SET
                file_size = excluded.file_size,
                width = excluded.width,
                height = excluded.height;
            SELECT id FROM note_images WHERE relative_path = @RelativePath;
            """,
            new
            {
                RelativePath = relPath,
                OriginalName = cleanName,
                FileHash = sha256,
                MimeType = mime,
                FileSize = imageBytes.Length,
                Width = width,
                Height = height,
                CreatedAt = createdAt
            },
            cancellationToken: ct));

        var img = new NoteImage
        {
            Id = id,
            RelativePath = relPath,
            OriginalName = cleanName,
            FileHash = sha256,
            MimeType = mime,
            FileSize = imageBytes.Length,
            Width = width,
            Height = height,
            CreatedAt = createdAt
        };

        RegisterPendingPath(relPath);
        _logger.LogInformation("Imagem importada: {RelPath} ({Size} bytes, {W}x{H})", relPath, imageBytes.Length, width, height);
        return OperationResult<NoteImage>.Ok(img);
    }

    public async Task<NoteImage?> GetByRelativePathAsync(string relativePath, CancellationToken ct = default)
    {
        var norm = RichFormattingCodec.NormalizeRelativeImagePath(relativePath);
        if (string.IsNullOrEmpty(norm)) return null;

        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<NoteImage>(new CommandDefinition(
            """
            SELECT id AS Id, relative_path AS RelativePath, original_name AS OriginalName,
                   file_hash AS FileHash, mime_type AS MimeType, file_size AS FileSize,
                   width AS Width, height AS Height, created_at AS CreatedAt
            FROM note_images
            WHERE relative_path = @Path
            """,
            new { Path = norm },
            cancellationToken: ct));
    }

    public async Task SyncOwnerImagesAsync(
        string ownerType,
        long ownerId,
        IReadOnlyList<RichImagePlacement> placements,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        // Fast-path: se não há novas imagens e nem links existentes, não toca no disco nem cria transação
        var existingLinks = (await conn.QueryAsync<(long ImageId, string RelativePath)>(new CommandDefinition(
            """
            SELECT l.image_id, i.relative_path
            FROM note_image_links l
            JOIN note_images i ON i.id = l.image_id
            WHERE l.owner_type = @OwnerType AND l.owner_id = @OwnerId
            """,
            new { OwnerType = ownerType, OwnerId = ownerId },
            cancellationToken: ct))).ToList();

        if (existingLinks.Count == 0 && placements.Count == 0)
        {
            return;
        }

        var now = DateFormatterBr.CurrentTimestamp();
        await using var tx = await conn.BeginTransactionAsync(ct);

        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM note_image_links WHERE owner_type = @OwnerType AND owner_id = @OwnerId",
            new { OwnerType = ownerType, OwnerId = ownerId },
            transaction: tx,
            cancellationToken: ct));

        var desiredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in placements)
        {
            var rel = RichFormattingCodec.NormalizeRelativeImagePath(p.RelativePath);
            if (string.IsNullOrEmpty(rel) || !desiredPaths.Add(rel)) continue;

            var imageId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                "SELECT id FROM note_images WHERE relative_path = @Path",
                new { Path = rel },
                transaction: tx,
                cancellationToken: ct));

            if (imageId.HasValue)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT OR IGNORE INTO note_image_links (image_id, owner_type, owner_id, position_index, created_at)
                    VALUES (@ImageId, @OwnerType, @OwnerId, @Pos, @Now)
                    """,
                    new { ImageId = imageId.Value, OwnerType = ownerType, OwnerId = ownerId, Pos = p.PositionIndex, Now = now },
                    transaction: tx,
                    cancellationToken: ct));
            }
        }

        await tx.CommitAsync(ct);
        UnregisterPendingPaths(desiredPaths);

        // Só dispara limpeza de órfãs em background se alguma imagem anteriormente vinculada foi removida
        var anyRemoved = existingLinks.Any(e => !desiredPaths.Contains(e.RelativePath));
        if (anyRemoved)
        {
            _ = Task.Run(() => CleanupUnlinkedImagesAsync(CancellationToken.None));
        }
    }

    public async Task<int> CleanupUnlinkedImagesAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);

        // Defesa em profundidade: remove links de donos inexistentes e coleta 100% das referências em uso
        await conn.ExecuteAsync(new CommandDefinition(
            """
            DELETE FROM note_image_links
            WHERE (owner_type = 'diary' AND owner_id NOT IN (SELECT id FROM diaries))
               OR (owner_type = 'note' AND owner_id NOT IN (SELECT id FROM notes))
            """,
            cancellationToken: ct));

        var keepPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var linked = await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT DISTINCT i.relative_path FROM note_images i JOIN note_image_links l ON l.image_id = i.id",
            cancellationToken: ct));
        foreach (var p in linked) keepPaths.Add(RichFormattingCodec.NormalizeRelativeImagePath(p));

        var diaryJsons = await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT formatting_json FROM diaries WHERE formatting_json LIKE '%\"images\"%'",
            cancellationToken: ct));
        var noteJsons = await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT formatting_json FROM notes WHERE formatting_json LIKE '%\"images\"%'",
            cancellationToken: ct));

        foreach (var json in diaryJsons.Concat(noteJsons))
        {
            foreach (var img in RichFormattingCodec.Parse(string.Empty, json).Images)
            {
                keepPaths.Add(RichFormattingCodec.NormalizeRelativeImagePath(img.RelativePath));
            }
        }

        foreach (var pending in _pendingPaths.Keys)
        {
            keepPaths.Add(pending);
        }

        var allDbImages = (await conn.QueryAsync<(long Id, string RelativePath)>(new CommandDefinition(
            "SELECT id, relative_path FROM note_images",
            cancellationToken: ct))).ToList();

        var removedCount = 0;
        foreach (var (id, rel) in allDbImages)
        {
            var norm = RichFormattingCodec.NormalizeRelativeImagePath(rel);
            if (keepPaths.Contains(norm)) continue;

            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM note_images WHERE id = @Id",
                new { Id = id },
                cancellationToken: ct));

            var abs = ResolveAbsolutePath(norm);
            if (!string.IsNullOrEmpty(abs) && File.Exists(abs))
            {
                try { File.Delete(abs); } catch { }
            }

            removedCount++;
        }

        return removedCount;
    }

    private static async Task WriteFileAtomicallyAsync(string destinationPath, byte[] bytes, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        var tmpPath = $"{destinationPath}.tmp.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}";
        await File.WriteAllBytesAsync(tmpPath, bytes, ct);
        File.Move(tmpPath, destinationPath, overwrite: true);
    }

    /// <summary>
    /// Valida assinatura binária e extrai dimensões reais em O(1) para PNG, JPEG, GIF, BMP e WEBP.
    /// </summary>
    public static bool TryInspectImageHeader(byte[] bytes, out string ext, out string mime, out int width, out int height)
    {
        ext = string.Empty;
        mime = string.Empty;
        width = 0;
        height = 0;

        if (bytes.Length < 12) return false;

        // PNG
        if (bytes.Length >= 24 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            ext = ".png";
            mime = "image/png";
            width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            return width > 0 && height > 0;
        }

        // JPEG
        if (bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            ext = ".jpg";
            mime = "image/jpeg";
            var pos = 2;
            while (pos + 9 < bytes.Length)
            {
                if (bytes[pos] != 0xFF) { pos++; continue; }
                var marker = bytes[pos + 1];
                if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3)
                {
                    height = (bytes[pos + 5] << 8) | bytes[pos + 6];
                    width = (bytes[pos + 7] << 8) | bytes[pos + 8];
                    return width > 0 && height > 0;
                }
                if (marker is 0xD8 or 0xD9 or 0x01 || (marker >= 0xD0 && marker <= 0xD7))
                {
                    pos += 2;
                    continue;
                }
                if (pos + 4 >= bytes.Length) break;
                var segLen = (bytes[pos + 2] << 8) | bytes[pos + 3];
                if (segLen < 2) break;
                pos += 2 + segLen;
            }
            return true;
        }

        // GIF
        if (bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8')
        {
            ext = ".gif";
            mime = "image/gif";
            width = bytes[6] | (bytes[7] << 8);
            height = bytes[8] | (bytes[9] << 8);
            return width > 0 && height > 0;
        }

        // BMP
        if (bytes.Length >= 26 && bytes[0] == 'B' && bytes[1] == 'M')
        {
            ext = ".bmp";
            mime = "image/bmp";
            width = BitConverter.ToInt32(bytes, 18);
            height = Math.Abs(BitConverter.ToInt32(bytes, 22));
            return width > 0 && height > 0;
        }

        // WEBP (RIFF....WEBP)
        if (bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
            bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
        {
            ext = ".webp";
            mime = "image/webp";
            return true;
        }

        return false;
    }
}
