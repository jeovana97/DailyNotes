namespace DailyNotes.Application.RichEditor;

/// <summary>
/// Span de formatação rica no sistema de coordenadas compatível com Tkinter/SQLite:
/// linha 1-based, coluna 0-based, intervalo semi-aberto <c>[Start, End)</c>.
/// </summary>
public sealed record RichTextSpan(
    string Tag,
    int StartLine,
    int StartCol,
    int EndLine,
    int EndCol)
{
    public string StartIndex => $"{StartLine}.{StartCol}";
    public string EndIndex => $"{EndLine}.{EndCol}";
}

/// <summary>
/// Valores padrão e regras de normalização para propriedades visuais de imagens inline.
/// </summary>
public static class RichImageDefaults
{
    public const string DefaultAlignment = "left";
    public const int MinDimensionPx = 40;
    public const int MaxDimensionPx = 1600;
    public const int DefaultMaxWidthPx = 460;
    public const int DefaultMaxHeightPx = 280;

    public static string NormalizeAlignment(string? alignment) =>
        (alignment ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "center" => "center",
            "right" => "right",
            _ => DefaultAlignment
        };

    public static int? NormalizeDimension(int? value) =>
        value.HasValue ? Math.Clamp(value.Value, MinDimensionPx, MaxDimensionPx) : null;
}

/// <summary>
/// Posição e propriedades visuais de uma imagem inline em <c>formatting_json.images</c>.
/// No sistema de coordenadas Tkinter, cada imagem ocupa 1 unidade de coluna na linha.
/// </summary>
public sealed record RichImagePlacement(
    string RelativePath,
    int Line,
    int Col,
    string Name,
    int? DisplayWidth = null,
    int? DisplayHeight = null,
    string Alignment = RichImageDefaults.DefaultAlignment,
    bool ShowCaption = true,
    bool ShowBorder = true,
    bool KeepAspectRatio = true)
{
    public string PositionIndex => $"{Line}.{Col}";
}

/// <summary>
/// Valores padrão, limites seguros e normalização para espaçamento entre linhas por parágrafo.
/// </summary>
public static class RichLineSpacingDefaults
{
    public const double DefaultSpacing = 1.0;
    public const double MinSpacing = 0.7;
    public const double MaxSpacing = 5.0;

    public static readonly double[] Presets = [1.0, 1.15, 1.5, 2.0, 2.5, 3.0];

    public static double Normalize(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return DefaultSpacing;
        return Math.Round(Math.Clamp(value, MinSpacing, MaxSpacing), 2, MidpointRounding.AwayFromZero);
    }

    public static bool IsDefault(double value) =>
        Math.Abs(Normalize(value) - DefaultSpacing) < 0.005;

    public static bool AreEqual(double a, double b) =>
        Math.Abs(Normalize(a) - Normalize(b)) < 0.005;
}

/// <summary>
/// Valores padrão, limites seguros e normalização para recuo de parágrafos comuns (não-lista).
/// </summary>
public static class RichIndentDefaults
{
    public const int DefaultLevel = 0;
    public const int MaxLevel = 6;
    public const double PixelsPerLevel = 24.0;

    public static int Normalize(int level) => Math.Clamp(level, DefaultLevel, MaxLevel);
}

/// <summary>
/// Regra de recuo aplicada a um intervalo inclusivo de linhas 1-based <c>[StartLine, EndLine]</c>.
/// </summary>
public sealed record RichParagraphIndent(
    int StartLine,
    int EndLine,
    int Level);

/// <summary>
/// Regra de espaçamento entre linhas aplicada a um intervalo inclusivo de linhas 1-based <c>[StartLine, EndLine]</c>.
/// </summary>
public sealed record RichParagraphLineSpacing(
    int StartLine,
    int EndLine,
    double Spacing);

/// <summary>
/// Modelo neutro intermediário (independente de WPF) de uma anotação rica.
/// </summary>
public sealed record RichDocumentModel(
    string PlainText,
    string BaseFontFamily,
    int BaseFontSize,
    IReadOnlyList<RichTextSpan> Spans,
    IReadOnlyList<RichImagePlacement> Images,
    IReadOnlyList<RichParagraphLineSpacing>? LineSpacings = null,
    IReadOnlyList<RichParagraphIndent>? ParagraphIndents = null);

public abstract record RichLineSegment;

public sealed record RichTextRunSegment(
    string Text,
    bool Bold,
    bool Italic,
    bool Underline,
    bool Overstrike,
    string? FontFamily,
    int? FontSize,
    string? ForegroundHex = null) : RichLineSegment;

public sealed record RichImageSegment(
    string RelativePath,
    string Name,
    int? DisplayWidth = null,
    int? DisplayHeight = null,
    string Alignment = RichImageDefaults.DefaultAlignment,
    bool ShowCaption = true,
    bool ShowBorder = true,
    bool KeepAspectRatio = true) : RichLineSegment;
