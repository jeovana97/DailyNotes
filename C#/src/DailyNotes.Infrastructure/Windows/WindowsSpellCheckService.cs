using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Infrastructure.Windows;

/// <summary>
/// Integração nativa com a <b>Windows Spell Checking API</b> (COM <c>spellcheck.h</c>)
/// em thread STA dedicada com encerramento limpo, cache thread-safe do dicionário SQLite
/// e fallback de idioma <c>pt-BR → pt-PT → en-US</c> (paridade com <c>services/spellcheck_service.py</c>).
/// </summary>
public sealed class WindowsSpellCheckService : ISpellCheckService
{
    private const int MaxAsyncCheckChars = 25000;
    private static readonly string[] PreferredLanguages = ["pt-BR", "pt-PT", "en-US"];

    private readonly ICustomDictionaryRepository _dictRepo;
    private readonly ILogger<WindowsSpellCheckService> _logger;

    private readonly ConcurrentDictionary<string, byte> _customWords = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _ignoredWords = new(StringComparer.OrdinalIgnoreCase);
    private readonly BlockingCollection<Func<ISpellChecker?, object?>> _workQueue = new();
    private readonly ConcurrentDictionary<Func<ISpellChecker?, object?>, TaskCompletionSource<object?>> _tcsMap = new();

    private Thread? _staThread;
    private volatile bool _initialized;
    private volatile bool _disposed;

    public bool IsAvailable { get; private set; }
    public string ActiveLanguage { get; private set; } = string.Empty;

    public WindowsSpellCheckService(
        ICustomDictionaryRepository dictRepo,
        ILogger<WindowsSpellCheckService> logger)
    {
        _dictRepo = dictRepo;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized || _disposed) return;

        try
        {
            var words = await _dictRepo.ListAllAsync(ct);
            foreach (var w in words)
            {
                if (!string.IsNullOrWhiteSpace(w.Word))
                {
                    _customWords.TryAdd(w.Word.Trim(), 1);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Não foi possível carregar o dicionário personalizado do SQLite.");
        }

        var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        _staThread = new Thread(() => StaWorkerLoop(readyTcs))
        {
            Name = "DailyNotesSpellCheckSTA",
            IsBackground = true
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();

        await readyTcs.Task.WaitAsync(ct);
        _initialized = true;
    }

    public IReadOnlyCollection<string> GetCachedCustomWords() => _customWords.Keys.ToList();

    public void IgnoreWordInSession(string word)
    {
        var clean = (word ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(clean))
        {
            _ignoredWords.TryAdd(clean, 1);
        }
    }

    public async Task<bool> AddToDictionaryAsync(string word, CancellationToken ct = default)
    {
        var clean = (word ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return false;

        _customWords.TryAdd(clean, 1);
        return await _dictRepo.AddWordAsync(clean, DateFormatterBr.CurrentTimestamp(), ct);
    }

    public async Task<bool> RemoveFromDictionaryAsync(string word, CancellationToken ct = default)
    {
        var clean = (word ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return false;

        _customWords.TryRemove(clean, out _);
        _ignoredWords.TryRemove(clean, out _);
        return await _dictRepo.RemoveWordAsync(clean, ct);
    }

    public async Task<IReadOnlyList<SpellingErrorSpan>> CheckTextAsync(string text, CancellationToken ct = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text)) return [];
        if (!_initialized) await InitializeAsync(ct);
        if (!IsAvailable) return [];

        // Em textos gigantes (>25k chars), verifica os últimos 25k chars alinhados em quebra de linha
        var offsetBase = 0;
        var slice = text;
        if (text.Length > MaxAsyncCheckChars)
        {
            offsetBase = text.Length - MaxAsyncCheckChars;
            var nl = text.IndexOf('\n', offsetBase, Math.Min(500, text.Length - offsetBase));
            if (nl >= 0) offsetBase = nl + 1;
            slice = text[offsetBase..];
        }

        var result = await EnqueueStaAsync(checker =>
        {
            var errors = new List<SpellingErrorSpan>();
            if (checker is null) return errors;

            IEnumSpellingError? enumErrors = null;
            try
            {
                enumErrors = checker.Check(slice);
                while (enumErrors.Next(out var err) == 0 && err is not null)
                {
                    try
                    {
                        var start = (int)err.StartIndex;
                        var len = (int)err.Length;
                        if (start >= 0 && len > 0 && start + len <= slice.Length)
                        {
                            var word = slice.Substring(start, len);
                            if (!_customWords.ContainsKey(word) && !_ignoredWords.ContainsKey(word))
                            {
                                errors.Add(new SpellingErrorSpan(offsetBase + start, len, word));
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(err);
                    }
                }
            }
            catch
            {
                // Falha isolada não derruba o worker
            }
            finally
            {
                if (enumErrors is not null) Marshal.ReleaseComObject(enumErrors);
            }

            return (object)errors;
        }, ct);

        return result as IReadOnlyList<SpellingErrorSpan> ?? [];
    }

    public async Task<IReadOnlyList<string>> GetSuggestionsAsync(string word, int limit = 6, CancellationToken ct = default)
    {
        var clean = (word ?? string.Empty).Trim();
        if (_disposed || string.IsNullOrEmpty(clean)) return [];
        if (!_initialized) await InitializeAsync(ct);
        if (!IsAvailable) return [];

        var result = await EnqueueStaAsync(checker =>
        {
            var suggestions = new List<string>(limit);
            if (checker is null) return suggestions;

            IEnumStringCom? enumStr = null;
            try
            {
                enumStr = checker.Suggest(clean);
                var buffer = new string[1];
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                while (suggestions.Count < limit && enumStr.Next(1, buffer, IntPtr.Zero) == 0)
                {
                    var s = buffer[0]?.Trim();
                    if (!string.IsNullOrEmpty(s) && seen.Add(s))
                    {
                        suggestions.Add(s);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (enumStr is not null) Marshal.ReleaseComObject(enumStr);
            }

            return (object)suggestions;
        }, ct);

        return result as IReadOnlyList<string> ?? [];
    }

    private async Task<object?> EnqueueStaAsync(Func<ISpellChecker?, object?> work, CancellationToken ct)
    {
        if (_disposed || _workQueue.IsAddingCompleted) return null;

        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _tcsMap[work] = tcs;

        try
        {
            _workQueue.Add(work, ct);
            return await tcs.Task.WaitAsync(ct);
        }
        catch
        {
            _tcsMap.TryRemove(work, out _);
            return null;
        }
    }

    private void StaWorkerLoop(TaskCompletionSource<bool> readyTcs)
    {
        ISpellCheckerFactory? factory = null;
        ISpellChecker? checker = null;

        try
        {
            var factoryType = Type.GetTypeFromCLSID(new Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC"));
            if (factoryType is not null && Activator.CreateInstance(factoryType) is ISpellCheckerFactory created)
            {
                factory = created;
                foreach (var lang in PreferredLanguages)
                {
                    if (factory.IsSupported(lang) != 0)
                    {
                        checker = factory.CreateSpellChecker(lang);
                        ActiveLanguage = lang;
                        IsAvailable = true;
                        _logger.LogInformation("Corretor ortográfico nativo do Windows ativado ({Language}).", lang);
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Windows Spell Checking API indisponível neste ambiente.");
            IsAvailable = false;
        }
        finally
        {
            readyTcs.TrySetResult(IsAvailable);
        }

        try
        {
            foreach (var work in _workQueue.GetConsumingEnumerable())
            {
                if (!_tcsMap.TryRemove(work, out var tcs)) continue;
                try
                {
                    var res = work(checker);
                    tcs.TrySetResult(res);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }
        }
        finally
        {
            if (checker is not null) Marshal.ReleaseComObject(checker);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _workQueue.CompleteAdding();
        _staThread?.Join(TimeSpan.FromSeconds(1));
        _workQueue.Dispose();
    }

    // =========================================================================
    // Definições COM da Windows Spell Checking API (spellcheck.h)
    // =========================================================================

    [ComImport]
    [Guid("8E018A9D-2415-4677-BF08-794EA61F94BB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        IEnumStringCom SupportedLanguages { get; }
        int IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
    }

    [ComImport]
    [Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        string LanguageTag { [return: MarshalAs(UnmanagedType.LPWStr)] get; }
        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
        IEnumStringCom Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
        void Add([MarshalAs(UnmanagedType.LPWStr)] string word);
        void Ignore([MarshalAs(UnmanagedType.LPWStr)] string word);
    }

    [ComImport]
    [Guid("803E3BD4-2828-4410-8290-418D1D73C762")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig]
        int Next([MarshalAs(UnmanagedType.Interface)] out ISpellingError? value);
    }

    [ComImport]
    [Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        uint StartIndex { get; }
        uint Length { get; }
        uint CorrectiveAction { get; }
        string Replacement { [return: MarshalAs(UnmanagedType.LPWStr)] get; }
    }

    [ComImport]
    [Guid("00000101-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumStringCom
    {
        [PreserveSig]
        int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 0)] string[] rgelt, IntPtr pceltFetched);
    }
}
