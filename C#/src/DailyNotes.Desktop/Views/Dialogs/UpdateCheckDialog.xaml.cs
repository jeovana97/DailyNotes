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
                BtnDownload.Content = string.IsNullOrWhiteSpace(_result.AssetSizeDisplay)
                    ? "⬇️ Baixar Instalador"
                    : $"⬇️ Baixar ({_result.AssetSizeDisplay})";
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

        var saveDlg = new SaveFileDialog
        {
            Title = "Salvar Instalador",
            Filter = "Executável (*.exe)|*.exe",
            FileName = _result.AssetName ?? $"AnotacoesInteligente_v{_result.LatestVersion}_Setup.exe"
        };

        if (saveDlg.ShowDialog(this) != true) return;

        BtnDownload.IsEnabled = false;
        ProgressBar.Visibility = Visibility.Visible;
        ProgressBar.Value = 0;
        TxtStatus.Text = "⬇️ Baixando instalador...";

        var progress = new Progress<double>(pct =>
        {
            ProgressBar.Value = pct;
            TxtStatus.Text = $"⬇️ Baixando instalador... {pct:F0}%";
        });

        var res = await _updateService.DownloadInstallerAsync(_result.DownloadUrl, saveDlg.FileName, progress);
        BtnDownload.IsEnabled = true;

        if (res.Success)
        {
            TxtStatus.Text = $"✅ Download concluído em: {Path.GetFileName(saveDlg.FileName)}";
            _dialogService.OpenFolderInExplorer(Path.GetDirectoryName(saveDlg.FileName)!);
        }
        else
        {
            TxtStatus.Text = $"❌ {res.Message}";
        }
    }
}
