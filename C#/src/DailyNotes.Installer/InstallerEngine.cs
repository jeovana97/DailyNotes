using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace DailyNotes.Installer;

public sealed record InstallOptions(
    string InstallDir,
    bool CreateDesktopShortcut,
    bool CreateStartMenuShortcut,
    bool LaunchAfterInstall,
    bool AutoStart);

public sealed record InstallProgressReport(int Percent, string Message);

public sealed record InstallOutcome(
    bool Success,
    string Message,
    string InstalledExePath,
    bool MigratedLegacyData,
    string? BackupCreatedPath);

/// <summary>
/// Motor de instalação, atualização e migração segura de dados do Anotações Inteligente.
/// Compatível com chamadas vindas tanto do atualizador legado em Python (--install-dir)
/// quanto das atualizações futuras da versão C#.
/// </summary>
public static class InstallerEngine
{
    public const string AppDisplayName = "Anotações Inteligente";
    public const string PublisherName = "Anotações Inteligente";
    public const string ExeFilename = "AnotacoesInteligente.exe";
    public const string LegacyPythonExeFilename = "DiarioAnotacoes.exe";
    public const string PayloadResourceName = "DailyNotes.Installer.app_payload.zip";
    public const string ProductionDataFolderName = "DiarioAnotacoes";

    public static string GetInstallerVersion()
    {
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        return ver is not null && ver.Major > 0
            ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}"
            : "2.0.0";
    }

    public static string GetDefaultInstallDir()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (string.IsNullOrWhiteSpace(programFiles)) programFiles = @"C:\Program Files";
        return Path.Combine(programFiles, "AnotacoesInteligente");
    }

    public static string GetProductionDataRoot()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, ProductionDataFolderName);
    }

    public static bool HasFlag(string[] args, string flagName) =>
        args.Any(a => string.Equals(a.Trim(), flagName, StringComparison.OrdinalIgnoreCase));

    public static string? ParseInstallDirArg(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (string.Equals(arg, "--install-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                var next = args[i + 1].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(next)) return Path.GetFullPath(next);
            }
            else if (arg.StartsWith("--install-dir=", StringComparison.OrdinalIgnoreCase))
            {
                var val = arg["--install-dir=".Length..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(val)) return Path.GetFullPath(val);
            }
        }
        return null;
    }

    public static string ResolveInitialInstallDir(string[] args)
    {
        var fromArg = ParseInstallDirArg(args);
        if (!string.IsNullOrWhiteSpace(fromArg)) return fromArg;

        var fromRegistry = TryFindExistingInstallDirInRegistry();
        if (!string.IsNullOrWhiteSpace(fromRegistry)) return fromRegistry;

        return GetDefaultInstallDir();
    }

    public static string? TryFindExistingInstallDirInRegistry()
    {
        if (!OperatingSystem.IsWindows()) return null;

        string[] regPaths =
        [
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AnotacoesInteligente",
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DiarioAnotacoes"
        ];
        RegistryKey[] hives = [Registry.LocalMachine, Registry.CurrentUser];

        foreach (var regPath in regPaths)
        {
            foreach (var hive in hives)
            {
                try
                {
                    using var key = hive.OpenSubKey(regPath);
                    var loc = key?.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc))
                    {
                        return Path.GetFullPath(loc);
                    }
                }
                catch
                {
                }
            }
        }

        return null;
    }

    public static bool IsRunningAsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool CanWriteToDirectory(string targetDir)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            var probe = Path.Combine(targetDir, $".ai_setup_probe_{Environment.ProcessId}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRelaunchElevated(string installDir, bool autoStart)
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        try
        {
            var sb = new StringBuilder();
            sb.Append($"--install-dir \"{installDir.TrimEnd('\\')}\"");
            if (autoStart) sb.Append(" --auto-install");

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = sb.ToString(),
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static Stream? OpenEmbeddedPayloadStream() =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);

    public static async Task<InstallOutcome> ExecuteInstallAsync(
        InstallOptions options,
        Stream payloadZipStream,
        string productionDataRoot,
        IProgress<InstallProgressReport>? progress = null,
        bool registerSystemIntegration = true,
        CancellationToken ct = default)
    {
        var installDir = Path.GetFullPath(options.InstallDir.Trim());
        var installedExePath = Path.Combine(installDir, ExeFilename);
        var migratedLegacyData = false;
        string? backupPath = null;

        try
        {
            progress?.Report(new InstallProgressReport(5, "Aguardando encerramento de instâncias anteriores..."));
            await WaitForRunningAppProcessesToExitAsync(TimeSpan.FromSeconds(10), ct);

            Directory.CreateDirectory(installDir);

            // 1. Migração preventiva e não destrutiva de dados da instalação anterior (Python) para %LOCALAPPDATA%\DiarioAnotacoes
            progress?.Report(new InstallProgressReport(15, "Verificando e protegendo seus dados locais..."));
            (migratedLegacyData, backupPath) = await MigrateLegacyDataIfNeededAsync(installDir, productionDataRoot, ct);

            // 2. Extração segura do pacote self-contained C# preservando eventuais pastas data/ e images/ existentes
            progress?.Report(new InstallProgressReport(25, "Instalando arquivos do Anotações Inteligente..."));
            await ExtractPayloadPreservingUserDataAsync(payloadZipStream, installDir, progress, ct);

            if (!File.Exists(installedExePath))
            {
                return new InstallOutcome(false, $"Arquivo principal não encontrado após extração: {installedExePath}", installedExePath, migratedLegacyData, backupPath);
            }

            // 3. Integração Windows: desinstalador seguro, registro e atalhos
            if (registerSystemIntegration && OperatingSystem.IsWindows())
            {
                progress?.Report(new InstallProgressReport(88, "Criando atalhos e atualizando registro do Windows..."));
                var iconPath = File.Exists(Path.Combine(installDir, "Assets", "icon.ico"))
                    ? Path.Combine(installDir, "Assets", "icon.ico")
                    : installedExePath;

                var uninstallBat = CreateSafeUninstallerScript(installDir);
                RegisterInWindowsUninstall(installDir, installedExePath, iconPath, uninstallBat);

                if (options.CreateDesktopShortcut)
                {
                    var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    CreateWindowsShortcut(
                        installedExePath,
                        Path.Combine(desktop, $"{AppDisplayName}.lnk"),
                        iconPath,
                        installDir,
                        $"{AppDisplayName} — Anotações, Tarefas e Calendário");

                    // Atualiza também eventual atalho legado "Diário de Anotações.lnk" se existir na Área de Trabalho
                    var legacyDesktopShortcut = Path.Combine(desktop, "Diário de Anotações.lnk");
                    if (File.Exists(legacyDesktopShortcut))
                    {
                        CreateWindowsShortcut(installedExePath, legacyDesktopShortcut, iconPath, installDir, AppDisplayName);
                    }
                }

                if (options.CreateStartMenuShortcut)
                {
                    var startPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                    var menuFolder = Path.Combine(startPrograms, AppDisplayName);
                    Directory.CreateDirectory(menuFolder);
                    CreateWindowsShortcut(
                        installedExePath,
                        Path.Combine(menuFolder, $"{AppDisplayName}.lnk"),
                        iconPath,
                        installDir,
                        $"{AppDisplayName} — Anotações, Tarefas e Calendário");
                }
            }

            progress?.Report(new InstallProgressReport(100, "Instalação concluída com sucesso!"));

            var msg = migratedLegacyData
                ? $"Anotações Inteligente v{GetInstallerVersion()} instalado com sucesso!\nSeus dados e imagens anteriores foram migrados com segurança para:\n{productionDataRoot}"
                : $"Anotações Inteligente v{GetInstallerVersion()} instalado com sucesso!\nSeus dados locais foram preservados em:\n{productionDataRoot}";

            return new InstallOutcome(true, msg, installedExePath, migratedLegacyData, backupPath);
        }
        catch (Exception ex)
        {
            return new InstallOutcome(false, $"Falha durante a instalação: {ex.Message}", installedExePath, migratedLegacyData, backupPath);
        }
    }

    /// <summary>
    /// Se a pasta de instalação contiver um banco legado (<c>data\diario.db</c>) mais recente
    /// (ou se o banco em <c>%LOCALAPPDATA%\DiarioAnotacoes</c> ainda não existir),
    /// realiza backup preventivo e copia o banco + imagens de forma não destrutiva.
    /// </summary>
    internal static async Task<(bool Migrated, string? BackupPath)> MigrateLegacyDataIfNeededAsync(
        string installDir,
        string productionDataRoot,
        CancellationToken ct)
    {
        var legacyDb = Path.Combine(installDir, "data", "diario.db");
        if (!File.Exists(legacyDb))
        {
            return (false, null);
        }

        var prodDataDir = Path.Combine(productionDataRoot, "data");
        var prodImagesDir = Path.Combine(productionDataRoot, "images");
        var prodLogsDir = Path.Combine(productionDataRoot, "logs");
        var prodDb = Path.Combine(prodDataDir, "diario.db");

        Directory.CreateDirectory(prodDataDir);
        Directory.CreateDirectory(prodImagesDir);
        Directory.CreateDirectory(prodLogsDir);

        // Só copia se ainda não houver banco em produção OU se o banco da pasta antiga for mais recente que o de produção
        var legacyInfo = new FileInfo(legacyDb);
        if (File.Exists(prodDb))
        {
            var prodInfo = new FileInfo(prodDb);
            if (prodInfo.LastWriteTimeUtc >= legacyInfo.LastWriteTimeUtc)
            {
                return (false, null);
            }
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var backupDir = Path.Combine(productionDataRoot, "backups", $"pre_upgrade_{stamp}");
        Directory.CreateDirectory(backupDir);

        if (File.Exists(prodDb))
        {
            File.Copy(prodDb, Path.Combine(backupDir, "diario_anterior_prod.db"), overwrite: true);
        }

        // Copia o banco legado com FileShare.ReadWrite de forma atômica (sem alterar a origem)
        var tmpDb = Path.Combine(prodDataDir, $"diario.db.tmp.{Environment.ProcessId}");
        try
        {
            await CopyFileSharedAsync(legacyDb, Path.Combine(backupDir, "diario_origem_legado.db"), ct);
            await CopyFileSharedAsync(legacyDb, tmpDb, ct);
            File.SetLastWriteTimeUtc(tmpDb, legacyInfo.LastWriteTimeUtc);
            File.Move(tmpDb, prodDb, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpDb))
            {
                try { File.Delete(tmpDb); } catch { }
            }
        }

        // Copia todas as imagens legadas preservando estrutura YYYY/MM sem sobrescrever imagens já existentes de mesmo tamanho
        var legacyImagesDir = Path.Combine(installDir, "images");
        if (Directory.Exists(legacyImagesDir))
        {
            foreach (var srcFile in Directory.EnumerateFiles(legacyImagesDir, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(legacyImagesDir, srcFile);
                var dstFile = Path.Combine(prodImagesDir, rel);
                var bkpImg = Path.Combine(backupDir, "images", rel);

                Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
                Directory.CreateDirectory(Path.GetDirectoryName(bkpImg)!);

                if (!File.Exists(bkpImg))
                {
                    File.Copy(srcFile, bkpImg, overwrite: true);
                }

                if (!File.Exists(dstFile) || new FileInfo(dstFile).Length != new FileInfo(srcFile).Length)
                {
                    File.Copy(srcFile, dstFile, overwrite: true);
                    File.SetLastWriteTimeUtc(dstFile, File.GetLastWriteTimeUtc(srcFile));
                }
            }
        }

        return (true, backupDir);
    }

    internal static async Task ExtractPayloadPreservingUserDataAsync(
        Stream payloadZipStream,
        string installDir,
        IProgress<InstallProgressReport>? progress,
        CancellationToken ct)
    {
        await Task.Run(() =>
        {
            using var archive = new ZipArchive(payloadZipStream, ZipArchiveMode.Read, leaveOpen: true);
            var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
            var total = Math.Max(1, entries.Count);
            var done = 0;

            var installFull = Path.GetFullPath(installDir);
            if (!installFull.EndsWith(Path.DirectorySeparatorChar))
            {
                installFull += Path.DirectorySeparatorChar;
            }

            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();

                var normalizedRel = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                // Proteção absoluta: jamais sobrescrever dados ou imagens do usuário
                if (normalizedRel.StartsWith("data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    normalizedRel.StartsWith("images" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    normalizedRel.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var destPath = Path.GetFullPath(Path.Combine(installFull, normalizedRel));
                if (!destPath.StartsWith(installFull, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                entry.ExtractToFile(destPath, overwrite: true);

                done++;
                if (done == total || done % 15 == 0)
                {
                    var pct = 25 + (int)(done * 60.0 / total);
                    progress?.Report(new InstallProgressReport(pct, $"Extraindo arquivos ({done}/{total})..."));
                }
            }
        }, ct);
    }

    public static void LaunchInstalledApplication(string installedExePath)
    {
        if (!File.Exists(installedExePath)) return;

        var psi = new ProcessStartInfo
        {
            FileName = installedExePath,
            WorkingDirectory = Path.GetDirectoryName(installedExePath) ?? string.Empty,
            UseShellExecute = true
        };
        Process.Start(psi);
    }

    private static async Task WaitForRunningAppProcessesToExitAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        string[] targetNames = ["DiarioAnotacoes", "AnotacoesInteligente", "DailyNotes.Desktop"];

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var anyAlive = false;
            foreach (var name in targetNames)
            {
                try
                {
                    var procs = Process.GetProcessesByName(name);
                    if (procs.Length > 0)
                    {
                        anyAlive = true;
                        foreach (var p in procs)
                        {
                            try { p.CloseMainWindow(); } catch { }
                            p.Dispose();
                        }
                    }
                }
                catch
                {
                }
            }

            if (!anyAlive) return;
            await Task.Delay(350, ct);
        }
    }

    private static async Task CopyFileSharedAsync(string sourcePath, string destPath, CancellationToken ct)
    {
        await using var inFs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        await using var outFs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
        await inFs.CopyToAsync(outFs, ct);
    }

    private static string CreateSafeUninstallerScript(string installDir)
    {
        var batPath = Path.Combine(installDir, "Desinstalar.bat");
        var content = $"""
            @echo off
            chcp 65001 >nul
            echo ============================================================
            echo   Desinstalador — {AppDisplayName}
            echo   Seus dados em %%LOCALAPPDATA%%\{ProductionDataFolderName} serao PRESERVADOS.
            echo ============================================================
            taskkill /F /IM {ExeFilename} >nul 2>&1
            del /F /Q "%USERPROFILE%\Desktop\{AppDisplayName}.lnk" >nul 2>&1
            rmdir /S /Q "%APPDATA%\Microsoft\Windows\Start Menu\Programs\{AppDisplayName}" >nul 2>&1
            reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\AnotacoesInteligente" /f >nul 2>&1
            reg delete "HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\AnotacoesInteligente" /f >nul 2>&1
            echo Desinstalacao dos atalhos concluida. Voce pode remover a pasta "{installDir}" manualmente.
            pause
            """;
        File.WriteAllText(batPath, content, new UTF8Encoding(false));
        return batPath;
    }

    private static void RegisterInWindowsUninstall(string installDir, string exePath, string iconPath, string uninstallerBat)
    {
        var version = GetInstallerVersion();
        string[] regKeys =
        [
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AnotacoesInteligente"
        ];
        RegistryKey[] hives = [Registry.LocalMachine, Registry.CurrentUser];

        foreach (var regPath in regKeys)
        {
            foreach (var hive in hives)
            {
                try
                {
                    using var key = hive.CreateSubKey(regPath);
                    key.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
                    key.SetValue("DisplayVersion", version, RegistryValueKind.String);
                    key.SetValue("Publisher", PublisherName, RegistryValueKind.String);
                    key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                    key.SetValue("DisplayIcon", iconPath, RegistryValueKind.String);
                    key.SetValue("UninstallString", $"\"{uninstallerBat}\"", RegistryValueKind.String);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
                catch
                {
                }
            }
        }
    }

    private static void CreateWindowsShortcut(string targetExe, string shortcutPath, string iconPath, string workingDir, string description)
    {
        try
        {
            var escTarget = targetExe.Replace("'", "''");
            var escShortcut = shortcutPath.Replace("'", "''");
            var escIcon = iconPath.Replace("'", "''");
            var escWork = workingDir.Replace("'", "''");
            var escDesc = description.Replace("'", "''");

            var script = $"$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{escShortcut}'); $s.TargetPath = '{escTarget}'; $s.WorkingDirectory = '{escWork}'; $s.IconLocation = '{escIcon},0'; $s.Description = '{escDesc}'; $s.Save()";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            proc?.WaitForExit(8000);
        }
        catch
        {
        }
    }
}
