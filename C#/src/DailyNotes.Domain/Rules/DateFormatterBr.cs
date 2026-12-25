using System.Globalization;

namespace DailyNotes.Domain.Rules;

public static class DateFormatterBr
{
    private static readonly string[] DaysOfWeekBr =
    [
        "Domingo", "Segunda-feira", "Terça-feira", "Quarta-feira",
        "Quinta-feira", "Sexta-feira", "Sábado"
    ];

    private static readonly string[] MonthsBr =
    [
        string.Empty, "Janeiro", "Fevereiro", "Março", "Abril", "Maio", "Junho",
        "Julho", "Agosto", "Setembro", "Outubro", "Novembro", "Dezembro"
    ];

    public static string TodayIso() => DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string CurrentTimestamp() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static bool TryParseIsoDate(string? isoDate, out DateOnly date) =>
        DateOnly.TryParseExact(
            (isoDate ?? string.Empty).Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    public static bool TryParseBrDate(string? brDate, out DateOnly date) =>
        DateOnly.TryParseExact(
            (brDate ?? string.Empty).Trim(),
            "dd/MM/yyyy",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    public static string FormatDateBr(string? isoDate)
    {
        if (string.IsNullOrWhiteSpace(isoDate))
        {
            return string.Empty;
        }

        return TryParseIsoDate(isoDate, out var d)
            ? d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
            : isoDate.Trim();
    }

    public static string FormatDateLongBr(string? isoDate)
    {
        if (!TryParseIsoDate(isoDate, out var d))
        {
            return isoDate ?? string.Empty;
        }

        var dayName = DaysOfWeekBr[(int)d.DayOfWeek];
        var monthName = MonthsBr[d.Month];
        return $"{dayName}, {d.Day:00} de {monthName} de {d.Year}";
    }

    public static string FormatTimestampBr(string? timestamp)
    {
        if (string.IsNullOrWhiteSpace(timestamp))
        {
            return string.Empty;
        }

        var raw = timestamp.Trim();
        if (raw.Length >= 16 && raw[4] == '-' && raw[7] == '-')
        {
            return $"{FormatDateBr(raw[..10])} {raw.Substring(11, 5)}";
        }

        if (raw.Length == 10 && raw[4] == '-')
        {
            return FormatDateBr(raw);
        }

        return raw;
    }

    /// <summary>
    /// Extrai uma data válida do nome de um arquivo para importação no Diário.
    /// Suporta <c>DD MM AAAA</c>, <c>DD-MM-AAAA</c>, <c>DD_MM_AAAA</c>, <c>DD.MM.AAAA</c>
    /// e <c>AAAA-MM-DD</c> / <c>AAAA_MM_DD</c> / <c>AAAA.MM.DD</c>.
    /// </summary>
    public static string? ParseDateFromFilename(string? filename)
    {
        if (string.IsNullOrWhiteSpace(filename)) return null;

        var stem = Path.GetFileNameWithoutExtension(filename).Trim();
        if (string.IsNullOrEmpty(stem)) return null;

        // Padrão ISO: AAAA[-_. ]MM[-_. ]DD
        var isoMatch = System.Text.RegularExpressions.Regex.Match(
            stem, @"(?<!\d)(\d{4})[\s\-_\.](\d{1,2})[\s\-_\.](\d{1,2})(?!\d)");
        if (isoMatch.Success &&
            int.TryParse(isoMatch.Groups[1].Value, out var y1) &&
            int.TryParse(isoMatch.Groups[2].Value, out var m1) &&
            int.TryParse(isoMatch.Groups[3].Value, out var d1) &&
            y1 is >= 1900 and <= 2100 &&
            TryBuildDateIso(y1, m1, d1, out var iso1))
        {
            return iso1;
        }

        // Padrão BR: DD[ -_.]MM[ -_.]AAAA
        var brMatch = System.Text.RegularExpressions.Regex.Match(
            stem, @"(?<!\d)(\d{1,2})[\s\-_\.](\d{1,2})[\s\-_\.](\d{4})(?!\d)");
        if (brMatch.Success &&
            int.TryParse(brMatch.Groups[1].Value, out var d2) &&
            int.TryParse(brMatch.Groups[2].Value, out var m2) &&
            int.TryParse(brMatch.Groups[3].Value, out var y2) &&
            y2 is >= 1900 and <= 2100 &&
            TryBuildDateIso(y2, m2, d2, out var iso2))
        {
            return iso2;
        }

        return null;
    }

    private static bool TryBuildDateIso(int year, int month, int day, out string iso)
    {
        iso = string.Empty;
        try
        {
            var dt = new DateOnly(year, month, day);
            iso = dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
