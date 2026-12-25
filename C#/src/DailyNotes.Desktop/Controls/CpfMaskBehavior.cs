using System.Windows;
using System.Windows.Controls;

namespace DailyNotes.Desktop.Controls;

/// <summary>
/// Attached Behavior WPF para máscara automática de CPF (<c>000.000.000-00</c>) em TextBox.
/// </summary>
public static class CpfMaskBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(CpfMaskBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty IsUpdatingProperty =
        DependencyProperty.RegisterAttached("IsUpdating", typeof(bool), typeof(CpfMaskBehavior), new PropertyMetadata(false));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb) return;

        if ((bool)e.NewValue)
        {
            tb.MaxLength = 14;
            tb.TextChanged += OnTextChanged;
        }
        else
        {
            tb.TextChanged -= OnTextChanged;
        }
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox tb || (bool)tb.GetValue(IsUpdatingProperty))
        {
            return;
        }

        var raw = tb.Text ?? string.Empty;
        var caret = tb.CaretIndex;

        // Conta quantos dígitos havia antes do cursor para reposicioná-lo corretamente
        var digitsBeforeCaret = 0;
        for (var i = 0; i < Math.Min(caret, raw.Length); i++)
        {
            if (char.IsDigit(raw[i])) digitsBeforeCaret++;
        }

        var digits = new string(raw.Where(char.IsDigit).Take(11).ToArray());
        var formatted = FormatPartialCpf(digits);

        if (formatted == raw)
        {
            return;
        }

        tb.SetValue(IsUpdatingProperty, true);
        try
        {
            tb.Text = formatted;
            var newCaret = 0;
            var seenDigits = 0;
            while (newCaret < formatted.Length && seenDigits < digitsBeforeCaret)
            {
                if (char.IsDigit(formatted[newCaret])) seenDigits++;
                newCaret++;
            }

            tb.CaretIndex = newCaret;
        }
        finally
        {
            tb.SetValue(IsUpdatingProperty, false);
        }
    }

    private static string FormatPartialCpf(string digits) => digits.Length switch
    {
        <= 3 => digits,
        <= 6 => $"{digits[..3]}.{digits[3..]}",
        <= 9 => $"{digits[..3]}.{digits[3..6]}.{digits[6..]}",
        _ => $"{digits[..3]}.{digits[3..6]}.{digits[6..9]}-{digits[9..]}"
    };
}
