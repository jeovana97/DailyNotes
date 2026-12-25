using System.Globalization;
using System.Text.RegularExpressions;

namespace DailyNotes.Domain.Rules;

/// <summary>
/// Cálculos de cor, luminância percebida e contraste WCAG 2.1 com paridade ao <c>utils/theme_manager.py</c>.
/// </summary>
public static partial class WcagContrastCalculator
{
    [GeneratedRegex(@"^#[0-9A-Fa-f]{6}$")]
    private static partial Regex Hex6Regex();

    public static string NormalizeHexColor(string? hex, string fallback = "#FFFFFF")
    {
        var raw = (hex ?? string.Empty).Trim();
        if (!raw.StartsWith('#') && raw.Length == 6)
        {
            raw = "#" + raw;
        }

        return Hex6Regex().IsMatch(raw)
            ? raw.ToUpperInvariant()
            : fallback.ToUpperInvariant();
    }

    public static (byte R, byte G, byte B) HexToRgb(string hex)
    {
        var normalized = NormalizeHexColor(hex);
        var r = byte.Parse(normalized.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var g = byte.Parse(normalized.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var b = byte.Parse(normalized.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (r, g, b);
    }

    public static string RgbToHex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";

    public static bool IsDarkColor(string hex)
    {
        var (r, g, b) = HexToRgb(hex);
        var perceivedLuminance = 0.299 * r + 0.587 * g + 0.114 * b;
        return perceivedLuminance < 140.0;
    }

    public static string ResolveAppearanceMode(string backgroundHex) =>
        IsDarkColor(backgroundHex) ? "dark" : "light";

    public static string ContrastTextColor(string backgroundHex) =>
        IsDarkColor(backgroundHex) ? "#FFFFFF" : "#0F172A";

    public static double RelativeLuminance(string hex)
    {
        static double Linearize(byte channel)
        {
            var c = channel / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        var (r, g, b) = HexToRgb(hex);
        return 0.2126 * Linearize(r) + 0.7152 * Linearize(g) + 0.0722 * Linearize(b);
    }

    public static double ContrastRatio(string hexA, string hexB)
    {
        var l1 = RelativeLuminance(hexA);
        var l2 = RelativeLuminance(hexB);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static string EnsureReadableText(string preferredForeground, string backgroundHex, double minRatio = 4.5)
    {
        var fg = NormalizeHexColor(preferredForeground, "#0F172A");
        var bg = NormalizeHexColor(backgroundHex, "#FFFFFF");
        if (ContrastRatio(fg, bg) >= minRatio)
        {
            return fg;
        }

        var whiteRatio = ContrastRatio("#FFFFFF", bg);
        var darkRatio = ContrastRatio("#0F172A", bg);
        return whiteRatio >= darkRatio ? "#FFFFFF" : "#0F172A";
    }

    public static string ShiftColor(string hex, double factor)
    {
        var (r, g, b) = HexToRgb(hex);
        byte Shift(byte c)
        {
            var val = factor >= 0
                ? c + (255 - c) * factor
                : c * Math.Max(0.0, 1.0 + factor);
            return (byte)Math.Clamp((int)Math.Round(val), 0, 255);
        }

        return RgbToHex(Shift(r), Shift(g), Shift(b));
    }

    public static string BlendColors(string hexA, string hexB, double weightA)
    {
        var (r1, g1, b1) = HexToRgb(hexA);
        var (r2, g2, b2) = HexToRgb(hexB);
        var w = Math.Clamp(weightA, 0.0, 1.0);
        var inv = 1.0 - w;

        var r = (byte)Math.Clamp((int)Math.Round(r1 * w + r2 * inv), 0, 255);
        var g = (byte)Math.Clamp((int)Math.Round(g1 * w + g2 * inv), 0, 255);
        var b = (byte)Math.Clamp((int)Math.Round(b1 * w + b2 * inv), 0, 255);
        return RgbToHex(r, g, b);
    }

    /// <summary>
    /// Avalia a legibilidade WCAG 2.1 da paleta configurada e retorna alerta amigável quando há baixo contraste.
    /// </summary>
    public static string EvaluatePaletteContrastWarning(
        string corFundo,
        string corPainel,
        string corMenu,
        string corTexto)
    {
        var issues = new List<string>();

        var ratioPainel = ContrastRatio(corTexto, corPainel);
        if (ratioPainel < 4.5)
        {
            issues.Add($"Texto sobre Painel ({ratioPainel:F1}:1 — recomendado ≥ 4.5:1)");
        }

        var ratioFundo = ContrastRatio(corTexto, corFundo);
        if (ratioFundo < 4.5)
        {
            issues.Add($"Texto sobre Fundo ({ratioFundo:F1}:1 — recomendado ≥ 4.5:1)");
        }

        var ratioMenu = ContrastRatio(corTexto, corMenu);
        if (ratioMenu < 4.5)
        {
            issues.Add($"Texto sobre Menu ({ratioMenu:F1}:1 — recomendado ≥ 4.5:1)");
        }

        return issues.Count == 0
            ? string.Empty
            : "⚠️ Contraste baixo detectado: " + string.Join(" • ", issues) + ".";
    }
}
