using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DailyNotes.Application.RichEditor;

/// <summary>
/// Codec bidirecional 100% compatível com o formato <c>formatting_json</c> do Python (<c>utils/rich_text.py</c>).
/// Preserva integralmente coordenadas <c>linha.coluna</c> (1-based.0-based), tags <c>bold</c>, <c>italic</c>,
/// <c>underline</c>, <c>overstrike</c>, <c>family:&lt;Fonte&gt;</c>, <c>size:&lt;N&gt;</c> e a regra de
/// deslocamento <c>+1</c> coluna por imagem inline na mesma linha.
/// </summary>
public static class RichFormattingCodec
{
    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed class FormattingJsonDto
    {
        [JsonPropertyName("font_family")]
        public string? FontFamily { get; set; }

        [JsonPropertyName("font_size")]
        public int? FontSize { get; set; }

        [JsonPropertyName("spans")]
        public List<SpanDto>? Spans { get; set; }

        [JsonPropertyName("images")]
        public List<ImageDto>? Images { get; set; }

        [JsonPropertyName("line_spacings")]
        public List<LineSpacingDto>? LineSpacings { get; set; }

        [JsonPropertyName("indents")]
        public List<ParagraphIndentDto>? Indents { get; set; }
    }

    private sealed class ParagraphIndentDto
    {
        [JsonPropertyName("line")]
        public int? Line { get; set; }

        [JsonPropertyName("start_line")]
        public int? StartLine { get; set; }

        [JsonPropertyName("end_line")]
        public int? EndLine { get; set; }

        [JsonPropertyName("level")]
        public int? Level { get; set; }
    }

    private sealed class LineSpacingDto
    {
        [JsonPropertyName("line")]
        public int? Line { get; set; }

        [JsonPropertyName("start_line")]
        public int? StartLine { get; set; }

        [JsonPropertyName("end_line")]
        public int? EndLine { get; set; }

        [JsonPropertyName("value")]
        public double? Value { get; set; }
    }

    private sealed class SpanDto
    {
        [JsonPropertyName("tag")]
        public string? Tag { get; set; }

        [JsonPropertyName("start")]
        public string? Start { get; set; }

        [JsonPropertyName("end")]
        public string? End { get; set; }
    }

    private sealed class ImageDto
    {
        [JsonPropertyName("path")]
        public string? Path { get; set; }

        [JsonPropertyName("index")]
        public string? Index { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("width")]
        public int? Width { get; set; }

        [JsonPropertyName("height")]
        public int? Height { get; set; }

        [JsonPropertyName("align")]
        public string? Alignment { get; set; }

        [JsonPropertyName("show_caption")]
        public bool? ShowCaption { get; set; }

        [JsonPropertyName("show_border")]
        public bool? ShowBorder { get; set; }

        [JsonPropertyName("keep_aspect_ratio")]
        public bool? KeepAspectRatio { get; set; }
    }

    public static bool TryParseTkIndex(string? index, out int line, out int col)
    {
        line = 1;
        col = 0;
        if (string.IsNullOrWhiteSpace(index)) return false;

        var dot = index.IndexOf('.');
        if (dot <= 0 || dot >= index.Length - 1) return false;

        if (!int.TryParse(index.AsSpan(0, dot), out var l) ||
            !int.TryParse(index.AsSpan(dot + 1), out var c))
        {
            return false;
        }

        if (l < 1 || c < 0) return false;

        line = l;
        col = c;
        return true;
    }

    public static bool IsValidSpanTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return false;

        if (tag is "bold" or "italic" or "underline" or "overstrike")
        {
            return true;
        }

        if (tag.StartsWith("family:", StringComparison.Ordinal))
        {
            return tag.Length > "family:".Length && !string.IsNullOrWhiteSpace(tag["family:".Length..]);
        }

        if (tag.StartsWith("size:", StringComparison.Ordinal))
        {
            return int.TryParse(tag.AsSpan("size:".Length), out var sz) && sz is >= 6 and <= 96;
        }

        if (tag.StartsWith("color:", StringComparison.Ordinal))
        {
            return NormalizeHexColor(tag["color:".Length..]) is not null;
        }

        return false;
    }

    public static string? NormalizeHexColor(string? rawHex)
    {
        if (string.IsNullOrWhiteSpace(rawHex)) return null;
        var clean = rawHex.Trim();
        if (clean.StartsWith('#')) clean = clean[1..];
        if (clean.Length != 6) return null;

        for (var i = 0; i < 6; i++)
        {
            var c = clean[i];
            var isHex = (c is >= '0' and <= '9') || (c is >= 'a' and <= 'f') || (c is >= 'A' and <= 'F');
            if (!isHex) return null;
        }

        return "#" + clean.ToUpperInvariant();
    }

    public static RichDocumentModel Parse(
        string? plainText,
        string? formattingJson,
        string defaultFamily = "Segoe UI",
        int defaultSize = 15)
    {
        var text = NormalizeNewlines(plainText ?? string.Empty);
        var baseFamily = string.IsNullOrWhiteSpace(defaultFamily) ? "Segoe UI" : defaultFamily.Trim();
        var baseSize = Math.Clamp(defaultSize, 8, 72);

        if (string.IsNullOrWhiteSpace(formattingJson))
        {
            return new RichDocumentModel(text, baseFamily, baseSize, [], []);
        }

        FormattingJsonDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<FormattingJsonDto>(formattingJson);
        }
        catch
        {
            return new RichDocumentModel(text, baseFamily, baseSize, [], []);
        }

        if (dto is null)
        {
            return new RichDocumentModel(text, baseFamily, baseSize, [], []);
        }

        if (!string.IsNullOrWhiteSpace(dto.FontFamily))
        {
            baseFamily = dto.FontFamily.Trim();
        }

        if (dto.FontSize.HasValue)
        {
            baseSize = Math.Clamp(dto.FontSize.Value, 8, 72);
        }

        var spans = new List<RichTextSpan>();
        if (dto.Spans is not null)
        {
            foreach (var s in dto.Spans)
            {
                if (string.IsNullOrWhiteSpace(s.Tag) || !IsValidSpanTag(s.Tag))
                {
                    continue;
                }

                if (!TryParseTkIndex(s.Start, out var sl, out var sc) ||
                    !TryParseTkIndex(s.End, out var el, out var ec))
                {
                    continue;
                }

                if (ComparePos(sl, sc, el, ec) >= 0)
                {
                    continue;
                }

                spans.Add(new RichTextSpan(s.Tag, sl, sc, el, ec));
            }
        }

        var images = new List<RichImagePlacement>();
        if (dto.Images is not null)
        {
            foreach (var img in dto.Images)
            {
                var relPath = NormalizeRelativeImagePath(img.Path);
                if (string.IsNullOrEmpty(relPath))
                {
                    continue;
                }

                if (!TryParseTkIndex(img.Index, out var line, out var col))
                {
                    line = 1;
                    col = 0;
                }

                var name = string.IsNullOrWhiteSpace(img.Name)
                    ? Path.GetFileName(relPath)
                    : img.Name.Trim();

                images.Add(new RichImagePlacement(
                    relPath,
                    line,
                    col,
                    name,
                    DisplayWidth: RichImageDefaults.NormalizeDimension(img.Width),
                    DisplayHeight: RichImageDefaults.NormalizeDimension(img.Height),
                    Alignment: RichImageDefaults.NormalizeAlignment(img.Alignment),
                    ShowCaption: img.ShowCaption ?? true,
                    ShowBorder: img.ShowBorder ?? true,
                    KeepAspectRatio: img.KeepAspectRatio ?? true));
            }

            images.Sort((a, b) => ComparePos(a.Line, a.Col, b.Line, b.Col));
        }

        var lineSpacings = ParseLineSpacings(dto.LineSpacings);
        var paragraphIndents = ParseParagraphIndents(dto.Indents);

        return new RichDocumentModel(text, baseFamily, baseSize, spans, images, lineSpacings, paragraphIndents);
    }

    private static IReadOnlyList<RichParagraphIndent> ParseParagraphIndents(List<ParagraphIndentDto>? raw)
    {
        if (raw is null || raw.Count == 0) return [];

        var list = new List<RichParagraphIndent>(raw.Count);
        foreach (var item in raw)
        {
            if (!item.Level.HasValue) continue;
            var level = RichIndentDefaults.Normalize(item.Level.Value);
            if (level <= RichIndentDefaults.DefaultLevel) continue;

            var startLine = item.StartLine ?? item.Line ?? 0;
            var endLine = item.EndLine ?? item.Line ?? startLine;
            if (startLine < 1 || endLine < startLine) continue;

            list.Add(new RichParagraphIndent(startLine, endLine, level));
        }

        return MergeAdjacentParagraphIndents(list);
    }

    private static IReadOnlyList<RichParagraphLineSpacing> ParseLineSpacings(List<LineSpacingDto>? raw)
    {
        if (raw is null || raw.Count == 0) return [];

        var list = new List<RichParagraphLineSpacing>(raw.Count);
        foreach (var item in raw)
        {
            if (!item.Value.HasValue) continue;
            var normalized = RichLineSpacingDefaults.Normalize(item.Value.Value);
            if (RichLineSpacingDefaults.IsDefault(normalized)) continue;

            var startLine = item.StartLine ?? item.Line ?? 0;
            var endLine = item.EndLine ?? item.Line ?? startLine;
            if (startLine < 1 || endLine < startLine) continue;

            list.Add(new RichParagraphLineSpacing(startLine, endLine, normalized));
        }

        return MergeAdjacentLineSpacings(list);
    }

    public static string Serialize(
        RichDocumentModel model,
        string defaultFamily = "Segoe UI",
        int defaultSize = 15)
    {
        var defFam = string.IsNullOrWhiteSpace(defaultFamily) ? "Segoe UI" : defaultFamily.Trim();
        var defSz = Math.Clamp(defaultSize, 8, 72);
        var modelFam = string.IsNullOrWhiteSpace(model.BaseFontFamily) ? defFam : model.BaseFontFamily.Trim();
        var modelSz = Math.Clamp(model.BaseFontSize, 8, 72);

        var validSpans = model.Spans
            .Where(s => IsValidSpanTag(s.Tag) && ComparePos(s.StartLine, s.StartCol, s.EndLine, s.EndCol) < 0)
            .Select(s => new SpanDto { Tag = s.Tag, Start = s.StartIndex, End = s.EndIndex })
            .ToList();

        var validImages = model.Images
            .Select(i => new
            {
                Path = NormalizeRelativeImagePath(i.RelativePath),
                i.Line,
                i.Col,
                i.Name,
                DisplayWidth = RichImageDefaults.NormalizeDimension(i.DisplayWidth),
                DisplayHeight = RichImageDefaults.NormalizeDimension(i.DisplayHeight),
                Alignment = RichImageDefaults.NormalizeAlignment(i.Alignment),
                i.ShowCaption,
                i.ShowBorder,
                i.KeepAspectRatio
            })
            .Where(i => !string.IsNullOrEmpty(i.Path))
            .OrderBy(i => i.Line)
            .ThenBy(i => i.Col)
            .Select(i => new ImageDto
            {
                Path = i.Path,
                Index = $"{Math.Max(1, i.Line)}.{Math.Max(0, i.Col)}",
                Name = string.IsNullOrWhiteSpace(i.Name) ? Path.GetFileName(i.Path) : i.Name.Trim(),
                Width = i.DisplayWidth,
                Height = i.DisplayHeight,
                Alignment = string.Equals(i.Alignment, RichImageDefaults.DefaultAlignment, StringComparison.Ordinal) ? null : i.Alignment,
                ShowCaption = i.ShowCaption ? null : false,
                ShowBorder = i.ShowBorder ? null : false,
                KeepAspectRatio = i.KeepAspectRatio ? null : false
            })
            .ToList();

        var validLineSpacings = BuildSerializedLineSpacings(model.LineSpacings);
        var validIndents = BuildSerializedParagraphIndents(model.ParagraphIndents);

        if (string.Equals(modelFam, defFam, StringComparison.Ordinal) &&
            modelSz == defSz &&
            validSpans.Count == 0 &&
            validImages.Count == 0 &&
            validLineSpacings.Count == 0 &&
            validIndents.Count == 0)
        {
            return string.Empty;
        }

        var dto = new FormattingJsonDto
        {
            FontFamily = modelFam,
            FontSize = modelSz,
            Spans = validSpans,
            Images = validImages.Count > 0 ? validImages : null,
            LineSpacings = validLineSpacings.Count > 0 ? validLineSpacings : null,
            Indents = validIndents.Count > 0 ? validIndents : null
        };

        return JsonSerializer.Serialize(dto, CompactJsonOptions);
    }

    private static List<ParagraphIndentDto> BuildSerializedParagraphIndents(IReadOnlyList<RichParagraphIndent>? indents)
    {
        if (indents is null || indents.Count == 0) return [];

        var valid = new List<RichParagraphIndent>(indents.Count);
        foreach (var item in indents)
        {
            if (item.StartLine < 1 || item.EndLine < item.StartLine) continue;
            var level = RichIndentDefaults.Normalize(item.Level);
            if (level <= RichIndentDefaults.DefaultLevel) continue;
            valid.Add(new RichParagraphIndent(item.StartLine, item.EndLine, level));
        }

        var merged = MergeAdjacentParagraphIndents(valid);
        var result = new List<ParagraphIndentDto>(merged.Count);
        foreach (var m in merged)
        {
            result.Add(m.StartLine == m.EndLine
                ? new ParagraphIndentDto { Line = m.StartLine, Level = m.Level }
                : new ParagraphIndentDto { StartLine = m.StartLine, EndLine = m.EndLine, Level = m.Level });
        }

        return result;
    }

    /// <summary>
    /// Expande as regras <see cref="RichParagraphIndent"/> para um mapa linha 1-based → nível de recuo (1..6).
    /// </summary>
    public static Dictionary<int, int> BuildParagraphIndentMap(RichDocumentModel model, int lineCount)
    {
        var map = new Dictionary<int, int>();
        if (model.ParagraphIndents is null || model.ParagraphIndents.Count == 0 || lineCount <= 0)
        {
            return map;
        }

        foreach (var rule in model.ParagraphIndents)
        {
            var level = RichIndentDefaults.Normalize(rule.Level);
            if (level <= RichIndentDefaults.DefaultLevel) continue;

            var s = Math.Clamp(rule.StartLine, 1, lineCount);
            var e = Math.Clamp(rule.EndLine, s, lineCount);
            for (var line = s; line <= e; line++)
            {
                map[line] = level;
            }
        }

        return map;
    }

    private static List<LineSpacingDto> BuildSerializedLineSpacings(IReadOnlyList<RichParagraphLineSpacing>? spacings)
    {
        if (spacings is null || spacings.Count == 0) return [];

        var valid = new List<RichParagraphLineSpacing>(spacings.Count);
        foreach (var item in spacings)
        {
            if (item.StartLine < 1 || item.EndLine < item.StartLine) continue;
            var norm = RichLineSpacingDefaults.Normalize(item.Spacing);
            if (RichLineSpacingDefaults.IsDefault(norm)) continue;
            valid.Add(new RichParagraphLineSpacing(item.StartLine, item.EndLine, norm));
        }

        var merged = MergeAdjacentLineSpacings(valid);
        var result = new List<LineSpacingDto>(merged.Count);
        foreach (var m in merged)
        {
            result.Add(m.StartLine == m.EndLine
                ? new LineSpacingDto { Line = m.StartLine, Value = m.Spacing }
                : new LineSpacingDto { StartLine = m.StartLine, EndLine = m.EndLine, Value = m.Spacing });
        }

        return result;
    }

    /// <summary>
    /// Expande as regras <see cref="RichParagraphLineSpacing"/> para um mapa linha 1-based → fator de espaçamento.
    /// </summary>
    public static Dictionary<int, double> BuildLineSpacingMap(RichDocumentModel model, int lineCount)
    {
        var map = new Dictionary<int, double>();
        if (model.LineSpacings is null || model.LineSpacings.Count == 0 || lineCount <= 0)
        {
            return map;
        }

        foreach (var rule in model.LineSpacings)
        {
            var norm = RichLineSpacingDefaults.Normalize(rule.Spacing);
            if (RichLineSpacingDefaults.IsDefault(norm)) continue;

            var s = Math.Clamp(rule.StartLine, 1, lineCount);
            var e = Math.Clamp(rule.EndLine, s, lineCount);
            for (var line = s; line <= e; line++)
            {
                map[line] = norm;
            }
        }

        return map;
    }

    public static int CountImagesInJson(string? formattingJson)
    {
        if (string.IsNullOrWhiteSpace(formattingJson) || !formattingJson.Contains("\"images\"", StringComparison.Ordinal))
        {
            return 0;
        }

        return Parse(string.Empty, formattingJson).Images.Count;
    }

    /// <summary>
    /// Converte o <see cref="RichDocumentModel"/> em uma lista de linhas já segmentadas em
    /// <see cref="RichTextRunSegment"/> e <see cref="RichImageSegment"/>, respeitando exatamente
    /// o deslocamento de <c>+1</c> coluna por imagem inline do Tkinter.
    /// Permite construir o <c>FlowDocument</c> do WPF em passo linear O(N + K log K) off-tree.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<RichLineSegment>> BuildLineSegments(RichDocumentModel model)
    {
        var rawLines = NormalizeNewlines(model.PlainText).Split('\n').ToList();

        // Se alguma imagem aponta para linha além do total atual, expande linhas vazias (paridade com note_images.py)
        var maxImageLine = model.Images.Count > 0 ? model.Images.Max(i => i.Line) : 0;
        while (rawLines.Count < maxImageLine)
        {
            rawLines.Add(string.Empty);
        }

        var lineCount = rawLines.Count;
        var imagesByLine = new Dictionary<int, List<RichImagePlacement>>();
        foreach (var img in model.Images)
        {
            var l = Math.Clamp(img.Line, 1, lineCount);
            if (!imagesByLine.TryGetValue(l, out var list))
            {
                list = [];
                imagesByLine[l] = list;
            }
            list.Add(img);
        }

        // Agrupa spans por linha para corte rápido sem varrer o documento todo a cada linha
        var spansByLine = new Dictionary<int, List<(string Tag, int StartCol, int EndCol)>>();
        foreach (var span in model.Spans)
        {
            var startL = Math.Clamp(span.StartLine, 1, lineCount);
            var endL = Math.Clamp(span.EndLine, 1, lineCount);
            if (startL > endL) continue;

            for (var lineNum = startL; lineNum <= endL; lineNum++)
            {
                var lineImagesCount = imagesByLine.TryGetValue(lineNum, out var imgs) ? imgs.Count : 0;
                var visualLen = rawLines[lineNum - 1].Length + lineImagesCount;

                var sc = lineNum == startL ? Math.Clamp(span.StartCol, 0, visualLen) : 0;
                var ec = lineNum == endL ? Math.Clamp(span.EndCol, 0, visualLen) : visualLen;
                if (sc >= ec) continue;

                if (!spansByLine.TryGetValue(lineNum, out var list))
                {
                    list = [];
                    spansByLine[lineNum] = list;
                }
                list.Add((span.Tag, sc, ec));
            }
        }

        var result = new List<IReadOnlyList<RichLineSegment>>(lineCount);

        for (var lineNum = 1; lineNum <= lineCount; lineNum++)
        {
            var text = rawLines[lineNum - 1];
            imagesByLine.TryGetValue(lineNum, out var lineImages);
            spansByLine.TryGetValue(lineNum, out var lineSpans);

            var segments = BuildSingleLineSegments(text, lineImages, lineSpans);
            result.Add(segments);
        }

        return result;
    }

    /// <summary>
    /// Reconstitui um <see cref="RichDocumentModel"/> a partir das linhas segmentadas (ex.: extraídas do <c>FlowDocument</c>),
    /// emitindo <c>PlainText</c> SEM marcadores de imagem e <c>Spans</c>/<c>Images</c> com a contagem <c>+1</c> por imagem inline,
    /// além de preservar o espaçamento entre linhas por parágrafo quando informado.
    /// </summary>
    public static RichDocumentModel FromLineSegments(
        IReadOnlyList<IReadOnlyList<RichLineSegment>> lines,
        string baseFontFamily,
        int baseFontSize,
        IReadOnlyList<double>? lineSpacingsPerLine = null,
        IReadOnlyList<int>? indentsPerLine = null)
    {
        var plainLines = new List<string>(lines.Count);
        var images = new List<RichImagePlacement>();
        var rawSpans = new List<RichTextSpan>();
        var rawLineSpacings = new List<RichParagraphLineSpacing>();
        var rawIndents = new List<RichParagraphIndent>();

        var baseFam = string.IsNullOrWhiteSpace(baseFontFamily) ? "Segoe UI" : baseFontFamily.Trim();
        var baseSz = Math.Clamp(baseFontSize, 8, 72);

        for (var i = 0; i < lines.Count; i++)
        {
            var lineNum = i + 1;
            var segs = lines[i];
            var sb = new System.Text.StringBuilder();
            var visualCol = 0;

            if (lineSpacingsPerLine is not null && i < lineSpacingsPerLine.Count)
            {
                var normSpacing = RichLineSpacingDefaults.Normalize(lineSpacingsPerLine[i]);
                if (!RichLineSpacingDefaults.IsDefault(normSpacing))
                {
                    rawLineSpacings.Add(new RichParagraphLineSpacing(lineNum, lineNum, normSpacing));
                }
            }

            if (indentsPerLine is not null && i < indentsPerLine.Count)
            {
                var normIndent = RichIndentDefaults.Normalize(indentsPerLine[i]);
                if (normIndent > RichIndentDefaults.DefaultLevel)
                {
                    rawIndents.Add(new RichParagraphIndent(lineNum, lineNum, normIndent));
                }
            }

            foreach (var seg in segs)
            {
                if (seg is RichImageSegment img)
                {
                    images.Add(new RichImagePlacement(
                        img.RelativePath,
                        lineNum,
                        visualCol,
                        img.Name,
                        DisplayWidth: RichImageDefaults.NormalizeDimension(img.DisplayWidth),
                        DisplayHeight: RichImageDefaults.NormalizeDimension(img.DisplayHeight),
                        Alignment: RichImageDefaults.NormalizeAlignment(img.Alignment),
                        ShowCaption: img.ShowCaption,
                        ShowBorder: img.ShowBorder,
                        KeepAspectRatio: img.KeepAspectRatio));
                    visualCol += 1; // Ocupa 1 posição virtual no sistema Tk
                }
                else if (seg is RichTextRunSegment run && run.Text.Length > 0)
                {
                    var startCol = visualCol;
                    var endCol = visualCol + run.Text.Length;
                    sb.Append(run.Text);

                    if (run.Bold) rawSpans.Add(new RichTextSpan("bold", lineNum, startCol, lineNum, endCol));
                    if (run.Italic) rawSpans.Add(new RichTextSpan("italic", lineNum, startCol, lineNum, endCol));
                    if (run.Underline) rawSpans.Add(new RichTextSpan("underline", lineNum, startCol, lineNum, endCol));
                    if (run.Overstrike) rawSpans.Add(new RichTextSpan("overstrike", lineNum, startCol, lineNum, endCol));

                    if (!string.IsNullOrWhiteSpace(run.FontFamily) &&
                        !string.Equals(run.FontFamily.Trim(), baseFam, StringComparison.OrdinalIgnoreCase))
                    {
                        rawSpans.Add(new RichTextSpan($"family:{run.FontFamily.Trim()}", lineNum, startCol, lineNum, endCol));
                    }

                    if (run.FontSize.HasValue && run.FontSize.Value != baseSz)
                    {
                        rawSpans.Add(new RichTextSpan($"size:{Math.Clamp(run.FontSize.Value, 8, 72)}", lineNum, startCol, lineNum, endCol));
                    }

                    var normColor = NormalizeHexColor(run.ForegroundHex);
                    if (normColor is not null)
                    {
                        rawSpans.Add(new RichTextSpan($"color:{normColor}", lineNum, startCol, lineNum, endCol));
                    }

                    visualCol = endCol;
                }
            }

            plainLines.Add(sb.ToString());
        }

        var mergedSpans = MergeAdjacentSpans(rawSpans);
        var mergedLineSpacings = MergeAdjacentLineSpacings(rawLineSpacings);
        var mergedIndents = MergeAdjacentParagraphIndents(rawIndents);
        return new RichDocumentModel(
            string.Join("\n", plainLines),
            baseFam,
            baseSz,
            mergedSpans,
            images,
            mergedLineSpacings,
            mergedIndents);
    }

    private static List<RichParagraphIndent> MergeAdjacentParagraphIndents(List<RichParagraphIndent> rules)
    {
        if (rules.Count <= 1) return rules;

        var ordered = rules
            .OrderBy(r => r.StartLine)
            .ThenBy(r => r.EndLine)
            .ToList();

        var merged = new List<RichParagraphIndent>(ordered.Count);
        var current = ordered[0];
        for (var i = 1; i < ordered.Count; i++)
        {
            var next = ordered[i];
            if (current.Level == next.Level && next.StartLine <= current.EndLine + 1)
            {
                current = current with { EndLine = Math.Max(current.EndLine, next.EndLine) };
            }
            else
            {
                merged.Add(current);
                current = next;
            }
        }

        merged.Add(current);
        return merged;
    }

    private static List<RichParagraphLineSpacing> MergeAdjacentLineSpacings(List<RichParagraphLineSpacing> rules)
    {
        if (rules.Count <= 1) return rules;

        var ordered = rules
            .OrderBy(r => r.StartLine)
            .ThenBy(r => r.EndLine)
            .ToList();

        var merged = new List<RichParagraphLineSpacing>(ordered.Count);
        var current = ordered[0];
        for (var i = 1; i < ordered.Count; i++)
        {
            var next = ordered[i];
            if (RichLineSpacingDefaults.AreEqual(current.Spacing, next.Spacing) && next.StartLine <= current.EndLine + 1)
            {
                current = current with { EndLine = Math.Max(current.EndLine, next.EndLine) };
            }
            else
            {
                merged.Add(current);
                current = next;
            }
        }

        merged.Add(current);
        return merged;
    }

    private static IReadOnlyList<RichLineSegment> BuildSingleLineSegments(
        string text,
        List<RichImagePlacement>? lineImages,
        List<(string Tag, int StartCol, int EndCol)>? lineSpans)
    {
        var hasImages = lineImages is { Count: > 0 };
        var hasSpans = lineSpans is { Count: > 0 };

        if (!hasImages && !hasSpans)
        {
            return text.Length > 0
                ? [new RichTextRunSegment(text, false, false, false, false, null, null)]
                : [];
        }

        var totalSlots = text.Length + (lineImages?.Count ?? 0);

        // Mapeia slots visuais (0..totalSlots-1) para imagem ou caractere do texto puro
        var imageSlotMap = new Dictionary<int, RichImagePlacement>();
        if (hasImages)
        {
            // Garante que cada imagem ocupe um slot único respeitando a ordem (col)
            var occupied = new HashSet<int>();
            foreach (var img in lineImages!.OrderBy(x => x.Col))
            {
                var slot = Math.Clamp(img.Col, 0, Math.Max(0, totalSlots - 1));
                while (occupied.Contains(slot) && slot < totalSlots)
                {
                    slot++;
                }
                if (slot >= totalSlots) totalSlots = slot + 1;
                occupied.Add(slot);
                imageSlotMap[slot] = img;
            }
        }

        // Pontos de corte (boundaries) para sweep-line em O(K log K)
        var cuts = new SortedSet<int> { 0, totalSlots };
        foreach (var imgSlot in imageSlotMap.Keys)
        {
            cuts.Add(imgSlot);
            cuts.Add(imgSlot + 1);
        }

        if (hasSpans)
        {
            foreach (var (_, sc, ec) in lineSpans!)
            {
                cuts.Add(Math.Clamp(sc, 0, totalSlots));
                cuts.Add(Math.Clamp(ec, 0, totalSlots));
            }
        }

        // Pré-calcula mapeamento de slot visual -> índice no texto puro
        var slotToTextIdx = new int[totalSlots];
        var textPos = 0;
        for (var slot = 0; slot < totalSlots; slot++)
        {
            if (imageSlotMap.ContainsKey(slot))
            {
                slotToTextIdx[slot] = -1;
            }
            else if (textPos < text.Length)
            {
                slotToTextIdx[slot] = textPos++;
            }
            else
            {
                slotToTextIdx[slot] = -2;
            }
        }

        var cutList = cuts.ToList();
        var segments = new List<RichLineSegment>();

        for (var idx = 0; idx < cutList.Count - 1; idx++)
        {
            var a = cutList[idx];
            var b = cutList[idx + 1];
            if (a >= b) continue;

            if (b - a == 1 && imageSlotMap.TryGetValue(a, out var img))
            {
                segments.Add(new RichImageSegment(
                    img.RelativePath,
                    img.Name,
                    DisplayWidth: RichImageDefaults.NormalizeDimension(img.DisplayWidth),
                    DisplayHeight: RichImageDefaults.NormalizeDimension(img.DisplayHeight),
                    Alignment: RichImageDefaults.NormalizeAlignment(img.Alignment),
                    ShowCaption: img.ShowCaption,
                    ShowBorder: img.ShowBorder,
                    KeepAspectRatio: img.KeepAspectRatio));
                continue;
            }

            // Extrai o trecho de texto correspondente aos slots [a, b)
            var firstTextIdx = -1;
            var charCount = 0;
            for (var s = a; s < b; s++)
            {
                var ti = slotToTextIdx[s];
                if (ti >= 0)
                {
                    if (firstTextIdx < 0) firstTextIdx = ti;
                    charCount++;
                }
            }

            if (firstTextIdx < 0 || charCount == 0) continue;

            var slice = text.Substring(firstTextIdx, charCount);
            var bold = false;
            var italic = false;
            var underline = false;
            var overstrike = false;
            string? family = null;
            int? size = null;
            string? foregroundHex = null;

            if (hasSpans)
            {
                foreach (var (tag, sc, ec) in lineSpans!)
                {
                    if (sc <= a && ec >= b)
                    {
                        if (tag == "bold") bold = true;
                        else if (tag == "italic") italic = true;
                        else if (tag == "underline") underline = true;
                        else if (tag == "overstrike") overstrike = true;
                        else if (tag.StartsWith("family:", StringComparison.Ordinal))
                            family = tag["family:".Length..];
                        else if (tag.StartsWith("size:", StringComparison.Ordinal) &&
                                 int.TryParse(tag.AsSpan("size:".Length), out var sz))
                            size = sz;
                        else if (tag.StartsWith("color:", StringComparison.Ordinal))
                            foregroundHex = NormalizeHexColor(tag["color:".Length..]);
                    }
                }
            }

            segments.Add(new RichTextRunSegment(slice, bold, italic, underline, overstrike, family, size, foregroundHex));
        }

        return segments;
    }

    private static List<RichTextSpan> MergeAdjacentSpans(List<RichTextSpan> spans)
    {
        if (spans.Count <= 1) return spans;

        var grouped = spans
            .GroupBy(s => s.Tag, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        var merged = new List<RichTextSpan>(spans.Count);
        foreach (var group in grouped)
        {
            var ordered = group
                .OrderBy(s => s.StartLine)
                .ThenBy(s => s.StartCol)
                .ToList();

            var current = ordered[0];
            for (var i = 1; i < ordered.Count; i++)
            {
                var next = ordered[i];
                if (current.EndLine == next.StartLine && current.EndCol >= next.StartCol)
                {
                    var newEndCol = Math.Max(current.EndCol, next.EndCol);
                    current = current with { EndCol = newEndCol };
                }
                else
                {
                    merged.Add(current);
                    current = next;
                }
            }

            merged.Add(current);
        }

        return merged;
    }

    public static IReadOnlyList<string> ExtractImagePaths(string? formattingJson)
    {
        if (string.IsNullOrWhiteSpace(formattingJson) || !formattingJson.Contains("\"images\"", StringComparison.Ordinal))
        {
            return [];
        }

        try
        {
            var dto = JsonSerializer.Deserialize<FormattingJsonDto>(formattingJson);
            if (dto?.Images is null || dto.Images.Count == 0) return [];

            var paths = new List<string>(dto.Images.Count);
            foreach (var img in dto.Images)
            {
                var norm = NormalizeRelativeImagePath(img.Path);
                if (!string.IsNullOrEmpty(norm)) paths.Add(norm);
            }
            return paths;
        }
        catch
        {
            return [];
        }
    }

    public static string NormalizeRelativeImagePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;

        var normalized = rawPath.Trim().Replace('\\', '/').TrimStart('/');
        if (normalized.Contains("..", StringComparison.Ordinal) || normalized.Contains(':', StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return normalized;
    }

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static int ComparePos(int lineA, int colA, int lineB, int colB)
    {
        var cmp = lineA.CompareTo(lineB);
        return cmp != 0 ? cmp : colA.CompareTo(colB);
    }
}
