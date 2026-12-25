using System.Diagnostics;
using System.IO;
using System.Windows;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using Microsoft.Win32;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class UpdateCheckDialog : Window
{
    private readonly IUpdateService _updateService;
    private readonly IDialogService _dialogService;
    private UpdateCheckResultDto? _result;

    public UpdateCheckDialog(IUpdateService updateService, IDialogService dialogService)
    {
        InitializeComponent();
        _updateService = updateService;
        _dialogService = dialogService;
        TxtCurrentVer.Text = $"Versão instalada: v{_updateService.CurrentVersion}";
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _result = await _updateService.CheckForUpdatesAsync();
        ProgressBar.IsIndeterminate = false;
        ProgressBar.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(_result.ErrorMessage))
        {
            TxtStatus.Text = "⚠️ Não foi possível consultar atualizações agora.";
            TxtNotes.Text = _result.ErrorMessage + "\n\nVocê pode verificar manualmente em:\n" + _result.HtmlUrl;
            return;
        }

        if (_result.HasUpdate)
        {
            TxtStatus.Text = $"🎉 Nova versão disponível: v{_result.LatestVersion} ({_result.ReleaseName})";
            TxtNotes.Text = string.IsNullOrWhiteSpace(_result.ReleaseNotes)
                ? "Nova versão disponível no GitHub Releases. Seus dados SQLite e backups locais são preservados."
                : _result.ReleaseNotes;

            if (!string.IsNullOrWhiteSpace(_result.DownloadUrl))
            {
                var isExe = (_result.AssetName ?? string.Empty).EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                BtnDownload.Content = isExe
                    ? (string.IsNullOrWhiteSpace(_result.AssetSizeDisplay)
                        ? "🚀 Atualizar Agora"
                        : $"🚀 Atualizar Agora ({_result.AssetSizeDisplay})")
                    : (string.IsNullOrWhiteSpace(_result.AssetSizeDisplay)
                        ? "⬇️ Baixar Pacote"
                        : $"⬇️ Baixar ({_result.AssetSizeDisplay})");
                BtnDownload.Visibility = Visibility.Visible;
            }
        }
        else
        {
            TxtStatus.Text = $"✅ Você já está usando a versão mais recente (v{_result.CurrentVersion})!";
            TxtNotes.Text = string.IsNullOrWhiteSpace(_result.ReleaseNotes)
                ? $"Última release publicada no GitHub: v{_result.LatestVersion}.\nNenhuma atualização pendente."
                : $"Última release publicada (v{_result.LatestVersion}):\n\n{_result.ReleaseNotes}";
        }
    }

    private void BtnOpenReleases_Click(object sender, RoutedEventArgs e)
    {
        _dialogService.OpenUrlInBrowser(_result?.HtmlUrl ?? _updateService.ReleasesPageUrl);
    }

    private async void BtnDownload_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_result?.DownloadUrl)) return;

        var assetName = _result.AssetName ?? $"AnotacoesInteligente_Setup_v{_result.LatestVersion}.exe";
        var isExeInstaller = assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

        string destPath;
        if (isExeInstaller)
        {
            var updatesDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DiarioAnotacoes",
                "updates");
            Directory.CreateDirectory(updatesDir);
            destPath = Path.Combine(updatesDir, assetName);
        }
        else
        {
            var saveDlg = new SaveFileDialog
            {
                Title = "Salvar Pacote de Atualização",
                Filter = "Pacote ZIP (*.zip)|*.zip|Todos os arquivos (*.*)|*.*",
                FileName = assetName
            };
            if (saveDlg.ShowDialog(this) != true) return;
            destPath = saveDlg.FileName;
        }

        BtnDownload.IsEnabled = false;
        ProgressBar.Visibility = Visibility.Visible;
        ProgressBar.Value = 0;
        TxtStatus.Text = isExeInstaller ? "⬇️ Baixando instalador da atualização..." : "⬇️ Baixando pacote...";

        var progress = new Progress<double>(pct =>
        {
            ProgressBar.Value = pct;
            TxtStatus.Text = $"⬇️ Baixando atualização... {pct:F0}%";
        });

        var res = await _updateService.DownloadInstallerAsync(_result.DownloadUrl, destPath, progress);
        BtnDownload.IsEnabled = true;

        if (!res.Success)
        {
            TxtStatus.Text = $"❌ {res.Message}";
            return;
        }

        if (isExeInstaller)
        {
            try
            {
                TxtStatus.Text = "✅ Download concluído! Iniciando o instalador da nova versão...";
                var currentInstallDir = AppContext.BaseDirectory.TrimEnd('\\');
                Process.Start(new ProcessStartInfo
                {
                    FileName = destPath,
                    Arguments = $"--install-dir \"{currentInstallDir}\"",
                    UseShellExecute = true
                });

                System.Windows.Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                TxtStatus.Text = $"⚠️ Instalador baixado, mas não foi possível iniciar automaticamente: {ex.Message}";
                _dialogService.OpenFolderInExplorer(Path.GetDirectoryName(destPath)!);
            }
        }
        else
        {
            TxtStatus.Text = $"✅ Download concluído em: {Path.GetFileName(destPath)}";
            _dialogService.OpenFolderInExplorer(Path.GetDirectoryName(destPath)!);
        }
    }
}
