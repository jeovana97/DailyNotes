namespace DailyNotes.Application.Abstractions;

public interface IDatabaseInitializer
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<bool> IsFts5TrigramAvailableAsync(CancellationToken cancellationToken = default);
}
