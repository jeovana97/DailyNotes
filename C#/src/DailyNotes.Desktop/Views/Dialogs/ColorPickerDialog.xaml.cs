using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class ColorPickerDialog : Window
{
    private static readonly string[] QuickPalette =
    [
        // Neutros claros e escuros
        "#FFFFFF", "#F8FAFC", "#F1F5F9", "#E2E8F0", "#CBD5E1", "#94A3B8",
        "#64748B", "#475569", "#334155", "#1E293B", "#0F172A", "#0B1120",
        // Azuis e Índigos
        "#EFF6FF", "#DBEAFE", "#93C5FD", "#3B82F6", "#2563EB", "#1D4ED8",
        "#EEF2FF", "#C7D2FE", "#6366F1", "#4F46E5", "#4338CA", "#1E1B4B",
        // Roxos, Lilases e Rosas
        "#F5F3FF", "#EDE9FE", "#C4B5FD", "#8B5CF6", "#7C3AED", "#A855F7",
        "#FDF2F8", "#FCE7F3", "#F9A8D4", "#EC4899", "#DB2777", "#500724",
        // Verdes, Amarelos, Laranjas e Vermelhos
        "#F0FDF4", "#DCFCE7", "#86EFAC", "#16A34A", "#10B981", "#059669",
        "#FEFCE8", "#FEF08A", "#CA8A04", "#F59E0B", "#EA580C", "#DC2626"
    ];

    private bool _updating;

    public string SelectedHex { get; private set; }

    public ColorPickerDialog(string initialHex, string colorLabel)
    {
        InitializeComponent();
        TxtTitle.Text = $"🎨 {colorLabel}";
        SelectedHex = WcagContrastCalculator.NormalizeHexColor(initialHex, "#2563EB");

        BuildQuickPalette();
        ApplyHexToControls(SelectedHex);
    }

    private void BuildQuickPalette()
    {
        foreach (var hex in QuickPalette)
        {
            var swatch = new Border
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = hex
            };

            swatch.MouseLeftButtonUp += (_, _) => ApplyHexToControls(hex);
            SwatchesGrid.Children.Add(swatch);
        }
    }

    private void ApplyHexToControls(string hex)
    {
        var normalized = WcagContrastCalculator.NormalizeHexColor(hex, SelectedHex);
        var (r, g, b) = WcagContrastCalculator.HexToRgb(normalized);

        _updating = true;
        try
        {
            SelectedHex = normalized;
            TxtHex.Text = normalized;
            SliderR.Value = r;
            SliderG.Value = g;
            SliderB.Value = b;
            TxtR.Text = r.ToString();
            TxtG.Text = g.ToString();
            TxtB.Text = b.ToString();
            PreviewSwatch.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
        }
        finally
        {
            _updating = false;
        }
    }

    private void RgbSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        var r = (byte)Math.Round(SliderR.Value);
        var g = (byte)Math.Round(SliderG.Value);
        var b = (byte)Math.Round(SliderB.Value);
        ApplyHexToControls(WcagContrastCalculator.RgbToHex(r, g, b));
    }

    private void TxtHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        var raw = (TxtHex.Text ?? string.Empty).Trim();
        var candidate = raw.StartsWith('#') ? raw : "#" + raw;
        if (candidate.Length == 7 &&
            WcagContrastCalculator.NormalizeHexColor(candidate, "__INVALID__") != "__INVALID__")
        {
            var caret = TxtHex.CaretIndex;
            ApplyHexToControls(candidate);
            TxtHex.CaretIndex = Math.Min(caret, (TxtHex.Text ?? string.Empty).Length);
        }
    }

    private void BtnConfirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
