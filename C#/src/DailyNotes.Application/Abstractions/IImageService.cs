using DailyNotes.Application.Common;
using DailyNotes.Application.RichEditor;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Abstractions;

public interface IImageService
{
    string ImagesRootDirectory { get; }
    string ResolveAbsolutePath(string relativePath);

    void RegisterPendingPath(string relativePath);
    void UnregisterPendingPaths(IEnumerable<string> relativePaths);

    Task<OperationResult<NoteImage>> ImportImageBytesAsync(byte[] imageBytes, string? originalName = null, CancellationToken ct = default);
    Task<OperationResult<NoteImage>> ImportImageFileAsync(string sourceFilePath, CancellationToken ct = default);
    Task<NoteImage?> GetByRelativePathAsync(string relativePath, CancellationToken ct = default);

    Task SyncOwnerImagesAsync(string ownerType, long ownerId, IReadOnlyList<RichImagePlacement> placements, CancellationToken ct = default);
    Task<int> CleanupUnlinkedImagesAsync(CancellationToken ct = default);
}
