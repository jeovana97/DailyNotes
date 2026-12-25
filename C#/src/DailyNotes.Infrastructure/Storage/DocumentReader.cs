using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.RichEditor;

namespace DailyNotes.Infrastructure.Storage;

/// <summary>
/// Leitor universal multi-formato 100% offline para importação de documentos:
/// <list type="bullet">
///   <item>Texto puro (<c>.txt</c>, <c>.sql</c>, <c>.xml</c>, <c>.bat</c>) com detecção automática UTF-8 / Windows-1252 / Latin-1.</item>
///   <item>Microsoft Word moderno (<c>.docx</c> / OOXML) preservando tabelas e formatação rica em <c>formatting_json</c>.</item>
///   <item>Word 2003 XML (<c>WordprocessingML</c>), RTF (<c>{\rtf...}</c>) e HTML/MHTML salvos como <c>.doc</c>.</item>
///   <item>Microsoft Word 97–2003 binário OLE2/CFBF (<c>.doc</c>): via Word COM (se instalado) + fallback binário nativo offline.</item>
/// </list>
/// </summary>
public sealed partial class DocumentReader : IDocumentReader
{
    private static readonly byte[] Ole2Signature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];

    private static readonly Dictionary<string, string> KnownFontsMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["segoe ui"] = "Segoe UI",
        ["arial"] = "Arial",
        ["calibri"] = "Calibri",
        ["consolas"] = "Consolas",
        ["courier new"] = "Courier New",
        ["georgia"] = "Georgia",
        ["tahoma"] = "Tahoma",
        ["times new roman"] = "Times New Roman",
        ["verdana"] = "Verdana"
    };

    private const string DefaultFontFamily = "Segoe UI";
    private const int DefaultFontSize = 15;

    // Tabela oficial Windows-1252 para 0x80..0x9F (0x00..0x7F e 0xA0..0xFF coincidem com Unicode/Latin1)
    private static readonly char[] Cp1252Map80To9F =
    [
        '\u20AC', '\u0081', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', '\u008D', '\u017D', '\u008F',
        '\u0090', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', '\u009D', '\u017E', '\u0178'
    ];

    private static string DecodeWindows1252(byte[] bytes)
    {
        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            chars[i] = b is >= 0x80 and <= 0x9F ? Cp1252Map80To9F[b - 0x80] : (char)b;
        }
        return new string(chars);
    }

    public Task<DocumentReadResultDto> ReadDocumentAsync(string filePath, CancellationToken ct = default)
    {
        return Task.Run(() => ReadDocumentCore(filePath), ct);
    }

    public DocumentReadResultDto ReadDocumentCore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Arquivo não encontrado para importação.", filePath);
        }

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0)
        {
            return new DocumentReadResultDto(string.Empty, "empty", string.Empty);
        }

        // 1. Formato ZIP / OOXML (.docx ou .doc renomeado)
        if (StartsWith(bytes, ZipSignature) && ext is ".docx" or ".doc")
        {
            var (text, fmtJson) = ParseDocxBytes(bytes);
            return new DocumentReadResultDto(text, "docx", fmtJson);
        }

        // 2. RTF (salvo como .rtf ou .doc)
        if (LooksLikeRtf(bytes))
        {
            var rtfText = ParseRtf(DecodeBytesSmart(bytes, out _));
            return new DocumentReadResultDto(rtfText, "rtf", string.Empty);
        }

        // 3. Word 2003 XML (WordprocessingML salvo como .doc ou .xml do Word)
        if (ext == ".doc" && LooksLikeWord2003Xml(bytes))
        {
            var (text, fmtJson) = ParseWordprocessingXmlBytes(bytes);
            return new DocumentReadResultDto(text, "word2003-xml", fmtJson);
        }

        // 4. HTML / MHTML salvo como .doc
        if (ext == ".doc" && LooksLikeHtmlOrMhtml(bytes))
        {
            var htmlText = ParseHtmlToPlainText(DecodeBytesSmart(bytes, out _));
            return new DocumentReadResultDto(htmlText, "html-doc", string.Empty);
        }

        // 5. Binário Word 97-2003 OLE2/CFBF (.doc)
        if (StartsWith(bytes, Ole2Signature))
        {
            // Tenta primeiro via Microsoft Word COM (preserva formatação rica e tabelas se Word estiver instalado)
            var comResult = TryReadLegacyDocViaWordCom(filePath);
            if (comResult is not null)
            {
                return comResult;
            }

            // Fallback offline nativo sem precisar de Microsoft Word instalado
            var fallbackText = ExtractTextFromOle2DocFallback(bytes);
            return new DocumentReadResultDto(fallbackText, "doc-ole2-native", string.Empty);
        }

        // 6. Texto puro (.txt, .sql, .xml, .bat ou fallback)
        var decoded = DecodeBytesSmart(bytes, out var encName);
        var normalized = decoded.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return new DocumentReadResultDto(normalized, encName, string.Empty);
    }

    // =========================================================================
    // 1. Parser Nativo OOXML (.docx) e Word 2003 XML -> (PlainText, formatting_json)
    // =========================================================================

    private static (string PlainText, string FormattingJson) ParseDocxBytes(byte[] zipBytes)
    {
        using var ms = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        var entry = archive.GetEntry("word/document.xml")
                    ?? archive.Entries.FirstOrDefault(e => e.FullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase))
                    ?? archive.Entries.FirstOrDefault(e => e.FullName.StartsWith("word/document", StringComparison.OrdinalIgnoreCase) &&
                                                           e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            throw new InvalidDataException("Arquivo .docx inválido: 'word/document.xml' não encontrado.");
        }

        using var entryStream = entry.Open();
        using var copyMs = new MemoryStream();
        entryStream.CopyTo(copyMs);
        return ParseWordprocessingXmlBytes(copyMs.ToArray());
    }

    private static (string PlainText, string FormattingJson) ParseWordprocessingXmlBytes(byte[] xmlBytes)
    {
        using var ms = new MemoryStream(xmlBytes);
        var xdoc = XDocument.Load(ms, LoadOptions.PreserveWhitespace);
        var root = xdoc.Root;
        if (root is null) return (string.Empty, string.Empty);

        var body = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "body");
        if (body is null) return (string.Empty, string.Empty);

        var allLines = new List<IReadOnlyList<RichLineSegment>>();
        ExtractBlockElements(body, allLines);

        if (allLines.Count == 0)
        {
            return (string.Empty, string.Empty);
        }

        var model = RichFormattingCodec.FromLineSegments(allLines, DefaultFontFamily, DefaultFontSize);
        var fmtJson = RichFormattingCodec.Serialize(model, DefaultFontFamily, DefaultFontSize);
        return (model.PlainText, fmtJson);
    }

    private static void ExtractBlockElements(XElement container, List<IReadOnlyList<RichLineSegment>> allLines)
    {
        foreach (var child in container.Elements())
        {
            var local = child.Name.LocalName;
            if (local == "p")
            {
                ExtractParagraphElement(child, allLines);
            }
            else if (local == "tbl")
            {
                foreach (var tr in child.Elements().Where(e => e.Name.LocalName == "tr"))
                {
                    var rowSegs = new List<RichLineSegment>();
                    var firstCell = true;
                    foreach (var tc in tr.Elements().Where(e => e.Name.LocalName == "tc"))
                    {
                        if (!firstCell)
                        {
                            rowSegs.Add(new RichTextRunSegment("\t", false, false, false, false, null, null));
                        }
                        firstCell = false;

                        var cellLines = new List<IReadOnlyList<RichLineSegment>>();
                        ExtractBlockElements(tc, cellLines);
                        for (var i = 0; i < cellLines.Count; i++)
                        {
                            if (i > 0)
                            {
                                rowSegs.Add(new RichTextRunSegment(" ", false, false, false, false, null, null));
                            }
                            rowSegs.AddRange(cellLines[i]);
                        }
                    }
                    allLines.Add(rowSegs);
                }
            }
            else if (local is "sdt" or "sdtContent" or "sect")
            {
                ExtractBlockElements(child, allLines);
            }
        }
    }

    private static void ExtractParagraphElement(XElement pElem, List<IReadOnlyList<RichLineSegment>> allLines)
    {
        var currentLine = new List<RichLineSegment>();

        foreach (var node in pElem.Descendants())
        {
            if (node.Name.LocalName != "r") continue;

            var (bold, italic, underline, strike, family, size) = ExtractRunStyle(node);
            foreach (var sub in node.Elements())
            {
                switch (sub.Name.LocalName)
                {
                    case "t":
                        if (!string.IsNullOrEmpty(sub.Value))
                        {
                            currentLine.Add(new RichTextRunSegment(sub.Value, bold, italic, underline, strike, family, size));
                        }
                        break;
                    case "tab":
                        currentLine.Add(new RichTextRunSegment("\t", bold, italic, underline, strike, family, size));
                        break;
                    case "br":
                    case "cr":
                        allLines.Add(currentLine.ToList());
                        currentLine.Clear();
                        break;
                }
            }
        }

        allLines.Add(currentLine);
    }

    private static (bool Bold, bool Italic, bool Underline, bool Strike, string? Family, int? Size) ExtractRunStyle(XElement runElem)
    {
        var rPr = runElem.Elements().FirstOrDefault(e => e.Name.LocalName == "rPr");
        if (rPr is null) return (false, false, false, false, null, null);

        static bool IsBoolOn(XElement? el)
        {
            if (el is null) return false;
            var val = el.Attributes().FirstOrDefault(a => a.Name.LocalName == "val")?.Value?.Trim().ToLowerInvariant();
            if (val is null) return true;
            return val is not ("0" or "false" or "none" or "off");
        }

        var bold = IsBoolOn(rPr.Elements().FirstOrDefault(e => e.Name.LocalName == "b"));
        var italic = IsBoolOn(rPr.Elements().FirstOrDefault(e => e.Name.LocalName == "i"));
        var underline = IsBoolOn(rPr.Elements().FirstOrDefault(e => e.Name.LocalName == "u"));
        var strike = IsBoolOn(rPr.Elements().FirstOrDefault(e => e.Name.LocalName == "strike")) ||
                     IsBoolOn(rPr.Elements().FirstOrDefault(e => e.Name.LocalName == "dstrike"));

        string? family = null;
        var rFonts = rPr.Elements().FirstOrDefault(e => e.Name.LocalName == "rFonts");
        if (rFonts is not null)
        {
            var rawFam = (rFonts.Attributes().FirstOrDefault(a => a.Name.LocalName == "ascii")?.Value
                          ?? rFonts.Attributes().FirstOrDefault(a => a.Name.LocalName == "hAnsi")?.Value
                          ?? rFonts.Attributes().FirstOrDefault(a => a.Name.LocalName == "cs")?.Value
                          ?? string.Empty).Trim();
            if (KnownFontsMap.TryGetValue(rawFam, out var mapped) &&
                !string.Equals(mapped, DefaultFontFamily, StringComparison.OrdinalIgnoreCase))
            {
                family = mapped;
            }
        }

        int? size = null;
        var szElem = rPr.Elements().FirstOrDefault(e => e.Name.LocalName == "sz");
        if (szElem is not null)
        {
            var rawSz = szElem.Attributes().FirstOrDefault(a => a.Name.LocalName == "val")?.Value?.Trim();
            if (int.TryParse(rawSz, out var halfPoints) && halfPoints > 0)
            {
                var px = Math.Clamp((int)Math.Round((halfPoints / 2.0) * (4.0 / 3.0)), 10, 32);
                if (Math.Abs(px - DefaultFontSize) >= 2)
                {
                    size = px;
                }
            }
        }

        return (bold, italic, underline, strike, family, size);
    }

    // =========================================================================
    // 2. Parser RTF (decodifica acentos \'xx, \uN e quebras \par/\line)
    // =========================================================================

    private static string ParseRtf(string rtf)
    {
        var sb = new StringBuilder(rtf.Length / 2);
        var skipGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "fonttbl", "colortbl", "stylesheet", "info", "pict", "header", "footer",
            "headerl", "headerr", "headerf", "footerl", "footerr", "footerf", "listtable",
            "listoverridetable", "revtbl", "rsidtbl", "generator", "themedata", "colorschememapping"
        };

        var depth = 0;
        var skipDepth = -1;
        var i = 0;

        while (i < rtf.Length)
        {
            var ch = rtf[i];
            if (ch == '{')
            {
                depth++;
                i++;
                continue;
            }
            if (ch == '}')
            {
                if (skipDepth == depth) skipDepth = -1;
                depth = Math.Max(0, depth - 1);
                i++;
                continue;
            }

            if (ch == '\\')
            {
                i++;
                if (i >= rtf.Length) break;
                var next = rtf[i];

                if (next == '*')
                {
                    if (skipDepth < 0) skipDepth = depth;
                    i++;
                    continue;
                }

                if (next is '\\' or '{' or '}')
                {
                    if (skipDepth < 0) sb.Append(next);
                    i++;
                    continue;
                }

                if (next == '~')
                {
                    if (skipDepth < 0) sb.Append(' ');
                    i++;
                    continue;
                }

                if (next == '\'' && i + 2 < rtf.Length)
                {
                    var hex = rtf.Substring(i + 1, 2);
                    if (byte.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var b) && skipDepth < 0)
                    {
                        sb.Append(b is >= 0x80 and <= 0x9F ? Cp1252Map80To9F[b - 0x80] : (char)b);
                    }
                    i += 3;
                    continue;
                }

                if (char.IsLetter(next))
                {
                    var start = i;
                    while (i < rtf.Length && char.IsLetter(rtf[i])) i++;
                    var word = rtf[start..i];

                    var numStart = i;
                    if (i < rtf.Length && rtf[i] == '-') i++;
                    while (i < rtf.Length && char.IsDigit(rtf[i])) i++;
                    var numStr = rtf[numStart..i];

                    if (i < rtf.Length && rtf[i] == ' ') i++;

                    if (skipGroups.Contains(word))
                    {
                        if (skipDepth < 0) skipDepth = depth;
                        continue;
                    }

                    if (skipDepth >= 0) continue;

                    if (word is "par" or "line") sb.Append('\n');
                    else if (word == "tab") sb.Append('\t');
                    else if (word == "u" && int.TryParse(numStr, out var codePoint))
                    {
                        if (codePoint < 0) codePoint += 65536;
                        sb.Append((char)codePoint);
                        if (i < rtf.Length && rtf[i] == '?') i++;
                    }
                    continue;
                }

                i++;
                continue;
            }

            if (skipDepth < 0 && ch is not ('\r' or '\n'))
            {
                sb.Append(ch);
            }
            i++;
        }

        return sb.ToString().TrimEnd();
    }

    // =========================================================================
    // 3. Parser HTML/MHTML salvo como .doc
    // =========================================================================

    private static string ParseHtmlToPlainText(string html)
    {
        var cleaned = ScriptStyleRegex().Replace(html, string.Empty);
        cleaned = BlockBreakRegex().Replace(cleaned, "\n");
        cleaned = HtmlTagRegex().Replace(cleaned, string.Empty);
        cleaned = WebUtility.HtmlDecode(cleaned);
        cleaned = cleaned.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        cleaned = MultiBlankLinesRegex().Replace(cleaned, "\n\n");
        return cleaned.Trim();
    }

    // =========================================================================
    // 4. Word 97-2003 (.doc OLE2): COM (se Word instalado) + Fallback nativo offline
    // =========================================================================

    private static DocumentReadResultDto? TryReadLegacyDocViaWordCom(string filePath)
    {
        if (!OperatingSystem.IsWindows()) return null;

        var wordType = Type.GetTypeFromProgID("Word.Application");
        if (wordType is null) return null;

        DocumentReadResultDto? result = null;
        var tmpDocx = Path.Combine(Path.GetTempPath(), $"dn_doc_{Guid.NewGuid():N}.docx");

        var sta = new Thread(() =>
        {
            dynamic? wordApp = null;
            dynamic? doc = null;
            try
            {
                wordApp = Activator.CreateInstance(wordType);
                if (wordApp is null) return;
                wordApp.Visible = false;
                wordApp.DisplayAlerts = 0;

                doc = wordApp.Documents.Open(Path.GetFullPath(filePath), ReadOnly: true, ConfirmConversions: false);
                // 16 = wdFormatXMLDocument (.docx)
                doc.SaveAs2(tmpDocx, 16);
                doc.Close(false);
                doc = null;
                wordApp.Quit(false);
                wordApp = null;

                if (File.Exists(tmpDocx))
                {
                    var (text, fmt) = ParseDocxBytes(File.ReadAllBytes(tmpDocx));
                    result = new DocumentReadResultDto(text, "doc-word-com", fmt);
                }
            }
            catch
            {
                result = null;
            }
            finally
            {
                try { doc?.Close(false); } catch { }
                try { wordApp?.Quit(false); } catch { }
                try { if (File.Exists(tmpDocx)) File.Delete(tmpDocx); } catch { }
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.IsBackground = true;
        sta.Start();
        sta.Join(TimeSpan.FromSeconds(15));
        return result;
    }

    /// <summary>
    /// Fallback 100% offline para extração de texto de binários Word 97-2003 OLE2 quando o Microsoft Word não está instalado.
    /// </summary>
    private static string ExtractTextFromOle2DocFallback(byte[] bytes)
    {
        // Tenta extrair sequências legíveis UTF-16LE (comuns no stream WordDocument do Word 97-2003)
        var utf16Runs = new List<string>();
        var current = new StringBuilder();

        for (var i = 0; i + 1 < bytes.Length; i += 2)
        {
            var code = (ushort)(bytes[i] | (bytes[i + 1] << 8));
            if (code == 0x000D || code == 0x000A)
            {
                if (current.Length > 0) current.Append('\n');
            }
            else if (code == 0x0009 || (code >= 0x0020 && code <= 0x007E) || (code >= 0x00A0 && code <= 0x00FF))
            {
                current.Append((char)code);
            }
            else
            {
                if (current.Length >= 12)
                {
                    var s = current.ToString().Trim();
                    if (s.Length >= 12 && !s.StartsWith("Root Entry", StringComparison.OrdinalIgnoreCase) &&
                        !s.StartsWith("WordDocument", StringComparison.OrdinalIgnoreCase) &&
                        !s.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase))
                    {
                        utf16Runs.Add(s);
                    }
                }
                current.Clear();
            }
        }

        if (current.Length >= 12) utf16Runs.Add(current.ToString().Trim());

        if (utf16Runs.Count > 0)
        {
            return string.Join("\n\n", utf16Runs);
        }

        // Fallback final: sequências CP1252 legíveis
        var win1252 = DecodeWindows1252(bytes);
        var asciiRuns = PrintableRunRegex().Matches(win1252)
            .Select(m => m.Value.Trim())
            .Where(s => s.Length >= 16 && !s.Contains("WordDocument", StringComparison.OrdinalIgnoreCase))
            .ToList();

        return string.Join("\n", asciiRuns);
    }

    // =========================================================================
    // Helpers de Detecção e Codificação
    // =========================================================================

    public static string DecodeBytesSmart(byte[] bytes, out string encodingName)
    {
        // BOM UTF-8
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encodingName = "utf-8-sig";
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        // BOM UTF-16 LE / BE
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encodingName = "utf-16le";
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encodingName = "utf-16be";
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        // UTF-8 estrito (lança se houver sequência inválida -> cai para Windows-1252!)
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            encodingName = "utf-8";
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            encodingName = "windows-1252";
            return DecodeWindows1252(bytes);
        }
    }

    private static bool StartsWith(byte[] data, byte[] prefix)
    {
        if (data.Length < prefix.Length) return false;
        for (var i = 0; i < prefix.Length; i++)
        {
            if (data[i] != prefix[i]) return false;
        }
        return true;
    }

    private static bool LooksLikeRtf(byte[] bytes)
    {
        var headLen = Math.Min(bytes.Length, 32);
        var head = Encoding.ASCII.GetString(bytes, 0, headLen).TrimStart();
        return head.StartsWith(@"{\rtf", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeWord2003Xml(byte[] bytes)
    {
        var headLen = Math.Min(bytes.Length, 512);
        var head = Encoding.UTF8.GetString(bytes, 0, headLen);
        return head.Contains("Word.Document", StringComparison.OrdinalIgnoreCase) ||
               head.Contains("wordDocument", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeHtmlOrMhtml(byte[] bytes)
    {
        var headLen = Math.Min(bytes.Length, 512);
        var head = Encoding.UTF8.GetString(bytes, 0, headLen);
        return head.Contains("<html", StringComparison.OrdinalIgnoreCase) ||
               head.Contains("<!doctype html", StringComparison.OrdinalIgnoreCase) ||
               head.Contains("MIME-Version:", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<\s*(br|/p|/div|/tr|/li|h[1-6])\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockBreakRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiBlankLinesRegex();

    [GeneratedRegex(@"[A-Za-zÀ-ÿ0-9\s\.,;:\-\(\)/]{16,}")]
    private static partial Regex PrintableRunRegex();
}
