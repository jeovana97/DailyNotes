using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DailyNotes.Desktop.Controls;

/// <summary>
/// Attached Behavior WPF para campos de horário no formato <c>HH:MM</c> (00:00 a 23:59),
/// com paridade integral à máscara original do Python (<c>utils/input_masks.py</c>):
/// auto-inserção de <c>:</c>, zero à esquerda inteligente (<c>3..9</c> -> <c>03:..09:</c> e <c>9:</c> -> <c>09:</c>),
/// validação preventiva de hora/minuto, <c>Backspace</c>/<c>Delete</c> inteligentes sobre <c>:</c>
/// e normalização de colagem (<c>H:M</c>, <c>HH:MM</c>, <c>HH:MM:SS</c>, <c>HHhMM</c>, <c>HHMM</c>).
/// </summary>
public static partial class TimeMaskBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(TimeMaskBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty IsUpdatingProperty =
        DependencyProperty.RegisterAttached("IsUpdating", typeof(bool), typeof(TimeMaskBehavior), new PropertyMetadata(false));

    [GeneratedRegex(@"^(\d{1,2})[:hH](\d{1,2})(?::\d{1,2})?\b")]
    private static partial Regex ColonOrHTimeRegex();

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb) return;

        if ((bool)e.NewValue)
        {
            tb.MaxLength = 5;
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

        // Bloqueia espaço (PreviewTextInput não dispara para espaço no WPF)
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back)
        {
            if (HandleBackspace(tb))
            {
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Delete)
        {
            if (HandleDelete(tb))
            {
                e.Handled = true;
            }
        }
    }

    private static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox tb || tb.IsReadOnly || string.IsNullOrEmpty(e.Text)) return;

        // Separador ':' ou 'h'/'H' digitado manualmente
        if (e.Text is ":" or "h" or "H")
        {
            var current = tb.Text ?? string.Empty;
            if (tb.SelectionLength == 0 && tb.CaretIndex == current.Length)
            {
                var digits = ExtractDigits(current, 4);
                if (digits.Length == 1)
                {
                    var padded = "0" + digits;
                    if (IsPlausibleTimePrefix(padded))
                    {
                        var formatted = FormatTimeDigits(padded, trailingSeparator: true);
                        ApplyFormattedText(tb, formatted, formatted.Length);
                    }
                }
            }

            e.Handled = true;
            return;
        }

        // Bloqueia caracteres não numéricos
        if (!e.Text.All(char.IsDigit))
        {
            e.Handled = true;
            return;
        }

        // Processa cada dígito com validação preventiva e auto-zero inteligente
        foreach (var ch in e.Text)
        {
            var text = tb.Text ?? string.Empty;
            var selStart = tb.SelectionStart;
            var selEnd = selStart + tb.SelectionLength;

            var prefixDigits = ExtractDigits(text[..selStart], 4);
            var suffixDigits = ExtractDigits(text[selEnd..], 4);
            var atEnd = suffixDigits.Length == 0;

            var inserted = ch.ToString();
            if (atEnd && prefixDigits.Length == 0 && ch is >= '3' and <= '9')
            {
                inserted = "0" + ch;
            }

            var candidate = prefixDigits + inserted + suffixDigits;
            if (candidate.Length > 4 || !IsPlausibleTimePrefix(candidate))
            {
                e.Handled = true;
                return;
            }

            var formatted = FormatTimeDigits(candidate, trailingSeparator: atEnd);
            var newCaret = DigitIndexToCaret(prefixDigits.Length + inserted.Length, formatted, skipTrailingColon: true);
            ApplyFormattedText(tb, formatted, newCaret);
        }

        e.Handled = true;
    }

    private static void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox tb || tb.IsReadOnly) return;
        if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;

        var pasted = (e.DataObject.GetData(DataFormats.UnicodeText) as string ?? string.Empty).Trim();
        e.CancelCommand();

        var text = tb.Text ?? string.Empty;
        var selStart = tb.SelectionStart;
        var selEnd = selStart + tb.SelectionLength;

        if (string.IsNullOrEmpty(text) || (selStart == 0 && selEnd == text.Length))
        {
            var normalized = NormalizePastedTime(pasted);
            ApplyFormattedText(tb, normalized, normalized.Length);
            return;
        }

        var pastedDigits = ExtractDigits(NormalizePastedTime(pasted), 4);
        var prefixDigits = ExtractDigits(text[..selStart], 4);
        var suffixDigits = ExtractDigits(text[selEnd..], 4);
        var combined = (prefixDigits + pastedDigits + suffixDigits);
        if (combined.Length > 4) combined = combined[..4];

        var accepted = FilterPlausiblePrefix(combined);
        var formatted = FormatTimeDigits(accepted, trailingSeparator: false);
        var newCaret = DigitIndexToCaret(Math.Min(prefixDigits.Length + pastedDigits.Length, accepted.Length), formatted, skipTrailingColon: true);
        ApplyFormattedText(tb, formatted, newCaret);
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox tb || (bool)tb.GetValue(IsUpdatingProperty)) return;

        var raw = tb.Text ?? string.Empty;
        if (string.IsNullOrEmpty(raw)) return;

        var normalized = NormalizePastedTime(raw);
        if (normalized == raw) return;

        ApplyFormattedText(tb, normalized, normalized.Length);
    }

    private static bool HandleBackspace(TextBox tb)
    {
        var text = tb.Text ?? string.Empty;
        var selStart = tb.SelectionStart;
        var selLen = tb.SelectionLength;

        if (selLen > 0)
        {
            var prefixDigits = ExtractDigits(text[..selStart], 4);
            var suffixDigits = ExtractDigits(text[(selStart + selLen)..], 4);
            var combined = FilterPlausiblePrefix(prefixDigits + suffixDigits);
            var formatted = FormatTimeDigits(combined, trailingSeparator: false);
            var caret = DigitIndexToCaret(Math.Min(prefixDigits.Length, combined.Length), formatted, skipTrailingColon: false);
            ApplyFormattedText(tb, formatted, caret);
            return true;
        }

        if (selStart == 0) return true;

        var digitsBefore = ExtractDigits(text[..selStart], 4);
        var digitsAfter = ExtractDigits(text[selStart..], 4);
        if (digitsBefore.Length == 0)
        {
            var formattedEmpty = FormatTimeDigits(digitsAfter, trailingSeparator: false);
            ApplyFormattedText(tb, formattedEmpty, 0);
            return true;
        }

        var newBefore = digitsBefore[..^1];
        var newDigits = FilterPlausiblePrefix(newBefore + digitsAfter);
        var formattedAfter = FormatTimeDigits(newDigits, trailingSeparator: false);
        var newCaret = DigitIndexToCaret(Math.Min(newBefore.Length, newDigits.Length), formattedAfter, skipTrailingColon: false);
        ApplyFormattedText(tb, formattedAfter, newCaret);
        return true;
    }

    private static bool HandleDelete(TextBox tb)
    {
        var text = tb.Text ?? string.Empty;
        var selStart = tb.SelectionStart;
        var selLen = tb.SelectionLength;

        if (selLen > 0)
        {
            var prefixDigits = ExtractDigits(text[..selStart], 4);
            var suffixDigits = ExtractDigits(text[(selStart + selLen)..], 4);
            var combined = FilterPlausiblePrefix(prefixDigits + suffixDigits);
            var formatted = FormatTimeDigits(combined, trailingSeparator: false);
            var caret = DigitIndexToCaret(Math.Min(prefixDigits.Length, combined.Length), formatted, skipTrailingColon: false);
            ApplyFormattedText(tb, formatted, caret);
            return true;
        }

        var digitsBefore = ExtractDigits(text[..selStart], 4);
        var digitsAfter = ExtractDigits(text[selStart..], 4);
        if (digitsAfter.Length == 0) return true;

        var newAfter = digitsAfter[1..];
        var newDigits = FilterPlausiblePrefix(digitsBefore + newAfter);
        var formattedAfter = FormatTimeDigits(newDigits, trailingSeparator: false);
        var newCaret = DigitIndexToCaret(Math.Min(digitsBefore.Length, newDigits.Length), formattedAfter, skipTrailingColon: false);
        ApplyFormattedText(tb, formattedAfter, newCaret);
        return true;
    }

    private static void ApplyFormattedText(TextBox tb, string text, int caretIndex)
    {
        tb.SetValue(IsUpdatingProperty, true);
        try
        {
            tb.Text = text;
            tb.CaretIndex = Math.Clamp(caretIndex, 0, text.Length);
        }
        finally
        {
            tb.SetValue(IsUpdatingProperty, false);
        }

        tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    private static int DigitIndexToCaret(int digitCount, string formatted, bool skipTrailingColon)
    {
        if (digitCount <= 0) return 0;

        var seen = 0;
        for (var i = 0; i < formatted.Length; i++)
        {
            if (char.IsDigit(formatted[i]))
            {
                seen++;
                if (seen == digitCount)
                {
                    var pos = i + 1;
                    if (skipTrailingColon && pos < formatted.Length && formatted[pos] == ':')
                    {
                        return pos + 1;
                    }
                    return pos;
                }
            }
        }

        return formatted.Length;
    }

    private static string ExtractDigits(string? text, int maxDigits)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        Span<char> buffer = stackalloc char[maxDigits];
        var count = 0;
        foreach (var ch in text)
        {
            if (char.IsDigit(ch))
            {
                buffer[count++] = ch;
                if (count == maxDigits) break;
            }
        }

        return new string(buffer[..count]);
    }

    private static string FilterPlausiblePrefix(string digits)
    {
        var accepted = string.Empty;
        foreach (var ch in digits)
        {
            if (accepted.Length >= 4) break;
            if (IsPlausibleTimePrefix(accepted + ch))
            {
                accepted += ch;
            }
            else
            {
                break;
            }
        }

        return accepted;
    }

    public static bool IsPlausibleTimePrefix(string digits)
    {
        if (digits.Length > 4) return false;
        foreach (var ch in digits)
        {
            if (!char.IsDigit(ch)) return false;
        }

        if (digits.Length >= 1 && digits[0] > '2') return false;
        if (digits.Length >= 2)
        {
            var hour = (digits[0] - '0') * 10 + (digits[1] - '0');
            if (hour > 23) return false;
        }

        if (digits.Length >= 3 && digits[2] > '5') return false;
        if (digits.Length >= 4)
        {
            var minute = (digits[2] - '0') * 10 + (digits[3] - '0');
            if (minute > 59) return false;
        }

        return true;
    }

    public static string FormatTimeDigits(string digits, bool trailingSeparator = false)
    {
        var clean = ExtractDigits(digits, 4);
        return clean.Length switch
        {
            0 => string.Empty,
            1 => clean,
            2 => trailingSeparator ? $"{clean}:" : clean,
            _ => $"{clean[..2]}:{clean[2..]}"
        };
    }

    public static string NormalizePastedTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var txt = raw.Trim();

        var match = ColonOrHTimeRegex().Match(txt);
        if (match.Success &&
            int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) &&
            int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) &&
            h is >= 0 and <= 23 &&
            m is >= 0 and <= 59)
        {
            return $"{h:D2}:{m:D2}";
        }

        var digits = ExtractDigits(txt, 4);
        var accepted = FilterPlausiblePrefix(digits);
        return FormatTimeDigits(accepted, trailingSeparator: false);
    }
}
