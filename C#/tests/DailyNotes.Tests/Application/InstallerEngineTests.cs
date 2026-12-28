using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using DailyNotes.Installer;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.Application;

[Collection(WpfTestCollection.Name)]
public sealed class InstallerEngineTests : IDisposable
{
    private readonly string _tempRoot;

    public InstallerEngineTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "DailyNotesInstallerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void ParseInstallDirArg_DeveAceitarFormatoPassadoPeloAtualizadorPythonECSharp()
    {
        var dirA = Path.Combine(_tempRoot, "Program Files", "DailyNotes");
        InstallerEngine.ParseInstallDirArg(["--install-dir", dirA]).Should().Be(Path.GetFullPath(dirA));
        InstallerEngine.ParseInstallDirArg([$"--install-dir={dirA}"]).Should().Be(Path.GetFullPath(dirA));
        InstallerEngine.ParseInstallDirArg(["--auto-install"]).Should().BeNull();
        InstallerEngine.HasFlag(["--install-dir", dirA, "--auto-install"], "--auto-install").Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteInstallAsync_DeveMigrarDadosLegadosComBackup_ExtrairBinarios_EPreservarPastasDeDados()
    {
        var installDir = Path.Combine(_tempRoot, "InstallDir");
        var prodDataRoot = Path.Combine(_tempRoot, "LocalAppData_DiarioAnotacoes");

        // Simula instalação Python existente com data\diario.db e images\2026\12\foto.png
        Directory.CreateDirectory(Path.Combine(installDir, "data"));
        Directory.CreateDirectory(Path.Combine(installDir, "images", "2026", "12"));
        var legacyDb = Path.Combine(installDir, "data", "diario.db");
        var legacyImg = Path.Combine(installDir, "images", "2026", "12", "foto.png");
        await File.WriteAllTextAsync(legacyDb, "CONTEUDO_LEGADO_DB", Encoding.UTF8);
        await File.WriteAllTextAsync(legacyImg, "CONTEUDO_IMG", Encoding.UTF8);

        // Cria um ZIP de payload simulando a nova versão C# (e até tenta incluir um falso data/diario.db para provar bloqueio!)
        using var zipStream = new MemoryStream();
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(archive, "AnotacoesInteligente.exe", "BINARIO_V2");
            AddEntry(archive, "VERSION", "2.0.0");
            AddEntry(archive, "Assets/icon.ico", "ICON");
            AddEntry(archive, "data/diario.db", "NAO_DEVE_SOBRESCREVER");
        }
        zipStream.Position = 0;

        var options = new InstallOptions(
            InstallDir: installDir,
            CreateDesktopShortcut: false,
            CreateStartMenuShortcut: false,
            LaunchAfterInstall: false,
            AutoStart: false);

        var outcome = await InstallerEngine.ExecuteInstallAsync(
            options,
            zipStream,
            prodDataRoot,
            progress: null,
            registerSystemIntegration: false);

        outcome.Success.Should().BeTrue(outcome.Message);
        outcome.MigratedLegacyData.Should().BeTrue();
        outcome.BackupCreatedPath.Should().NotBeNullOrWhiteSpace();
        Directory.Exists(outcome.BackupCreatedPath!).Should().BeTrue();

        // Novo executável extraído
        File.ReadAllText(Path.Combine(installDir, "AnotacoesInteligente.exe")).Should().Be("BINARIO_V2");
        File.ReadAllText(Path.Combine(installDir, "VERSION")).Should().Be("2.0.0");

        // Banco legado na pasta de instalação NÃO foi sobrescrito nem apagado
        File.ReadAllText(legacyDb).Should().Be("CONTEUDO_LEGADO_DB");

        // Banco e imagem migrados para a pasta independente de produção
        File.ReadAllText(Path.Combine(prodDataRoot, "data", "diario.db")).Should().Be("CONTEUDO_LEGADO_DB");
        File.ReadAllText(Path.Combine(prodDataRoot, "images", "2026", "12", "foto.png")).Should().Be("CONTEUDO_IMG");

        // Segunda instalação com banco de produção mais recente NÃO sobrescreve produção com banco antigo
        var prodDb = Path.Combine(prodDataRoot, "data", "diario.db");
        await File.WriteAllTextAsync(prodDb, "DADOS_NOVOS_V2", Encoding.UTF8);
        File.SetLastWriteTimeUtc(prodDb, DateTime.UtcNow.AddMinutes(5));

        zipStream.Position = 0;
        var outcome2 = await InstallerEngine.ExecuteInstallAsync(
            options,
            zipStream,
            prodDataRoot,
            progress: null,
            registerSystemIntegration: false);

        outcome2.Success.Should().BeTrue();
        outcome2.MigratedLegacyData.Should().BeFalse();
        File.ReadAllText(prodDb).Should().Be("DADOS_NOVOS_V2");
    }

    [Fact]
    public void InstallerWindow_DeveExibirStatusEBarraDeProgressoSemRecorteEmTextoCurtoELongo()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                WpfTestBootstrap.EnsureInitialized();

                var win = new InstallerWindow(@"C:\Program Files\DailyNotes", autoInstall: false);
                win.SizeToContent.Should().Be(SizeToContent.Height);

                var rootContent = (FrameworkElement)win.Content;
                var txtStatus = (TextBlock)win.FindName("TxtStatus");
                var progress = (ProgressBar)win.FindName("ProgressInstall");

                // 1. Estado inicial
                rootContent.Measure(new Size(584, double.PositiveInfinity));
                rootContent.Arrange(new Rect(0, 0, 584, rootContent.DesiredSize.Height));
                rootContent.UpdateLayout();

                txtStatus.ActualHeight.Should().BeGreaterThan(14);
                progress.ActualHeight.Should().Be(10);

                var statusBottom = txtStatus.TranslatePoint(new Point(0, txtStatus.ActualHeight), rootContent).Y;
                var progressBottom = progress.TranslatePoint(new Point(0, progress.ActualHeight), rootContent).Y;
                statusBottom.Should().BeLessThanOrEqualTo(rootContent.ActualHeight);
                progressBottom.Should().BeLessThanOrEqualTo(rootContent.ActualHeight);

                // 2. Estado concluído com mensagem longa multi-linha
                txtStatus.Text = "✅ Anotações Inteligente v2.0.0 instalado com sucesso!\nSeus dados e imagens anteriores foram migrados com segurança para:\nC:\\Users\\Usuario\\AppData\\Local\\DiarioAnotacoes";
                progress.Value = 100;

                rootContent.Measure(new Size(584, double.PositiveInfinity));
                rootContent.Arrange(new Rect(0, 0, 584, rootContent.DesiredSize.Height));
                rootContent.UpdateLayout();

                var longProgressBottom = progress.TranslatePoint(new Point(0, progress.ActualHeight), rootContent).Y;
                longProgressBottom.Should().BeLessThanOrEqualTo(rootContent.ActualHeight);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        threadEx.Should().BeNull();
    }

    private static void AddEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }
}
