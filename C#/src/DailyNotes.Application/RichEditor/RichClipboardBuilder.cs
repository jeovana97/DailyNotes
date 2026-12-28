using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DailyNotes.Application.RichEditor;

public sealed record ClipboardImageData(byte[] Bytes, string MimeType, int WidthPx, int HeightPx, string Name);

public sealed record ClipboardRichPayload(
    string PlainText,
    IReadOnlyList<IReadOnlyList<RichLineSegment>> Lines,
    IReadOnlyDictionary<string, ClipboardImageData> ImagesByPath,
    bool IsSingleImageOnly);

/// <summary>
/// Construtor e parser puro de formatos ricos da área de transferência do Windows
/// (<c>Rich Text Format</c> 1.9.1 + <c>HTML Format</c> <c>Version:0.9</c> com offsets em bytes UTF-8)
/// garantindo transferência fiel de texto formatado + imagens para Microsoft Word, navegadores e editores web.
/// </summary>
public static partial class RichClipboardBuilder
{
    public const int MaxExportDisplayWidthPx = 600;
    public const int MaxEmbedImageBytes = 25 * 1024 * 1024;

    [GeneratedRegex(@"<img\b[^>]*\bsrc\s*=\s*[""']data:image/(?<fmt>png|jpeg|jpg|gif|webp|bmp);base64,(?<b64>[A-Za-z0-9+/=\s]+)[""'][^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex DataUriImgRegex();

    [GeneratedRegex(@"<!--StartFragment-->(?<body>[\s\S]*?)<!--EndFragment-->", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlFragmentRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyHtmlTagRegex();

    /// <summary>
    /// Gera payload <c>Rich Text Format</c> (ASCII 7-bit + escapes Unicode <c>\uN?</c> + imagens <c>\pict\pngblip</c>/<c>\jpegblip</c>).
    /// </summary>
    public static string BuildRtf(
        IReadOnlyList<IReadOnlyList<RichLineSegment>> lines,
        IReadOnlyDictionary<string, ClipboardImageData> imagesByPath,
        string baseFontFamily = "Segoe UI",
        int baseFontSize = 15)
    {
        var fontList = new List<string> { string.IsNullOrWhiteSpace(baseFontFamily) ? "Segoe UI" : baseFontFamily.Trim() };
        var fontIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [fontList[0]] = 0 };
        var colorList = new List<string>();
        var colorIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in lines)
        {
            foreach (var seg in line)
            {
                if (seg is RichTextRunSegment run)
                {
                    if (!string.IsNullOrWhiteSpace(run.FontFamily))
                    {
                        var f = run.FontFamily.Trim();
                        if (!fontIndex.ContainsKey(f))
                        {
                            fontIndex[f] = fontList.Count;
                            fontList.Add(f);
                        }
                    }

                    var normHex = RichFormattingCodec.NormalizeHexColor(run.ForegroundHex);
                    if (normHex is not null && !colorIndex.ContainsKey(normHex))
                    {
                        colorIndex[normHex] = colorList.Count + 1; // 1-based (\cf0 é automático)
                        colorList.Add(normHex);
                    }
                }
            }
        }

        var sb = new StringBuilder(1024);
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl");
        for (var i = 0; i < fontList.Count; i++)
        {
            sb.Append(@"{\f").Append(i).Append(@"\fnil ").Append(EscapeRtfText(fontList[i])).Append(";}");
        }
        sb.Append('}');

        if (colorList.Count > 0)
        {
            sb.Append(@"{\colortbl;");
            foreach (var hex in colorList)
            {
                var r = Convert.ToInt32(hex.Substring(1, 2), 16);
                var g = Convert.ToInt32(hex.Substring(3, 2), 16);
                var b = Convert.ToInt32(hex.Substring(5, 2), 16);
                sb.Append(@"\red").Append(r).Append(@"\green").Append(g).Append(@"\blue").Append(b).Append(';');
            }
            sb.Append('}');
        }

        var baseHalfPt = (int)Math.Round(baseFontSize * 1.5);
        sb.Append(@"\viewkind4\uc1\pard\f0\fs").Append(baseHalfPt).Append(' ');

        for (var lineIdx = 0; lineIdx < lines.Count; lineIdx++)
        {
            if (lineIdx > 0) sb.Append(@"\par ");

            foreach (var seg in lines[lineIdx])
            {
                if (seg is RichTextRunSegment run)
                {
                    var fIdx = !string.IsNullOrWhiteSpace(run.FontFamily) && fontIndex.TryGetValue(run.FontFamily.Trim(), out var fi) ? fi : 0;
                    var fs = (int)Math.Round((run.FontSize ?? baseFontSize) * 1.5);
                    var normHex = RichFormattingCodec.NormalizeHexColor(run.ForegroundHex);
                    var cfIdx = normHex is not null && colorIndex.TryGetValue(normHex, out var ci) ? ci : 0;

                    sb.Append('{');
                    if (fIdx != 0) sb.Append(@"\f").Append(fIdx);
                    if (fs != baseHalfPt) sb.Append(@"\fs").Append(fs);
                    if (cfIdx != 0) sb.Append(@"\cf").Append(cfIdx);
                    if (run.Bold) sb.Append(@"\b");
                    if (run.Italic) sb.Append(@"\i");
                    if (run.Underline) sb.Append(@"\ul");
                    if (run.Overstrike) sb.Append(@"\strike");
                    sb.Append(' ');
                    sb.Append(EscapeRtfText(run.Text));
                    sb.Append('}');
                }
                else if (seg is RichImageSegment img &&
                         imagesByPath.TryGetValue(img.RelativePath, out var data) &&
                         data.Bytes.Length > 0 &&
                         data.Bytes.Length <= MaxEmbedImageBytes)
                {
                    var isJpeg = data.MimeType.Contains("jpeg", StringComparison.OrdinalIgnoreCase);
                    var blip = isJpeg ? @"\jpegblip" : @"\pngblip";

                    var w = Math.Max(1, data.WidthPx);
                    var h = Math.Max(1, data.HeightPx);
                    int dispW;
                    int dispH;
                    if (img.DisplayWidth.HasValue && img.DisplayHeight.HasValue)
                    {
                        dispW = img.DisplayWidth.Value;
                        dispH = img.DisplayHeight.Value;
                    }
                    else if (img.DisplayWidth.HasValue)
                    {
                        dispW = img.DisplayWidth.Value;
                        dispH = (int)Math.Max(1, Math.Round((double)h * dispW / w));
                    }
                    else if (img.DisplayHeight.HasValue)
                    {
                        dispH = img.DisplayHeight.Value;
                        dispW = (int)Math.Max(1, Math.Round((double)w * dispH / h));
                    }
                    else
                    {
                        dispW = Math.Min(w, MaxExportDisplayWidthPx);
                        dispH = (int)Math.Max(1, Math.Round((double)h * dispW / w));
                    }

                    var picWGoal = dispW * 15; // 1 px = 15 twips
                    var picHGoal = dispH * 15;

                    sb.Append(@"{\pict").Append(blip)
                      .Append(@"\picw").Append(w)
                      .Append(@"\pich").Append(h)
                      .Append(@"\picwgoal").Append(picWGoal)
                      .Append(@"\pichgoal").Append(picHGoal)
                      .Append(' ')
                      .Append(Convert.ToHexStringLower(data.Bytes))
                      .Append('}');
                }
            }
        }

        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>
    /// Gera payload <c>HTML Format</c> (<c>CF_HTML Version:0.9</c>) com offsets calculados estritamente em bytes UTF-8.
    /// </summary>
    public static string BuildCfHtml(
        IReadOnlyList<IReadOnlyList<RichLineSegment>> lines,
        IReadOnlyDictionary<string, ClipboardImageData> imagesByPath,
        string baseFontFamily = "Segoe UI",
        int baseFontSize = 15)
    {
        var bodySb = new StringBuilder(1024);
        var isSingleLineNoImage = lines.Count == 1 && !lines[0].Any(s => s is RichImageSegment);

        for (var lineIdx = 0; lineIdx < lines.Count; lineIdx++)
        {
            if (!isSingleLineNoImage)
            {
                bodySb.Append($"<div style=\"font-family:'{WebUtility.HtmlEncode(baseFontFamily)}',sans-serif;font-size:{baseFontSize}px;margin:0;\">");
            }
            else
            {
                bodySb.Append($"<span style=\"font-family:'{WebUtility.HtmlEncode(baseFontFamily)}',sans-serif;font-size:{baseFontSize}px;\">");
            }

            if (lines[lineIdx].Count == 0 && !isSingleLineNoImage)
            {
                bodySb.Append("<br/>");
            }
            else
            {
                foreach (var seg in lines[lineIdx])
                {
                    if (seg is RichTextRunSegment run)
                    {
                        var encoded = WebUtility.HtmlEncode(run.Text)
                            .Replace("  ", " &nbsp;", StringComparison.Ordinal)
                            .Replace("\t", "&nbsp;&nbsp;&nbsp;&nbsp;", StringComparison.Ordinal);

                        var styles = new List<string>();
                        if (!string.IsNullOrWhiteSpace(run.FontFamily))
                            styles.Add($"font-family:'{WebUtility.HtmlEncode(run.FontFamily)}',sans-serif");
                        if (run.FontSize.HasValue)
                            styles.Add($"font-size:{run.FontSize.Value}px");
                        var normColor = RichFormattingCodec.NormalizeHexColor(run.ForegroundHex);
                        if (normColor is not null)
                            styles.Add($"color:{normColor}");

                        var content = encoded;
                        if (run.Overstrike) content = $"<s>{content}</s>";
                        if (run.Underline) content = $"<u>{content}</u>";
                        if (run.Italic) content = $"<em>{content}</em>";
                        if (run.Bold) content = $"<strong>{content}</strong>";

                        if (styles.Count > 0)
                        {
                            bodySb.Append($"<span style=\"{string.Join(';', styles)}\">{content}</span>");
                        }
                        else
                        {
                            bodySb.Append(content);
                        }
                    }
                    else if (seg is RichImageSegment img &&
                             imagesByPath.TryGetValue(img.RelativePath, out var data) &&
                             data.Bytes.Length > 0 &&
                             data.Bytes.Length <= MaxEmbedImageBytes)
                    {
                        var b64 = Convert.ToBase64String(data.Bytes);
                        var styleParts = new List<string>();
                        if (img.DisplayWidth.HasValue) styleParts.Add($"width:{img.DisplayWidth.Value}px");
                        else styleParts.Add($"max-width:{Math.Min(Math.Max(1, data.WidthPx), MaxExportDisplayWidthPx)}px");

                        if (img.DisplayHeight.HasValue && !img.KeepAspectRatio)
                            styleParts.Add($"height:{img.DisplayHeight.Value}px");
                        else if (img.DisplayHeight.HasValue)
                            styleParts.Add($"max-height:{img.DisplayHeight.Value}px;height:auto");
                        else
                            styleParts.Add("height:auto");

                        bodySb.Append($"<img src=\"data:{data.MimeType};base64,{b64}\" alt=\"{WebUtility.HtmlEncode(img.Name)}\" style=\"{string.Join(';', styleParts)};\"/>");
                    }
                }
            }

            bodySb.Append(isSingleLineNoImage ? "</span>" : "</div>");
        }

        const string headerTemplate =
            "Version:0.9\r\n" +
            "StartHTML:0000000000\r\n" +
            "EndHTML:0000000000\r\n" +
            "StartFragment:0000000000\r\n" +
            "EndFragment:0000000000\r\n";

        const string htmlPrefix = "<html><body><!--StartFragment-->";
        const string htmlSuffix = "<!--EndFragment--></body></html>";

        var headerByteLen = Encoding.UTF8.GetByteCount(headerTemplate);
        var prefixByteLen = Encoding.UTF8.GetByteCount(htmlPrefix);
        var bodyStr = bodySb.ToString();
        var bodyByteLen = Encoding.UTF8.GetByteCount(bodyStr);
        var suffixByteLen = Encoding.UTF8.GetByteCount(htmlSuffix);

        var startHtml = headerByteLen;
        var startFragment = startHtml + prefixByteLen;
        var endFragment = startFragment + bodyByteLen;
        var endHtml = endFragment + suffixByteLen;

        var header = string.Create(CultureInfo.InvariantCulture,
            $"Version:0.9\r\nStartHTML:{startHtml:D10}\r\nEndHTML:{endHtml:D10}\r\nStartFragment:{startFragment:D10}\r\nEndFragment:{endFragment:D10}\r\n");

        return header + htmlPrefix + bodyStr + htmlSuffix;
    }

    /// <summary>
    /// Extrai texto e imagens Base64 de um payload <c>CF_HTML</c> externo (navegadores/Word/editores web).
    /// Retorna lista vazia se o HTML não contiver imagens Data URI embutidas.
    /// </summary>
    public static List<(bool IsImage, string Text, byte[]? ImageBytes, string? Extension)> ExtractItemsFromExternalCfHtml(string? cfHtml)
    {
        if (string.IsNullOrWhiteSpace(cfHtml)) return [];

        var fragMatch = HtmlFragmentRegex().Match(cfHtml);
        var html = fragMatch.Success ? fragMatch.Groups["body"].Value : cfHtml;

        var imgMatches = DataUriImgRegex().Matches(html);
        if (imgMatches.Count == 0) return [];

        var items = new List<(bool, string, byte[]?, string?)>();
        var cursor = 0;

        foreach (Match m in imgMatches)
        {
            if (m.Index > cursor)
            {
                var before = StripHtmlToPlainText(html[cursor..m.Index]);
                if (!string.IsNullOrEmpty(before))
                {
                    items.Add((false, before, null, null));
                }
            }

            try
            {
                var fmt = m.Groups["fmt"].Value.ToLowerInvariant();
                var b64Clean = Regex.Replace(m.Groups["b64"].Value, @"\s+", string.Empty);
                var bytes = Convert.FromBase64String(b64Clean);
                var ext = fmt == "jpeg" ? ".jpg" : "." + fmt;
                items.Add((true, string.Empty, bytes, ext));
            }
            catch
            {
            }

            cursor = m.Index + m.Length;
        }

        if (cursor < html.Length)
        {
            var after = StripHtmlToPlainText(html[cursor..]).Trim('\r', '\n');
            if (!string.IsNullOrEmpty(after))
            {
                items.Add((false, after, null, null));
            }
        }

        return items;
    }

    private static string StripHtmlToPlainText(string htmlFragment)
    {
        var withBreaks = Regex.Replace(htmlFragment, @"<(?:br\s*/?|/p|/div|/li)>", "\n", RegexOptions.IgnoreCase);
        var stripped = AnyHtmlTagRegex().Replace(withBreaks, string.Empty);
        return WebUtility.HtmlDecode(stripped).Replace('\u00A0', ' ');
    }

    private static string EscapeRtfText(string text)
    {
        var sb = new StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\') sb.Append(@"\\");
            else if (ch == '{') sb.Append(@"\{");
            else if (ch == '}') sb.Append(@"\}");
            else if (ch == '\t') sb.Append(@"\tab ");
            else if (ch >= 32 && ch <= 126) sb.Append(ch);
            else
            {
                // Escapa Unicode em UTF-16 signed 16-bit (suporta acentos PT-BR e surrogate pairs/emojis)
                var codeUnit = unchecked((short)ch);
                sb.Append(@"\u").Append(codeUnit).Append('?');
            }
        }

        return sb.ToString();
    }
}
