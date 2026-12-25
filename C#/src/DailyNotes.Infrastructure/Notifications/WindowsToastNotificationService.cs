using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using DailyNotes.Application.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace DailyNotes.Infrastructure.Notifications;

/// <summary>
/// Serviço de notificações Toast nativas do Windows + registro de AUMID e protocolo URL
/// + canal Named Pipe IPC para encaminhar cliques de notificação à instância ativa.
/// Em modo Dev usa AUMID/protocolo/pipe isolados para nunca sobrescrever o aplicativo Python original.
/// </summary>
public sealed class WindowsToastNotificationService : IWindowsNotificationService
{
    private readonly IAppPaths _paths;
    private readonly ILogger<WindowsToastNotificationService> _logger;
    private volatile bool _registered;

    public string AppUserModelId => _paths.IsDevMode
        ? "AnotacoesInteligente.Desktop.Dev"
        : "AnotacoesInteligente.Desktop";

    public string ProtocolScheme => _paths.IsDevMode
        ? "dailynotes-dev"
        : "dailynotes";

    public string PipeName => _paths.IsDevMode
        ? "DailyNotes_CSharp_Dev_ToastPipe"
        : "DailyNotes_ToastPipe";

    public WindowsToastNotificationService(IAppPaths paths, ILogger<WindowsToastNotificationService> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string appId);

    public void EnsureRegistered()
    {
        if (_registered || !OperatingSystem.IsWindows()) return;
        _registered = true;

        try
        {
            _ = SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Não foi possível associar AUMID ao processo atual.");
        }

        var iconPath = ResolveIconPath();
        var displayName = _paths.IsDevMode
            ? $"{_paths.AppName} (Testes)"
            : _paths.AppName;

        try
        {
            using var aumidKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppUserModelId}");
            aumidKey.SetValue("DisplayName", displayName, RegistryValueKind.String);
            aumidKey.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
            if (!string.IsNullOrEmpty(iconPath))
            {
                aumidKey.SetValue("IconUri", iconPath, RegistryValueKind.String);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Não foi possível registrar AppUserModelId no HKCU.");
        }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                var baseKeyPath = $@"Software\Classes\{ProtocolScheme}";
                using var schemeKey = Registry.CurrentUser.CreateSubKey(baseKeyPath);
                schemeKey.SetValue(string.Empty, $"URL:{displayName} Protocol", RegistryValueKind.String);
                schemeKey.SetValue("URL Protocol", string.Empty, RegistryValueKind.String);

                if (!string.IsNullOrEmpty(iconPath))
                {
                    using var iconKey = Registry.CurrentUser.CreateSubKey($@"{baseKeyPath}\DefaultIcon");
                    iconKey.SetValue(string.Empty, $"\"{iconPath}\",0", RegistryValueKind.String);
                }

                using var cmdKey = Registry.CurrentUser.CreateSubKey($@"{baseKeyPath}\shell\open\command");
                cmdKey.SetValue(string.Empty, $"\"{exePath}\" \"%1\"", RegistryValueKind.String);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Não foi possível registrar protocolo {Scheme}:// no HKCU.", ProtocolScheme);
        }
    }

    public async Task<bool> SendTaskNotificationAsync(
        string title,
        string message,
        long? taskId = null,
        bool playSound = true,
        CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return false;

        EnsureRegistered();

        var xml = BuildToastXml(title, message, taskId, playSound, ResolveIconPath());
        var xmlB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml));
        var aumidEsc = AppUserModelId.Replace("'", "''", StringComparison.Ordinal);

        // Executa Windows.UI.Notifications.ToastNotificationManager assincronamente sem janela visível
        var psScript = $"""
            $ErrorActionPreference = 'Stop'
            [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
            [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
            $xmlText = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('{xmlB64}'))
            $xmlDoc = New-Object Windows.Data.Xml.Dom.XmlDocument
            $xmlDoc.LoadXml($xmlText)
            $toast = New-Object Windows.UI.Notifications.ToastNotification $xmlDoc
            $notifier = [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{aumidEsc}')
            $notifier.Show($toast)
            """;

        var encodedCmd = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encodedCmd}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                }
            };

            if (!proc.Start()) return false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            await proc.WaitForExitAsync(timeoutCts.Token);

            if (proc.ExitCode != 0)
            {
                var err = await proc.StandardError.ReadToEndAsync(CancellationToken.None);
                _logger.LogDebug("Toast Windows retornou código {Code}: {Err}", proc.ExitCode, err);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Não foi possível exibir notificação Toast do Windows.");
            return false;
        }
    }

    public string BuildToastXml(string title, string message, long? taskId, bool playSound, string? iconPath)
    {
        var escTitle = SecurityElement.Escape(title ?? string.Empty) ?? string.Empty;
        var escMsg = SecurityElement.Escape(message ?? string.Empty) ?? string.Empty;

        var launchAttr = taskId.HasValue
            ? $" launch=\"{ProtocolScheme}://task/open?id={taskId.Value}\" activationType=\"protocol\""
            : string.Empty;

        var iconTag = !string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath)
            ? $"<image placement=\"appLogoOverride\" hint-crop=\"circle\" src=\"file:///{SecurityElement.Escape(iconPath.Replace('\\', '/'))}\" />"
            : string.Empty;

        var audioTag = playSound
            ? "<audio src=\"ms-winsoundevent:Notification.Reminder\" />"
            : "<audio silent=\"true\" />";

        var actionsTag = taskId.HasValue
            ? $"""
               <actions>
                   <action content="Abrir tarefa" activationType="protocol" arguments="{ProtocolScheme}://task/open?id={taskId.Value}" />
                   <action content="Adiar 10 min" activationType="protocol" arguments="{ProtocolScheme}://task/snooze?id={taskId.Value}&amp;minutes=10" />
               </actions>
               """
            : string.Empty;

        return $"""
            <toast{launchAttr}>
                <visual>
                    <binding template="ToastGeneric">
                        {iconTag}
                        <text>{escTitle}</text>
                        <text>{escMsg}</text>
                    </binding>
                </visual>
                {audioTag}
                {actionsTag}
            </toast>
            """;
    }

    private string? ResolveIconPath()
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "Assets", "icon.png"),
            Path.Combine(baseDir, "Assets", "icon.ico")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Envia uma URL de ação de Toast para a instância já aberta via Named Pipe.
    /// </summary>
    public static bool TryForwardProtocolUrlToRunningInstance(string pipeName, string protocolUrl)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            writer.WriteLine(protocolUrl);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Escuta em segundo plano comandos enviados via Named Pipe por cliques em Toasts.
    /// </summary>
    public static Task StartPipeListenerAsync(string pipeName, Action<string> onMessageReceived, CancellationToken ct)
    {
        return Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        pipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = await reader.ReadLineAsync(ct);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        onMessageReceived(line.Trim());
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }
            }
        }, ct);
    }
}
