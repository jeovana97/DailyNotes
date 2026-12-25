namespace DailyNotes.Application.Abstractions;

public interface IWindowsNotificationService
{
    string AppUserModelId { get; }
    string ProtocolScheme { get; }
    string PipeName { get; }

    void EnsureRegistered();

    Task<bool> SendTaskNotificationAsync(
        string title,
        string message,
        long? taskId = null,
        bool playSound = true,
        CancellationToken ct = default);
}
