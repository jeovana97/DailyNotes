using System.Reflection;
using DailyNotes.Application.Abstractions;

namespace DailyNotes.Infrastructure.Configuration;

/// <summary>
/// Resolve os diretórios persistentes da aplicação com separação estrita entre executável e dados:
/// - Em modo <b>Produção (Release)</b>: utiliza <c>%LOCALAPPDATA%\DiarioAnotacoes\</c> (ou o override explícito
///   <c>DAILYNOTES_DATA_DIR</c> / arquivo marcador <c>portable.mode</c>), garantindo que atualizações na pasta
///   do executável nunca sobrescrevam o banco de dados, imagens ou logs do usuário.
/// - Em modo <b>Desenvolvimento (Debug)</b>: utiliza exclusivamente a cópia isolada em <c>dev-data\</c>,
///   bloqueando qualquer acesso acidental ao banco legado em <c>python\data\diario.db</c>.
/// </summary>
public sealed class AppPaths : IAppPaths
{
    public const string OfficialAppName = "Anotações Inteligente";
    public const string ProductionFolderName = "DiarioAnotacoes";
    public const string DataDirEnvironmentVariable = "DAILYNOTES_DATA_DIR";
    public const string PortableModeMarkerFile = "portable.mode";

    public string BaseDirectory { get; }
    public string DataDirectory { get; }
    public string DatabasePath { get; }
    public string ImagesDirectory { get; }
    public string LogsDirectory { get; }
    public bool IsDevMode { get; }
    public string AppName => OfficialAppName;
    public string AppVersion { get; }

    public AppPaths(
        string baseDirectory,
        string dataDirectory,
        string databasePath,
        string imagesDirectory,
        string logsDirectory,
        bool isDevMode,
        string appVersion)
    {
        GuardAgainstOriginalPythonDatabase(databasePath);

        BaseDirectory = baseDirectory;
        DataDirectory = dataDirectory;
        DatabasePath = databasePath;
        ImagesDirectory = imagesDirectory;
        LogsDirectory = logsDirectory;
        IsDevMode = isDevMode;
        AppVersion = appVersion;
    }

    public static AppPaths CreateDefault()
    {
        var baseDir = AppContext.BaseDirectory;
        var version = ReadVersionFile(baseDir);

        var devRoot = TryFindDevDataRoot(baseDir);
#if DEBUG
        var isDev = true;
#else
        var isDev = false;
#endif

        if (isDev && devRoot is not null)
        {
            var dataDir = Path.Combine(devRoot, "data");
            var imagesDir = Path.Combine(devRoot, "images");
            var logsDir = Path.Combine(devRoot, "logs");
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(imagesDir);
            Directory.CreateDirectory(logsDir);

            return new AppPaths(
                devRoot,
                dataDir,
                Path.Combine(dataDir, "diario.db"),
                imagesDir,
                logsDir,
                isDevMode: true,
                appVersion: version);
        }

        // Modo produção: pasta de dados SEMPRE independente da pasta do executável por padrão
        var prodRoot = ResolveProductionRootDirectory(
            baseDir,
            Environment.GetEnvironmentVariable(DataDirEnvironmentVariable));

        var prodDataDir = Path.Combine(prodRoot, "data");
        var prodImagesDir = Path.Combine(prodRoot, "images");
        var prodLogsDir = Path.Combine(prodRoot, "logs");

        Directory.CreateDirectory(prodDataDir);
        Directory.CreateDirectory(prodImagesDir);
        Directory.CreateDirectory(prodLogsDir);

        return new AppPaths(
            baseDir,
            prodDataDir,
            Path.Combine(prodDataDir, "diario.db"),
            prodImagesDir,
            prodLogsDir,
            isDevMode: isDev,
            appVersion: version);
    }

    /// <summary>
    /// Resolve o diretório raiz de dados em produção de forma independente da pasta do executável.
    /// Prioridade: (1) variável <c>DAILYNOTES_DATA_DIR</c>; (2) marcador explícito <c>portable.mode</c>
    /// ao lado do executável; (3) padrão oficial <c>%LOCALAPPDATA%\DiarioAnotacoes</c>.
    /// </summary>
    public static string ResolveProductionRootDirectory(string executableBaseDir, string? envOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(envOverride))
        {
            var custom = Path.GetFullPath(envOverride.Trim());
            Directory.CreateDirectory(custom);
            return custom;
        }

        if (!string.IsNullOrWhiteSpace(executableBaseDir))
        {
            var portableMarker = Path.Combine(executableBaseDir, PortableModeMarkerFile);
            if (File.Exists(portableMarker) && IsDirectoryWritable(executableBaseDir))
            {
                return Path.GetFullPath(executableBaseDir);
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var defaultRoot = Path.Combine(localAppData, ProductionFolderName);
        Directory.CreateDirectory(defaultRoot);
        return defaultRoot;
    }

    public static AppPaths ForCustomDatabase(string databasePath, bool isDevMode = true)
    {
        var fullDbPath = Path.GetFullPath(databasePath);
        GuardAgainstOriginalPythonDatabase(fullDbPath);

        var dataDir = Path.GetDirectoryName(fullDbPath) ?? AppContext.BaseDirectory;
        var parentDir = Path.GetDirectoryName(dataDir) ?? dataDir;
        var isInsideDataFolder = string.Equals(
            Path.GetFileName(dataDir),
            "data",
            StringComparison.OrdinalIgnoreCase);

        var imagesDir = isInsideDataFolder
            ? Path.Combine(parentDir, "images")
            : Path.Combine(dataDir, "images");
        var logsDir = isInsideDataFolder
            ? Path.Combine(parentDir, "logs")
            : Path.Combine(dataDir, "logs");

        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(imagesDir);
        Directory.CreateDirectory(logsDir);

        return new AppPaths(
            isInsideDataFolder ? parentDir : dataDir,
            dataDir,
            fullDbPath,
            imagesDir,
            logsDir,
            isDevMode,
            ReadVersionFile(AppContext.BaseDirectory));
    }

    private static void GuardAgainstOriginalPythonDatabase(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || dbPath == ":memory:")
        {
            return;
        }

        var normalized = Path.GetFullPath(dbPath).Replace('/', '\\');
        if (normalized.Contains(@"\python\data\diario.db", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Acesso bloqueado por segurança: a aplicação C# não pode gravar diretamente no banco original do projeto Python.");
        }
    }

    private static string? TryFindDevDataRoot(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "dev-data");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    public static string ReadVersionFile(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        while (dir is not null)
        {
            var versionPath = Path.Combine(dir.FullName, "VERSION");
            if (File.Exists(versionPath))
            {
                var content = File.ReadAllText(versionPath).Trim().TrimStart('v', 'V');
                if (!string.IsNullOrWhiteSpace(content))
                {
                    return content;
                }
            }

            dir = dir.Parent;
        }

        var asmVersion = Assembly.GetEntryAssembly()?.GetName().Version;
        if (asmVersion is not null && asmVersion.Major > 0)
        {
            return $"{asmVersion.Major}.{asmVersion.Minor}.{Math.Max(0, asmVersion.Build)}";
        }

        return "2.0.0";
    }

    private static bool IsDirectoryWritable(string dirPath)
    {
        try
        {
            Directory.CreateDirectory(dirPath);
            var probe = Path.Combine(dirPath, $".write_probe_{Environment.ProcessId}_{Environment.CurrentManagedThreadId}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
