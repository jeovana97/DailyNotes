using System.Windows;
using System.Windows.Media;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.Themes;

public interface IThemeManager
{
    AppSettings CurrentSettings { get; }
    event Action<AppSettings>? SettingsApplied;
    void ApplySettings(AppSettings settings);
}

/// <summary>
/// Gerenciador de temas dinâmicos WPF via <see cref="ResourceDictionary"/>.
/// Atualiza todos os 11 temas, 7 cores customizáveis e 3 grupos de tipografia
/// instantaneamente (0 ms) em todas as janelas abertas sem destruir nem recriar controles.
/// </summary>
public sealed class ThemeManager : IThemeManager
{
    public AppSettings CurrentSettings { get; private set; } = AppSettings.CreateDefault();
    public event Action<AppSettings>? SettingsApplied;

    public void ApplySettings(AppSettings settings)
    {
        var sanitized = new AppSettings
        {
            Id = settings.Id,
            UserId = settings.UserId,
            Tema = settings.Tema,
            CorFundo = settings.CorFundo,
            CorPainel = settings.CorPainel,
            CorMenu = settings.CorMenu,
            CorBotao = settings.CorBotao,
            CorTexto = settings.CorTexto,
            CorDestaque = settings.CorDestaque,
            CorBorda = settings.CorBorda,
            FonteGeral = settings.FonteGeral,
            TamanhoFonte = settings.TamanhoFonte,
            EstiloFonteGeral = settings.EstiloFonteGeral,
            FonteAnotacao = settings.FonteAnotacao,
            TamanhoFonteAnotacao = settings.TamanhoFonteAnotacao,
            EstiloFonteAnotacao = settings.EstiloFonteAnotacao,
            TamanhoFonteMenu = settings.TamanhoFonteMenu,
            FotoPerfil = settings.FotoPerfil,
            MenuRecolhido = settings.MenuRecolhido,
            DataAlteracao = settings.DataAlteracao
        }.Sanitize();

        CurrentSettings = sanitized;

        var app = System.Windows.Application.Current;
        if (app is null)
        {
            SettingsApplied?.Invoke(sanitized);
            return;
        }

        var isDark = WcagContrastCalculator.IsDarkColor(sanitized.CorFundo);
        var res = app.Resources;

        var primaryHover = WcagContrastCalculator.ShiftColor(sanitized.CorDestaque, isDark ? -0.18 : -0.15);
        var primaryFg = WcagContrastCalculator.ContrastTextColor(sanitized.CorDestaque);
        var secondaryBtnHover = WcagContrastCalculator.ShiftColor(sanitized.CorBotao, isDark ? 0.12 : -0.08);
        var secondaryBtnFg = WcagContrastCalculator.ContrastTextColor(sanitized.CorBotao);
        var textMuted = WcagContrastCalculator.BlendColors(sanitized.CorTexto, sanitized.CorPainel, 0.58);
        var sidebarHover = WcagContrastCalculator.BlendColors(sanitized.CorDestaque, sanitized.CorMenu, isDark ? 0.22 : 0.12);
        var inputBg = isDark
            ? WcagContrastCalculator.ShiftColor(sanitized.CorPainel, -0.12)
            : sanitized.CorPainel;

        SetBrush(res, "WindowBgBrush", sanitized.CorFundo);
        SetBrush(res, "PanelBgBrush", sanitized.CorPainel);
        SetBrush(res, "SidebarBgBrush", sanitized.CorMenu);
        SetBrush(res, "SidebarHoverBrush", sidebarHover);
        SetBrush(res, "InputBgBrush", inputBg);
        SetBrush(res, "SecondaryButtonBgBrush", sanitized.CorBotao);
        SetBrush(res, "SecondaryButtonHoverBrush", secondaryBtnHover);
        SetBrush(res, "SecondaryButtonFgBrush", secondaryBtnFg);
        SetBrush(res, "PrimaryBrush", sanitized.CorDestaque);
        SetBrush(res, "PrimaryHoverBrush", primaryHover);
        SetBrush(res, "PrimaryFgBrush", primaryFg);
        SetBrush(res, "TextPrimaryBrush", sanitized.CorTexto);
        SetBrush(res, "TextMutedBrush", textMuted);
        SetBrush(res, "BorderBrushToken", sanitized.CorBorda);

        // Cores semânticas (adaptativas claro/escuro idênticas ao config.py)
        SetBrush(res, "SuccessBrush", isDark ? "#10B981" : "#059669");
        SetBrush(res, "WarningBrush", isDark ? "#F59E0B" : "#D97706");
        SetBrush(res, "DangerBrush", isDark ? "#EF4444" : "#DC2626");
        SetBrush(res, "DangerHoverBrush", isDark ? "#DC2626" : "#B91C1C");

        // Tokens de seleção do editor e chips semânticos do Calendário Unificado (WCAG)
        SetBrush(res, "EditorSelectionBgBrush", sanitized.CorDestaque);
        SetBrush(res, "EditorSelectionFgBrush", primaryFg);
        SetBrush(res, "EditorInactiveSelectionBgBrush", WcagContrastCalculator.BlendColors(sanitized.CorDestaque, sanitized.CorPainel, 0.45));
        SetBrush(res, "CalendarNoteBrush", isDark ? "#10B981" : "#059669");
        SetBrush(res, "CalendarScheduleBrush", isDark ? "#F59E0B" : "#D97706");
        SetBrush(res, "CalendarTaskBrush", isDark ? "#3B82F6" : "#2563EB");
        SetBrush(res, "CalendarOverdueBrush", isDark ? "#EF4444" : "#DC2626");
        SetBrush(res, "CalendarCompletedBrush", isDark ? "#94A3B8" : "#64748B");
        SetBrush(res, "CalendarTodayBgBrush", WcagContrastCalculator.BlendColors(sanitized.CorDestaque, sanitized.CorPainel, isDark ? 0.25 : 0.14));

        // Tokens da barra de rolagem minimalista (acompanham automaticamente os 11 temas e cores personalizadas)
        var scrollThumbBase = WcagContrastCalculator.BlendColors(sanitized.CorTexto, sanitized.CorPainel, isDark ? 0.38 : 0.34);
        var scrollThumb = WcagContrastCalculator.BlendColors(sanitized.CorDestaque, scrollThumbBase, 0.24);
        var scrollThumbHover = WcagContrastCalculator.BlendColors(sanitized.CorDestaque, sanitized.CorPainel, isDark ? 0.72 : 0.68);
        var scrollTrackHover = WcagContrastCalculator.BlendColors(sanitized.CorBorda, sanitized.CorPainel, isDark ? 0.40 : 0.35);

        SetBrush(res, "ScrollBarThumbBrush", scrollThumb);
        SetBrush(res, "ScrollBarThumbHoverBrush", scrollThumbHover);
        SetBrush(res, "ScrollBarThumbDragBrush", sanitized.CorDestaque);
        SetBrush(res, "ScrollBarTrackHoverBrush", scrollTrackHover);

        // Tipografia dinâmica (3 grupos independentes)
        res["AppFontFamily"] = new FontFamily(sanitized.FonteGeral);
        res["AppFontSize"] = (double)sanitized.TamanhoFonte;
        res["AppFontWeight"] = string.Equals(sanitized.EstiloFonteGeral, "bold", StringComparison.OrdinalIgnoreCase)
            ? FontWeights.SemiBold
            : FontWeights.Normal;

        res["NoteFontFamily"] = new FontFamily(sanitized.FonteAnotacao);
        res["NoteFontSize"] = (double)sanitized.TamanhoFonteAnotacao;
        res["NoteFontWeight"] = string.Equals(sanitized.EstiloFonteAnotacao, "bold", StringComparison.OrdinalIgnoreCase)
            ? FontWeights.SemiBold
            : FontWeights.Normal;

        res["MenuFontSize"] = (double)sanitized.TamanhoFonteMenu;

        SettingsApplied?.Invoke(sanitized);
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }
}
