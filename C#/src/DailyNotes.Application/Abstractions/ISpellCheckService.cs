using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Abstractions;

public sealed record SpellingErrorSpan(int StartOffset, int Length, string Word);

public interface ICustomDictionaryRepository
{
    Task<IReadOnlyList<CustomDictionaryWord>> ListAllAsync(CancellationToken ct = default);
    Task<bool> AddWordAsync(string word, string createdAt, CancellationToken ct = default);
    Task<bool> RemoveWordAsync(string word, CancellationToken ct = default);
}

public interface ISpellCheckService : IDisposable
{
    bool IsAvailable { get; }
    string ActiveLanguage { get; }

    Task InitializeAsync(CancellationToken ct = default);
    Task<IReadOnlyList<SpellingErrorSpan>> CheckTextAsync(string text, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetSuggestionsAsync(string word, int limit = 6, CancellationToken ct = default);

    Task<bool> AddToDictionaryAsync(string word, CancellationToken ct = default);
    Task<bool> RemoveFromDictionaryAsync(string word, CancellationToken ct = default);
    void IgnoreWordInSession(string word);
    IReadOnlyCollection<string> GetCachedCustomWords();
}
