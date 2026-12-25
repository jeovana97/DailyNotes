using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DailyNotes.Desktop.Controls;

/// <summary>
/// Attached Behavior WPF para campos de data no formato <c>DD/MM/AAAA</c>
/// com auto-barra, zero à esquerda inteligente, colagem ISO/BR e os 7 atalhos rápidos oficiais:
/// <c>H</c> (Hoje), <c>A</c> (Amanhã), <c>O</c> (Ontem), <c>I</c> (Início do mês),
/// <c>F</c> (Fim do mês), <c>Q</c> (01/01) e <c>W</c> (31/12).
/// </summary>
public static class DateMaskBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(DateMaskBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty AllowQuickShortcutsProperty =
        DependencyProperty.RegisterAttached(
            "AllowQuickShortcuts",
            typeof(bool),
            typeof(DateMaskBehavior),
            new PropertyMetadata(true));

    private static readonly DependencyProperty IsUpdatingProperty =
        DependencyProperty.RegisterAttached("IsUpdating", typeof(bool), typeof(DateMaskBehavior), new PropertyMetadata(false));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    public static bool GetAllowQuickShortcuts(DependencyObject obj) => (bool)obj.GetValue(AllowQuickShortcutsProperty);
    public static void SetAllowQuickShortcuts(DependencyObject obj, bool value) => obj.SetValue(AllowQuickShortcutsProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb) return;

        if ((bool)e.NewValue)
        {
            tb.MaxLength = 10;
            tb.PreviewKeyDown += OnPreviewKeyDown;
            tb.PreviewTextInput += OnPreviewTextInput;
            tb.TextChanged += OnTextChanged;
            DataObject.AddPastingHandler(tb, OnPasting);
        }
        else
        {
            tb.PreviewKeyDown -= OnPreviewKeyDown;
            tb.PreviewTextInput -= OnPreviewTextInput;
            tb.TextChanged -= OnTextChanged;
            DataObject.RemovePastingHandler(tb, OnPasting);
        }
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || tb.IsReadOnly) return;

        var mods = Keyboard.Modifiers;
        if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return;

        if (GetAllowQuickShortcuts(tb))
        {
            var shortcutDate = TryResolveQuickShortcut(e.Key, DateOnly.FromDateTime(DateTime.Today));
            if (shortcutDate.HasValue)
            {
                ApplyFormattedText(tb, shortcutDate.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
                e.Handled = true;
                return;
            }
        }
    }

    private static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox tb || tb.IsReadOnly || string.IsNullOrEmpty(e.Text)) return;

        // Permite barra '/' para zero à esquerda inteligente (ex.: "5/" -> "05/", "05/3/" -> "05/03/")
        if (e.Text == "/")
        {
            var current = tb.Text ?? string.Empty;
            var caret = tb.CaretIndex;
            if (tb.SelectionLength == 0 && caret == current.Length)
            {
                if (current.Length == 1 && char.IsDigit(current[0]))
                {
                    ApplyFormattedText(tb, $"0{current}/");
                    e.Handled = true;
                    return;
                }
                if (current.Length == 4 && current[2] == '/' && char.IsDigit(current[3]))
                {
                    ApplyFormattedText(tb, $"{current[..3]}0{current[3]}/");
                    e.Handled = true;
                    return;
                }
            }

            e.Handled = true;
            return;
        }

        // Bloqueia letras/símbolos não numéricos (atalhos rápidos já tratados em PreviewKeyDown)
        if (!e.Text.All(char.IsDigit))
        {
            e.Handled = true;
        }
    }

    private static void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox tb || tb.IsReadOnly) return;
        if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;

        var pasted = (e.DataObject.GetData(DataFormats.UnicodeText) as string ?? string.Empty).Trim();
        var normalized = TryNormalizePastedDate(pasted);
        if (normalized is not null)
        {
            e.CancelCommand();
            ApplyFormattedText(tb, normalized);
        }
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox tb || (bool)tb.GetValue(IsUpdatingProperty)) return;

        var raw = tb.Text ?? string.Empty;
        if (string.IsNullOrEmpty(raw)) return;

        // Caso alguém atribua ISO via binding/código, normaliza para DD/MM/AAAA
        if (raw.Length == 10 && raw[4] == '-' && raw[7] == '-' &&
            DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoDate))
        {
            ApplyFormattedText(tb, isoDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
            return;
        }

        var caret = tb.CaretIndex;
        var digitsBeforeCaret = 0;
        for (var i = 0; i < Math.Min(caret, raw.Length); i++)
        {
            if (char.IsDigit(raw[i])) digitsBeforeCaret++;
        }

        var digits = new string(raw.Where(char.IsDigit).Take(8).ToArray());
        var formatted = FormatPartialDate(digits);

        if (formatted == raw) return;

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

            if (newCaret < formatted.Length && formatted[newCaret] == '/' && digitsBeforeCaret is 2 or 4)
            {
                newCaret++;
            }

            tb.CaretIndex = Math.Clamp(newCaret, 0, formatted.Length);
        }
        finally
        {
            tb.SetValue(IsUpdatingProperty, false);
        }
    }

    private static void ApplyFormattedText(TextBox tb, string text)
    {
        tb.SetValue(IsUpdatingProperty, true);
        try
        {
            tb.Text = text;
            tb.CaretIndex = text.Length;
        }
        finally
        {
            tb.SetValue(IsUpdatingProperty, false);
        }

        // Garante atualização imediata do binding TwoWay (mesmo quando UpdateSourceTrigger=PropertyChanged)
        tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    public static DateOnly? TryResolveQuickShortcut(Key key, DateOnly today) => key switch
    {
        Key.H => today,
        Key.A => today.AddDays(1),
        Key.O => today.AddDays(-1),
        Key.I => new DateOnly(today.Year, today.Month, 1),
        Key.F => new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)),
        Key.Q => new DateOnly(today.Year, 1, 1),
        Key.W => new DateOnly(today.Year, 12, 31),
        _ => null
    };

    public static string FormatPartialDate(string digits) => digits.Length switch
    {
        <= 2 => digits,
        <= 4 => $"{digits[..2]}/{digits[2..]}",
        _ => $"{digits[..2]}/{digits[2..4]}/{digits[4..]}"
    };

    public static string? TryNormalizePastedDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim();

        // YYYY-MM-DD ou YYYY-MM-DD HH:mm:ss
        if (clean.Length >= 10 && clean[4] == '-' && clean[7] == '-' &&
            DateOnly.TryParseExact(clean[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso))
        {
            return iso.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        // DD/MM/AAAA ou DD-MM-AAAA
        var slashClean = clean.Replace('-', '/');
        if (slashClean.Length >= 10 &&
            DateOnly.TryParseExact(slashClean[..10], "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var br))
        {
            return br.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        // 8 dígitos DDMMAAAA
        var digits = new string(clean.Where(char.IsDigit).ToArray());
        if (digits.Length == 8)
        {
            var formatted = FormatPartialDate(digits);
            if (DateOnly.TryParseExact(formatted, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var brDigits))
            {
                return brDigits.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            }
        }

        return null;
    }
}
