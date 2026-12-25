namespace DailyNotes.Application.Abstractions;

public interface IAppPaths
{
    string BaseDirectory { get; }
    string DataDirectory { get; }
    string DatabasePath { get; }
    string ImagesDirectory { get; }
    string LogsDirectory { get; }
    bool IsDevMode { get; }
    string AppName { get; }
    string AppVersion { get; }
}
