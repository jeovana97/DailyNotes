using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DailyNotes.Application.RichEditor;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class LineSpacingDialog : Window
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    public double SelectedSpacing { get; private set; }

    public LineSpacingDialog(double currentSpacing)
    {
        InitializeComponent();

        SelectedSpacing = RichLineSpacingDefaults.Normalize(currentSpacing);
        TxtSpacingValue.Text = FormatSpacingBr(SelectedSpacing);
        UpdatePreview(SelectedSpacing);

        Loaded += (_, _) =>
        {
            TxtSpacingValue.Focus();
            TxtSpacingValue.SelectAll();
        };
    }

    public static bool TryParseSpacingInput(string? raw, out double parsedValue, out string errorMessage)
    {
        parsedValue = RichLineSpacingDefaults.DefaultSpacing;
        errorMessage = string.Empty;

        var trimmed = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            errorMessage = "Informe um valor numérico para o espaçamento.";
            return false;
        }

        // Aceita tanto vírgula (PT-BR) quanto ponto decimal
        var normalizedText = trimmed.Replace(',', '.');
        if (!double.TryParse(normalizedText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var val) ||
            double.IsNaN(val) || double.IsInfinity(val))
        {
            errorMessage = "Valor inválido. Exemplo: 1,15 ou 1,5 ou 2,0.";
            return false;
        }

        if (val < RichLineSpacingDefaults.MinSpacing || val > RichLineSpacingDefaults.MaxSpacing)
        {
            errorMessage = $"Informe um valor entre {RichLineSpacingDefaults.MinSpacing.ToString("0.00", PtBr)} e {RichLineSpacingDefaults.MaxSpacing.ToString("0.00", PtBr)}.";
            return false;
        }

        parsedValue = RichLineSpacingDefaults.Normalize(val);
        return true;
    }

    public static string FormatSpacingBr(double value)
    {
        var norm = RichLineSpacingDefaults.Normalize(value);
        // Exibe 1 casa decimal para múltiplos exatos de 0,1 (1,0 / 1,5 / 2,0) e 2 casas quando necessário (1,15 / 1,25)
        var twoDecimals = Math.Round(norm * 100) % 10 != 0;
        return norm.ToString(twoDecimals ? "0.00" : "0.0", PtBr);
    }

    private void TxtSpacingValue_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TryParseSpacingInput(TxtSpacingValue.Text, out var parsed, out var err))
        {
            TxtError.Visibility = Visibility.Collapsed;
            BtnApply.IsEnabled = true;
            UpdatePreview(parsed);
        }
        else
        {
            TxtError.Text = err;
            TxtError.Visibility = Visibility.Visible;
            BtnApply.IsEnabled = false;
        }
    }

    private void BtnDecrease_Click(object sender, RoutedEventArgs e) => StepValue(-0.05);
    private void BtnIncrease_Click(object sender, RoutedEventArgs e) => StepValue(+0.05);

    private void StepValue(double delta)
    {
        var current = TryParseSpacingInput(TxtSpacingValue.Text, out var parsed, out _)
            ? parsed
            : SelectedSpacing;

        var next = RichLineSpacingDefaults.Normalize(current + delta);
        TxtSpacingValue.Text = FormatSpacingBr(next);
        TxtSpacingValue.Focus();
        TxtSpacingValue.CaretIndex = TxtSpacingValue.Text.Length;
    }

    private void UpdatePreview(double spacing)
    {
        var baseHeight = Math.Max(TxtPreview.FontSize * 1.15, TxtPreview.FontSize * TxtPreview.FontFamily.LineSpacing);
        TxtPreview.LineHeight = Math.Round(baseHeight * spacing, 2);
        TxtPreview.LineStackingStrategy = spacing < 1.0
            ? LineStackingStrategy.BlockLineHeight
            : LineStackingStrategy.MaxHeight;
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseSpacingInput(TxtSpacingValue.Text, out var parsed, out var err))
        {
            TxtError.Text = err;
            TxtError.Visibility = Visibility.Visible;
            return;
        }

        SelectedSpacing = parsed;
        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            BtnApply_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }
}
