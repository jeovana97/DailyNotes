using System.Text.RegularExpressions;

namespace DailyNotes.Domain.Rules;

/// <summary>
/// Validação, normalização e formatação de CPF com paridade estrita ao Python (<c>utils/validators.py</c>).
/// </summary>
public static partial class CpfValidator
{
    public const string LegacyNoCpfRecoveryKey = "11111111111";

    [GeneratedRegex(@"^[\d.\-\s]+$")]
    private static partial Regex AllowedCharsRegex();

    public static string NormalizeDigits(string? rawCpf)
    {
        if (string.IsNullOrWhiteSpace(rawCpf))
        {
            return string.Empty;
        }

        Span<char> buffer = stackalloc char[rawCpf.Length];
        var len = 0;
        foreach (var ch in rawCpf)
        {
            if (ch is >= '0' and <= '9')
            {
                buffer[len++] = ch;
            }
        }

        return new string(buffer[..len]);
    }

    public static (bool IsValid, string ErrorMessage) Validate(string? rawCpf)
    {
        var raw = (rawCpf ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return (false, "O CPF é obrigatório.");
        }

        if (!AllowedCharsRegex().IsMatch(raw))
        {
            return (false, "CPF inválido. Informe apenas os 11 dígitos (formato 000.000.000-00).");
        }

        var digits = NormalizeDigits(raw);
        if (digits.Length != 11)
        {
            return (false, "CPF inválido. O CPF deve conter exatamente 11 dígitos.");
        }

        var allSame = true;
        for (var i = 1; i < 11; i++)
        {
            if (digits[i] != digits[0])
            {
                allSame = false;
                break;
            }
        }

        if (allSame)
        {
            return (false, "CPF inválido. Verifique os dígitos informados.");
        }

        // Cálculo do 1º dígito verificador (pesos 10..2)
        var sum1 = 0;
        for (var i = 0; i < 9; i++)
        {
            sum1 += (digits[i] - '0') * (10 - i);
        }

        var dv1 = (sum1 * 10) % 11;
        if (dv1 == 10) dv1 = 0;

        if (dv1 != digits[9] - '0')
        {
            return (false, "CPF inválido. Verifique os dígitos informados.");
        }

        // Cálculo do 2º dígito verificador (pesos 11..2)
        var sum2 = 0;
        for (var i = 0; i < 10; i++)
        {
            sum2 += (digits[i] - '0') * (11 - i);
        }

        var dv2 = (sum2 * 10) % 11;
        if (dv2 == 10) dv2 = 0;

        if (dv2 != digits[10] - '0')
        {
            return (false, "CPF inválido. Verifique os dígitos informados.");
        }

        return (true, string.Empty);
    }

    public static string Format(string? rawCpf)
    {
        var digits = NormalizeDigits(rawCpf);
        if (digits.Length != 11)
        {
            return (rawCpf ?? string.Empty).Trim();
        }

        return $"{digits[..3]}.{digits[3..6]}.{digits[6..9]}-{digits[9..]}";
    }

    public static string MaskDisplay(string? cpfLast2)
    {
        var last2 = (cpfLast2 ?? string.Empty).Trim();
        return last2.Length == 2 ? $"•••.•••.•••-{last2}" : string.Empty;
    }
}
