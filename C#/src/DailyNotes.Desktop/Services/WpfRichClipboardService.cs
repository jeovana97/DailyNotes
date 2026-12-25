using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.RichEditor;
using DailyNotes.Infrastructure.Storage;

namespace DailyNotes.Desktop.Services;

public interface IRichClipboardService
{
    void CopyRichContent(
        IReadOnlyList<IReadOnlyList<RichLineSegment>> lines,
        string baseFontFamily,
        int baseFontSize,
        bool isSingleImageOnly = false);

    void CopySingleImage(string relativePath, string displayName);
    void CopySingleImage(RichImageSegment segment);

    ClipboardRichPayload? TryGetInternalPayloadMatchingClipboard();
    byte[]? TryReadClipboardImageAsPngBytes();
    IReadOnlyList<string> TryReadClipboardImageFiles();
    string? TryReadCfHtml();
}

/// <summary>
/// Serviço WPF de área de transferência multi-formato (RTF + HTML Base64 + DIB + PNG + UnicodeText)
/// com retry contra <c>CLIPBRD_E_CANT_OPEN</c> e cache interno para cópia fiel entre notas do DailyNotes.
/// </summary>
public sealed class WpfRichClipboardService : IRichClipboardService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"
    };

    private readonly IImageService _imageService;
    private ClipboardRichPayload? _internalCache;

    public WpfRichClipboardService(IImageService imageService)
    {
        _imageService = imageService;
    }

    public void CopySingleImage(string relativePath, string displayName)
    {
        CopySingleImage(new RichImageSegment(relativePath, displayName));
    }

    public void CopySingleImage(RichImageSegment segment)
    {
        CopyRichContent([[segment]], "Segoe UI", 15, isSingleImageOnly: true);
    }

    public void CopyRichContent(
        IReadOnlyList<IReadOnlyList<RichLineSegment>> lines,
        string baseFontFamily,
        int baseFontSize,
        bool isSingleImageOnly = false)
    {
        var imagesByPath = new Dictionary<string, ClipboardImageData>(StringComparer.OrdinalIgnoreCase);
        var plainLines = new List<string>(lines.Count);

        foreach (var line in lines)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var seg in line)
            {
                if (seg is RichTextRunSegment run)
                {
                    sb.Append(run.Text);
                }
                else if (seg is RichImageSegment img && !imagesByPath.ContainsKey(img.RelativePath))
                {
                    var abs = _imageService.ResolveAbsolutePath(img.RelativePath);
                    if (!string.IsNullOrEmpty(abs) && File.Exists(abs))
                    {
                        var bytes = File.ReadAllBytes(abs);
                        if (LocalImageService.TryInspectImageHeader(bytes, out _, out var mime, out var w, out var h))
                        {
                            // RTF/HTML preferem PNG ou JPEG; converte outros formatos para PNG em memória
                            if (mime is not ("image/png" or "image/jpeg"))
                            {
                                bytes = ConvertToPngBytes(bytes) ?? bytes;
                                mime = "image/png";
                            }

                            imagesByPath[img.RelativePath] = new ClipboardImageData(bytes, mime, w > 0 ? w : 400, h > 0 ? h : 300, img.Name);
                        }
                    }
                }
            }

            plainLines.Add(sb.ToString());
        }

        var plainText = string.Join("\r\n", plainLines);
        var rtf = RichClipboardBuilder.BuildRtf(lines, imagesByPath, baseFontFamily, baseFontSize);
        var html = RichClipboardBuilder.BuildCfHtml(lines, imagesByPath, baseFontFamily, baseFontSize);

        var dataObj = new DataObject();
        dataObj.SetData(DataFormats.Rtf, rtf);
        dataObj.SetData(DataFormats.Html, html);

        if (isSingleImageOnly && imagesByPath.Count == 1)
        {
            var imgData = imagesByPath.Values.First();
            var pngBytes = imgData.MimeType == "image/png" ? imgData.Bytes : (ConvertToPngBytes(imgData.Bytes) ?? imgData.Bytes);
            dataObj.SetData("PNG", new MemoryStream(pngBytes), autoConvert: false);

            var bmpSource = LoadBitmapFromBytes(imgData.Bytes);
            if (bmpSource is not null)
            {
                dataObj.SetImage(bmpSource); // popula CF_DIB / CF_BITMAP automaticamente
            }
        }
        else
        {
            dataObj.SetData(DataFormats.UnicodeText, plainText);
        }

        _internalCache = new ClipboardRichPayload(plainText, lines, imagesByPath, isSingleImageOnly);
        SetClipboardWithRetry(dataObj);
    }

    public ClipboardRichPayload? TryGetInternalPayloadMatchingClipboard()
    {
        if (_internalCache is null) return null;

        try
        {
            if (_internalCache.IsSingleImageOnly)
            {
                if (!Clipboard.ContainsText() && (Clipboard.ContainsImage() || Clipboard.ContainsData("PNG")))
                {
                    return _internalCache;
                }
                _internalCache = null;
                return null;
            }

            if (Clipboard.ContainsText())
            {
                var clipText = Clipboard.GetText(TextDataFormat.UnicodeText);
                if (string.Equals(clipText, _internalCache.PlainText, StringComparison.Ordinal))
                {
                    return _internalCache;
                }
            }

            _internalCache = null;
            return null;
        }
        catch
        {
            return null;
        }
    }

    public byte[]? TryReadClipboardImageAsPngBytes()
    {
        try
        {
            if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream pngStream)
            {
                return pngStream.ToArray();
            }

            if (Clipboard.ContainsImage())
            {
                var source = Clipboard.GetImage();
                if (source is not null)
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(source));
                    using var ms = new MemoryStream();
                    encoder.Save(ms);
                    return ms.ToArray();
                }
            }
        }
        catch
        {
        }

        return null;
    }

    public IReadOnlyList<string> TryReadClipboardImageFiles()
    {
        try
        {
            if (!Clipboard.ContainsFileDropList()) return [];
            var files = Clipboard.GetFileDropList();
            var result = new List<string>();
            foreach (var f in files)
            {
                if (!string.IsNullOrWhiteSpace(f) &&
                    File.Exists(f) &&
                    SupportedExtensions.Contains(Path.GetExtension(f)))
                {
                    result.Add(f);
                }
            }
            return result;
        }
        catch
        {
            return [];
        }
    }

    public string? TryReadCfHtml()
    {
        try
        {
            if (Clipboard.ContainsData(DataFormats.Html))
            {
                return Clipboard.GetData(DataFormats.Html) as string;
            }
        }
        catch
        {
        }
        return null;
    }

    private static void SetClipboardWithRetry(DataObject dataObject)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(dataObject, copy: true);
                return;
            }
            catch
            {
                Thread.Sleep(15);
            }
        }
    }

    private static BitmapImage? LoadBitmapFromBytes(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? ConvertToPngBytes(byte[] sourceBytes)
    {
        var bmp = LoadBitmapFromBytes(sourceBytes);
        if (bmp is null) return null;

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var outMs = new MemoryStream();
        encoder.Save(outMs);
        return outMs.ToArray();
    }
}
