using DailyNotes.Domain.Rules;

namespace DailyNotes.Domain.Entities;

public sealed record ThemePreset(
    string Key,
    string DisplayName,
    string CorFundo,
    string CorPainel,
    string CorMenu,
    string CorBotao,
    string CorTexto,
    string CorDestaque,
    string CorBorda);

/// <summary>
/// Preferências visuais e de personalização por usuário mapeadas à tabela <c>CONFIGURACOES</c>.
/// </summary>
public sealed class AppSettings
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public string Tema { get; set; } = "claro";
    public string CorFundo { get; set; } = "#F8FAFC";
    public string CorPainel { get; set; } = "#FFFFFF";
    public string CorMenu { get; set; } = "#F1F5F9";
    public string CorBotao { get; set; } = "#E2E8F0";
    public string CorTexto { get; set; } = "#0F172A";
    public string CorDestaque { get; set; } = "#2563EB";
    public string CorBorda { get; set; } = "#CBD5E1";
    public string FonteGeral { get; set; } = "Segoe UI";
    public int TamanhoFonte { get; set; } = 13;
    public string EstiloFonteGeral { get; set; } = "normal";
    public string FonteAnotacao { get; set; } = "Segoe UI";
    public int TamanhoFonteAnotacao { get; set; } = 15;
    public string EstiloFonteAnotacao { get; set; } = "normal";
    public int TamanhoFonteMenu { get; set; } = 13;
    public string FotoPerfil { get; set; } = string.Empty;
    public bool MenuRecolhido { get; set; }
    public string DataAlteracao { get; set; } = string.Empty;

    public string AppearanceMode => WcagContrastCalculator.ResolveAppearanceMode(CorFundo);

    public AppSettings Clone() => new()
    {
        Id = Id,
        UserId = UserId,
        Tema = Tema,
        CorFundo = CorFundo,
        CorPainel = CorPainel,
        CorMenu = CorMenu,
        CorBotao = CorBotao,
        CorTexto = CorTexto,
        CorDestaque = CorDestaque,
        CorBorda = CorBorda,
        FonteGeral = FonteGeral,
        TamanhoFonte = TamanhoFonte,
        EstiloFonteGeral = EstiloFonteGeral,
        FonteAnotacao = FonteAnotacao,
        TamanhoFonteAnotacao = TamanhoFonteAnotacao,
        EstiloFonteAnotacao = EstiloFonteAnotacao,
        TamanhoFonteMenu = TamanhoFonteMenu,
        FotoPerfil = FotoPerfil,
        MenuRecolhido = MenuRecolhido,
        DataAlteracao = DataAlteracao
    };

    public bool VisualEquals(AppSettings? other)
    {
        if (other is null) return false;
        return string.Equals(Tema, other.Tema, StringComparison.OrdinalIgnoreCase)
            && string.Equals(CorFundo, other.CorFundo, StringComparison.OrdinalIgnoreCase)
            && string.Equals(CorPainel, other.CorPainel, StringComparison.OrdinalIgnoreCase)
            && string.Equals(CorMenu, other.CorMenu, StringComparison.OrdinalIgnoreCase)
            && string.Equals(CorBotao, other.CorBotao, StringComparison.OrdinalIgnoreCase)
            && string.Equals(CorTexto, other.CorTexto, StringComparison.OrdinalIgnoreCase)
            && string.Equals(CorDestaque, other.CorDestaque, StringComparison.OrdinalIgnoreCase)
            && string.Equals(CorBorda, other.CorBorda, StringComparison.OrdinalIgnoreCase)
            && string.Equals(FonteGeral, other.FonteGeral, StringComparison.OrdinalIgnoreCase)
            && TamanhoFonte == other.TamanhoFonte
            && string.Equals(EstiloFonteGeral, other.EstiloFonteGeral, StringComparison.OrdinalIgnoreCase)
            && string.Equals(FonteAnotacao, other.FonteAnotacao, StringComparison.OrdinalIgnoreCase)
            && TamanhoFonteAnotacao == other.TamanhoFonteAnotacao
            && string.Equals(EstiloFonteAnotacao, other.EstiloFonteAnotacao, StringComparison.OrdinalIgnoreCase)
            && TamanhoFonteMenu == other.TamanhoFonteMenu
            && string.Equals(FotoPerfil, other.FotoPerfil, StringComparison.Ordinal);
    }

    public static AppSettings CreateDefault(long userId = 0, string themeKey = "claro")
    {
        var preset = ThemePresets.GetPreset(themeKey);
        return new AppSettings
        {
            UserId = userId,
            Tema = preset.Key,
            CorFundo = preset.CorFundo,
            CorPainel = preset.CorPainel,
            CorMenu = preset.CorMenu,
            CorBotao = preset.CorBotao,
            CorTexto = preset.CorTexto,
            CorDestaque = preset.CorDestaque,
            CorBorda = preset.CorBorda,
            FonteGeral = "Segoe UI",
            TamanhoFonte = 13,
            EstiloFonteGeral = "normal",
            FonteAnotacao = "Segoe UI",
            TamanhoFonteAnotacao = 15,
            EstiloFonteAnotacao = "normal",
            TamanhoFonteMenu = 13,
            FotoPerfil = string.Empty,
            MenuRecolhido = false,
            DataAlteracao = string.Empty
        };
    }

    public AppSettings Sanitize()
    {
        var normalizedKey = ThemePresets.NormalizeThemeKey(Tema);
        var preset = ThemePresets.GetPreset(normalizedKey);

        Tema = normalizedKey;
        CorFundo = WcagContrastCalculator.NormalizeHexColor(CorFundo, preset.CorFundo);
        CorPainel = WcagContrastCalculator.NormalizeHexColor(CorPainel, preset.CorPainel);
        CorMenu = WcagContrastCalculator.NormalizeHexColor(CorMenu, preset.CorMenu);
        CorBotao = WcagContrastCalculator.NormalizeHexColor(CorBotao, preset.CorBotao);
        CorTexto = WcagContrastCalculator.NormalizeHexColor(CorTexto, preset.CorTexto);
        CorDestaque = WcagContrastCalculator.NormalizeHexColor(CorDestaque, preset.CorDestaque);
        CorBorda = WcagContrastCalculator.NormalizeHexColor(CorBorda, preset.CorBorda);

        FonteGeral = string.IsNullOrWhiteSpace(FonteGeral) ? "Segoe UI" : FonteGeral.Trim();
        TamanhoFonte = Math.Clamp(TamanhoFonte == 0 ? 13 : TamanhoFonte, 9, 22);
        EstiloFonteGeral = string.Equals(EstiloFonteGeral?.Trim(), "bold", StringComparison.OrdinalIgnoreCase) ? "bold" : "normal";

        FonteAnotacao = string.IsNullOrWhiteSpace(FonteAnotacao) ? "Segoe UI" : FonteAnotacao.Trim();
        TamanhoFonteAnotacao = Math.Clamp(TamanhoFonteAnotacao == 0 ? 15 : TamanhoFonteAnotacao, 10, 32);
        EstiloFonteAnotacao = string.Equals(EstiloFonteAnotacao?.Trim(), "bold", StringComparison.OrdinalIgnoreCase) ? "bold" : "normal";

        TamanhoFonteMenu = Math.Clamp(TamanhoFonteMenu == 0 ? 13 : TamanhoFonteMenu, 10, 20);
        FotoPerfil = (FotoPerfil ?? string.Empty).Trim();
        return this;
    }
}

public static class ThemePresets
{
    public static IReadOnlyList<ThemePreset> All { get; } =
    [
        new("claro", "Claro (padrão)", "#F8FAFC", "#FFFFFF", "#F1F5F9", "#E2E8F0", "#0F172A", "#2563EB", "#CBD5E1"),
        new("escuro", "Escuro", "#0B1120", "#1E293B", "#0F172A", "#334155", "#F8FAFC", "#3B82F6", "#334155"),
        new("azul", "Azul", "#EFF6FF", "#FFFFFF", "#DBEAFE", "#BFDBFE", "#0F172A", "#1D4ED8", "#93C5FD"),
        new("roxo", "Roxo", "#F5F3FF", "#FFFFFF", "#EDE9FE", "#DDD6FE", "#1E1B4B", "#7C3AED", "#C4B5FD"),
        new("lilas", "Lilás", "#FAF5FF", "#FFFFFF", "#F3E8FF", "#E9D5FF", "#3B0764", "#A855F7", "#D8B4FE"),
        new("rosa", "Rosa", "#FDF2F8", "#FFFFFF", "#FCE7F3", "#FBCFE8", "#500724", "#DB2777", "#F9A8D4"),
        new("vermelho", "Vermelho", "#FEF2F2", "#FFFFFF", "#FEE2E2", "#FECACA", "#450A0A", "#DC2626", "#FCA5A5"),
        new("amarelo", "Amarelo", "#FEFCE8", "#FFFFFF", "#FEF9C3", "#FEF08A", "#422006", "#CA8A04", "#FACC15"),
        new("laranja", "Laranja", "#FFF7ED", "#FFFFFF", "#FFEDD5", "#FED7AA", "#431407", "#EA580C", "#FDBA74"),
        new("verde", "Verde", "#F0FDF4", "#FFFFFF", "#DCFCE7", "#BBF7D0", "#052E16", "#16A34A", "#86EFAC"),
        new("personalizado", "Personalizado", "#F8FAFC", "#FFFFFF", "#F1F5F9", "#E2E8F0", "#0F172A", "#2563EB", "#CBD5E1")
    ];

    private static readonly Dictionary<string, ThemePreset> ByKey =
        All.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);

    public static string NormalizeThemeKey(string? raw)
    {
        var key = (raw ?? "claro").Trim().ToLowerInvariant();
        return key switch
        {
            "light" or "claro (padrão)" or "claro (padrao)" => "claro",
            "dark" => "escuro",
            "lilás" => "lilas",
            _ when ByKey.ContainsKey(key) => key,
            _ => "claro"
        };
    }

    public static ThemePreset GetPreset(string? rawKey)
    {
        var key = NormalizeThemeKey(rawKey);
        return ByKey[key];
    }
}
