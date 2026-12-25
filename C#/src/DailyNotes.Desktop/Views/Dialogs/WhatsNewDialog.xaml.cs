using System.IO;
using System.Text;
using System.Windows;
using DailyNotes.Application.Abstractions;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class WhatsNewDialog : Window
{
    public WhatsNewDialog(IAppPaths paths)
    {
        InitializeComponent();
        TxtHeader.Text = $"✨ Novidades — {paths.AppName} v{paths.AppVersion}";
        TxtChangelog.Text = LoadChangelogContent();
    }

    private static string LoadChangelogContent()
    {
        // Procura CHANGELOG.md na pasta do executável e subindo até a raiz da solução C#
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 7 && dir is not null; depth++)
        {
            var candidate = Path.Combine(dir.FullName, "CHANGELOG.md");
            if (File.Exists(candidate))
            {
                try
                {
                    return File.ReadAllText(candidate, Encoding.UTF8);
                }
                catch
                {
                    break;
                }
            }
            dir = dir.Parent;
        }

        return "Anotações Inteligente v2.0.0 (.NET 10 LTS / WPF)\n\n" +
               "• Primeira versão oficial de produção em C# / .NET 10 LTS + WPF + MVVM + SQLite WAL + Dapper.\n" +
               "• 100% de preservação dos dados, segurança Argon2id/DPAPI, formatação rica e imagens.\n" +
               "• Desempenho otimizado com CTEs, FTS5 Trigram, listas virtualizadas e operações assíncronas.";
    }
}
