using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Infrastructure.Updates;

/// <summary>
/// Verifica novas versões publicadas no GitHub Releases via <see cref="HttpClient"/> assíncrono
/// e comparação SemVer estrita, sem nunca interferir nos dados locais do usuário.
/// </summary>
public sealed class UpdateService : IUpdateService
{
    public const string DefaultGitHubApiUrl = "https://api.github.com/repos/jeovana97/DailyNotes/releases/latest";
    public const string DefaultReleasesPageUrl = "https://github.com/jeovana97/DailyNotes/releases";

    private readonly HttpClient _httpClient;
    private readonly string _apiUrl;
    private readonly ILogger<UpdateService> _logger;

    public string CurrentVersion { get; }
    public string ReleasesPageUrl { get; }

    public UpdateService(
        IAppPaths paths,
        ILogger<UpdateService> logger,
        HttpClient? httpClient = null,
        string? apiUrl = null)
    {
        CurrentVersion = paths.AppVersion;
        ReleasesPageUrl = DefaultReleasesPageUrl;
        _apiUrl = apiUrl ?? DefaultGitHubApiUrl;
        _logger = logger;

        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        if (!_httpClient.DefaultRequestHeaders.UserAgent.Any())
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"AnotacoesInteligente-Updater/{CurrentVersion}");
        }
        if (!_httpClient.DefaultRequestHeaders.Accept.Any())
        {
            _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github.v3+json");
        }
    }

    public async Task<UpdateCheckResultDto> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _httpClient.GetAsync(_apiUrl, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return BuildError("Nenhuma release publicada no repositório GitHub ainda.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                return BuildError($"Resposta inesperada do GitHub (HTTP {(int)resp.StatusCode}).");
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? string.Empty : string.Empty;
            var latestVersion = tagName.Trim().TrimStart('v', 'V');
            if (string.IsNullOrWhiteSpace(latestVersion))
            {
                latestVersion = CurrentVersion;
            }

            var releaseName = root.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString())
                ? n.GetString()!
                : $"Versão {latestVersion}";
            var releaseNotes = root.TryGetProperty("body", out var b) ? b.GetString() ?? string.Empty : string.Empty;
            var htmlUrl = root.TryGetProperty("html_url", out var u) && !string.IsNullOrWhiteSpace(u.GetString())
                ? u.GetString()!
                : ReleasesPageUrl;

            string? downloadUrl = null;
            string? assetName = null;
            long assetSize = 0;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var an) ? an.GetString() ?? string.Empty : string.Empty;
                    var isExe = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                    var isZip = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                    if (!isExe && !isZip) continue;

                    var url = asset.TryGetProperty("browser_download_url", out var du) ? du.GetString() : null;
                    var sz = asset.TryGetProperty("size", out var szEl) && szEl.TryGetInt64(out var parsedSz) ? parsedSz : 0;

                    if (isExe && (name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("instalador", StringComparison.OrdinalIgnoreCase)))
                    {
                        downloadUrl = url;
                        assetName = name;
                        assetSize = sz;
                        break;
                    }

                    if (downloadUrl is null || (isExe && assetName is not null && assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
                    {
                        downloadUrl = url;
                        assetName = name;
                        assetSize = sz;
                    }
                }
            }

            var hasUpdate = SemVerComparer.IsVersionNewer(latestVersion, CurrentVersion);
            return new UpdateCheckResultDto(
                HasUpdate: hasUpdate,
                CurrentVersion: CurrentVersion,
                LatestVersion: latestVersion,
                ReleaseName: releaseName,
                ReleaseNotes: releaseNotes,
                HtmlUrl: htmlUrl,
                DownloadUrl: downloadUrl,
                AssetName: assetName,
                AssetSizeBytes: assetSize,
                ErrorMessage: null);
        }
        catch (TaskCanceledException)
        {
            return BuildError("Tempo esgotado ao consultar o GitHub Releases.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(ex, "Sem conexão ao verificar atualização.");
            return BuildError($"Sem conexão com a internet ou GitHub inacessível ({ex.Message}).");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao verificar atualizações.");
            return BuildError(ex.Message);
        }
    }

    public async Task<OperationResult<string>> DownloadInstallerAsync(
        string downloadUrl,
        string destinationFilePath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(destinationFilePath))
        {
            return OperationResult<string>.Fail("URL ou destino de download inválido.");
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationFilePath))!);

            using var resp = await _httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using var contentStream = await resp.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(destinationFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);

            var buffer = new byte[65536];
            long readTotal = 0;
            int read;
            while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                readTotal += read;
                if (totalBytes > 0)
                {
                    progress?.Report(Math.Clamp((double)readTotal / totalBytes * 100.0, 0, 100));
                }
            }

            progress?.Report(100);
            return OperationResult<string>.Ok(destinationFilePath, "Instalador baixado com sucesso.");
        }
        catch (OperationCanceledException)
        {
            return OperationResult<string>.Fail("Download cancelado pelo usuário.");
        }
        catch (Exception ex)
        {
            return OperationResult<string>.Fail($"Erro ao baixar instalador: {ex.Message}");
        }
    }

    private UpdateCheckResultDto BuildError(string error) =>
        new(false, CurrentVersion, CurrentVersion, string.Empty, string.Empty, ReleasesPageUrl, null, null, 0, error);
}
