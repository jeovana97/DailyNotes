using System.Windows;
using DailyNotes.Desktop.Converters;
using DailyNotes.Desktop.Themes;
using DailyNotes.Domain.Entities;
using Xunit;

namespace DailyNotes.Tests;

/// <summary>
/// Coleção xUnit não-paralela para todos os testes que interagem com <see cref="Application.Current"/>
/// e controles WPF, evitando condições de corrida em <c>Application.Current.Resources.MergedDictionaries</c>
/// no .NET 10 WPF.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WpfTestCollection
{
    public const string Name = "WPF STA";
}

public static class WpfTestBootstrap
{
    private static readonly object InitLock = new();
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        lock (InitLock)
        {
            if (System.Windows.Application.Current is null)
            {
                try
                {
                    _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }
                catch (InvalidOperationException)
                {
                }
            }

            var app = System.Windows.Application.Current!;
            if (!_initialized && !app.Resources.Contains("BoolToVis"))
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/AnotacoesInteligente;component/Themes/AppStyles.xaml", UriKind.Absolute)
                });
                app.Resources["BoolToVis"] = new BoolToVisibilityConverter();
                app.Resources["InvBoolToVis"] = new BoolToVisibilityConverter { Invert = true };
                app.Resources["InvBool"] = new InverseBoolConverter();
                app.Resources["StrToVis"] = new StringNotEmptyToVisibilityConverter();
                app.Resources["StringNotEmptyToVis"] = new StringNotEmptyToVisibilityConverter();
                app.Resources["ActiveTag"] = new ActiveSectionTagConverter();
                app.Resources["HexToBrush"] = new HexToBrushConverter();
                app.Resources["StyleToWeight"] = new FontWeightFromStyleConverter();

                new ThemeManager().ApplySettings(AppSettings.CreateDefault());
            }

            _initialized = true;
        }
    }
}
