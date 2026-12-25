using System.Windows.Media;
using DailyNotes.Application.Abstractions;

namespace DailyNotes.Desktop.Services;

/// <summary>
/// Enumera sob demanda as famílias de fontes instaladas no Windows, filtrando fontes verticais (<c>@</c>)
/// e priorizando no topo as 14 fontes padrão do sistema (paridade com <c>theme_manager.py</c>).
/// </summary>
public sealed class WindowsSystemFontsProvider : ISystemFontsProvider
{
    private static readonly string[] PriorityFonts =
    [
        "Segoe UI", "Arial", "Calibri", "Verdana", "Tahoma", "Trebuchet MS",
        "Consolas", "Courier New", "Georgia", "Times New Roman", "Cambria",
        "Candara", "Franklin Gothic Medium", "Lucida Sans Unicode"
    ];

    private readonly Lazy<IReadOnlyList<string>> _cachedFonts;

    public WindowsSystemFontsProvider()
    {
        _cachedFonts = new Lazy<IReadOnlyList<string>>(LoadInstalledFonts);
    }

    public IReadOnlyList<string> GetInstalledFontFamilies() => _cachedFonts.Value;

    private static IReadOnlyList<string> LoadInstalledFonts()
    {
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var family in Fonts.SystemFontFamilies)
            {
                var name = family.Source?.Trim();
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith('@'))
                {
                    continue;
                }

                installed.Add(name);
            }
        }
        catch
        {
            // Fallback seguro caso o subsistema de fontes falhe em ambiente headless de testes
            return PriorityFonts;
        }

        if (installed.Count == 0)
        {
            return PriorityFonts;
        }

        var ordered = new List<string>(installed.Count);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var priority in PriorityFonts)
        {
            if (installed.Contains(priority) && added.Add(priority))
            {
                ordered.Add(priority);
            }
        }

        foreach (var font in installed.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (added.Add(font))
            {
                ordered.Add(font);
            }
        }

        return ordered;
    }
}
