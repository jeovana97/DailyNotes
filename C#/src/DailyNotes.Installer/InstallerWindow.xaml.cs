using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace DailyNotes.Installer;

public partial class InstallerWindow : Window
{
    private readonly bool _autoInstall;
    private bool _isBusy;
    private bool _completed;
    private string? _installedExePath;

    public InstallerWindow(string initialInstallDir, bool autoInstall)
    {
        InitializeComponent();
        _autoInstall = autoInstall;
        TxtSubtitle.Text = $"Assistente de Instalação e Atualização • v{InstallerEngine.GetInstallerVersion()} (.NET 10 / WPF)";
        TxtInstallDir.Text = initialInstallDir;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_autoInstall)
        {
            await StartInstallAsync();
        }
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Selecione a pasta de instalação do Anotações Inteligente",
            InitialDirectory = Directory.Exists(TxtInstallDir.Text) ? TxtInstallDir.Text : InstallerEngine.GetDefaultInstallDir()
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            TxtInstallDir.Text = dlg.FolderName;
        }
    }

    private async void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_completed)
        {
            if (ChkLaunch.IsChecked == true && !string.IsNullOrWhiteSpace(_installedExePath))
            {
                InstallerEngine.LaunchInstalledApplication(_installedExePath);
            }
            Close();
            return;
        }

        await StartInstallAsync();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        Close();
    }

    private async Task StartInstallAsync()
    {
        if (_isBusy) return;

        var targetDir = (TxtInstallDir.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            MessageBox.Show(this, "Informe uma pasta de instalação válida.", InstallerEngine.AppDisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Solicita elevação UAC automaticamente caso a pasta (ex.: C:\Program Files\...) exija Administrador
        if (!InstallerEngine.CanWriteToDirectory(targetDir))
        {
            if (!InstallerEngine.IsRunningAsAdministrator())
            {
                if (InstallerEngine.TryRelaunchElevated(targetDir, autoStart: true))
                {
                    Application.Current.Shutdown();
                    return;
                }

                MessageBox.Show(
                    this,
                    "A pasta escolhida exige permissão de Administrador.\nAceite o pedido de permissão do Windows ou escolha uma pasta do usuário (ex.: C:\\Users\\...\\AnotacoesInteligente).",
                    InstallerEngine.AppDisplayName,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
        }

        await using var payloadStream = InstallerEngine.OpenEmbeddedPayloadStream();
        if (payloadStream is null)
        {
            MessageBox.Show(
                this,
                "Pacote de instalação interno não encontrado neste executável.\nGere o instalador usando scripts\\publish-release.ps1.",
                InstallerEngine.AppDisplayName,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _isBusy = true;
        SetControlsEnabled(false);

        var progress = new Progress<InstallProgressReport>(rep =>
        {
            ProgressInstall.Value = rep.Percent;
            TxtStatus.Text = rep.Message;
        });

        var options = new InstallOptions(
            InstallDir: targetDir,
            CreateDesktopShortcut: ChkDesktop.IsChecked == true,
            CreateStartMenuShortcut: ChkStartMenu.IsChecked == true,
            LaunchAfterInstall: ChkLaunch.IsChecked == true,
            AutoStart: _autoInstall);

        var outcome = await InstallerEngine.ExecuteInstallAsync(
            options,
            payloadStream,
            InstallerEngine.GetProductionDataRoot(),
            progress);

        _isBusy = false;

        if (outcome.Success)
        {
            _completed = true;
            _installedExePath = outcome.InstalledExePath;
            ProgressInstall.Value = 100;
            TxtStatus.Text = "✅ " + outcome.Message;
            BtnInstall.Content = "✅ Concluir";
            BtnInstall.IsEnabled = true;
            BtnCancel.Visibility = Visibility.Collapsed;

            if (_autoInstall && options.LaunchAfterInstall)
            {
                InstallerEngine.LaunchInstalledApplication(outcome.InstalledExePath);
                Close();
            }
        }
        else
        {
            SetControlsEnabled(true);
            TxtStatus.Text = "❌ " + outcome.Message;
            MessageBox.Show(this, outcome.Message, InstallerEngine.AppDisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetControlsEnabled(bool enabled)
    {
        TxtInstallDir.IsEnabled = enabled;
        BtnBrowse.IsEnabled = enabled;
        ChkDesktop.IsEnabled = enabled;
        ChkStartMenu.IsEnabled = enabled;
        BtnInstall.IsEnabled = enabled;
        BtnCancel.IsEnabled = enabled;
    }
}
