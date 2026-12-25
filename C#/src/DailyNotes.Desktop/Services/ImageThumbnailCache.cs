using System.IO;
using System.Windows.Media.Imaging;

namespace DailyNotes.Desktop.Services;

/// <summary>
/// Cache LRU em memória de thumbnails congelados (<see cref="BitmapSource"/>) com <c>DecodePixelWidth</c>
/// para renderização instantânea de notas com imagens e Undo/Redo sem releitura de disco.
/// </summary>
public sealed class ImageThumbnailCache
{
    private const int MaxEntries = 80;
    private readonly LinkedList<string> _lruOrder = new();
    private readonly Dictionary<string, (LinkedListNode<string> Node, BitmapImage Image)> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public BitmapImage? GetOrLoad(string absolutePath, int decodePixelWidth = 520)
    {
        if (string.IsNullOrWhiteSpace(absolutePath) || !File.Exists(absolutePath))
        {
            return null;
        }

        var cacheKey = $"{absolutePath}|{decodePixelWidth}";

        lock (_gate)
        {
            if (_map.TryGetValue(cacheKey, out var entry))
            {
                _lruOrder.Remove(entry.Node);
                _lruOrder.AddFirst(entry.Node);
                return entry.Image;
            }
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodePixelWidth > 0)
            {
                bmp.DecodePixelWidth = decodePixelWidth;
            }
            bmp.UriSource = new Uri(absolutePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            lock (_gate)
            {
                if (!_map.ContainsKey(cacheKey))
                {
                    var node = _lruOrder.AddFirst(cacheKey);
                    _map[cacheKey] = (node, bmp);

                    while (_map.Count > MaxEntries && _lruOrder.Last is { } oldest)
                    {
                        _map.Remove(oldest.Value);
                        _lruOrder.RemoveLast();
                    }
                }
            }

            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
