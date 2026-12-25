using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.ViewModels;

public sealed record SearchScopeOption(SearchScope Scope, string Label);
public sealed record SearchModeOption(SearchQueryMode Mode, string Label);
public sealed record SearchFolderFilterOption(bool FilterByFolder, long? FolderId, string Label);
public sealed record SearchSortOption(bool OrderDesc, string Label);
public sealed record SearchUserFilterOption(long? UserId, string Label);

public sealed partial class SearchViewModel : ViewModelBase
{
    public const int PageSize = 25;

    private readonly ISearchService _searchService;
    private readonly IAuthenticationService _authService;
    private readonly INoteService _noteService;
    private readonly IDialogService _dialogService;

    private User? _currentUser;
    private CancellationTokenSource? _searchCts;
    private IReadOnlyList<SearchResultItemDto> _allResults = [];
    private string _lastHighlightQuery = string.Empty;
    private bool _suppressUserReload;

    public event Action<string, string?>? NavigationRequested;

    public IReadOnlyList<SearchModeOption> ModeOptions { get; } =
    [
        new(SearchQueryMode.Auto, "Automático (inteligente)"),
        new(SearchQueryMode.AllTerms, "Todos os termos (AND)"),
        new(SearchQueryMode.AnyTerm, "Qualquer termo (OR)"),
        new(SearchQueryMode.Wildcard, "Sequência (%)"),
        new(SearchQueryMode.ExactPhrase, "Frase exata")
    ];

    public IReadOnlyList<SearchScopeOption> ScopeOptions { get; } =
    [
        new(SearchScope.All, "Diário e Pastas"),
        new(SearchScope.Diaries, "Somente Diário"),
        new(SearchScope.Notes, "Pastas e Arquivos")
    ];

    public IReadOnlyList<SearchSortOption> SortOptions { get; } =
    [
        new(true, "Mais recentes"),
        new(false, "Mais antigas")
    ];

    public ObservableCollection<SearchFolderFilterOption> FolderFilterOptions { get; } = [];
    public ObservableCollection<SearchUserFilterOption> AvailableUsers { get; } = [];
    public ObservableCollection<SearchResultItemDto> DisplayedResults { get; } = [];

    [ObservableProperty] private string _query = string.Empty;
    [ObservableProperty] private SearchModeOption _selectedModeOption;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolderFilterEnabled))]
    private SearchScopeOption _selectedScopeOption;
    [ObservableProperty] private SearchFolderFilterOption? _selectedFolderOption;
    [ObservableProperty] private string _startDateBr = string.Empty;
    [ObservableProperty] private string _endDateBr = string.Empty;
    [ObservableProperty] private string _exactDateBr = string.Empty;
    [ObservableProperty] private SearchSortOption _selectedSortOption;
    [ObservableProperty] private bool _canSelectOtherUsers;
    [ObservableProperty] private SearchUserFilterOption? _selectedUserOption;

    [ObservableProperty] private string _detectedModeLabel = "Modo: Automático (digite termos ou operadores AND, OR, %, \"...\", -)";
    [ObservableProperty] private bool _isDetectedModeInvalid;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResults))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(CanNavigateResults))]
    [NotifyPropertyChangedFor(nameof(HasMoreResults))]
    [NotifyPropertyChangedFor(nameof(LoadMoreButtonLabel))]
    private int _totalFoundCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreResults))]
    [NotifyPropertyChangedFor(nameof(LoadMoreButtonLabel))]
    private int _displayedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasSearched;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isSearching;

    [ObservableProperty]
    private string _statusMessage = "Digite termos, operadores (OR, %, \"frase\", -excluir) ou escolha um filtro para pesquisar.";

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NavigationCounterLabel))]
    private SearchResultItemDto? _selectedResult;

    [ObservableProperty]
    private long _lastElapsedMilliseconds;

    public bool IsFolderFilterEnabled => SelectedScopeOption.Scope != SearchScope.Diaries;
    public bool HasResults => TotalFoundCount > 0;
    public bool ShowEmptyState => HasSearched && !IsSearching && TotalFoundCount == 0 && string.IsNullOrEmpty(ErrorMessage);
    public bool CanNavigateResults => TotalFoundCount > 0;
    public bool HasMoreResults => DisplayedCount < TotalFoundCount;

    public string LoadMoreButtonLabel
    {
        get
        {
            var remaining = Math.Max(0, TotalFoundCount - DisplayedCount);
            var nextBatch = Math.Min(PageSize, remaining);
            return $"⬇️ Carregar mais {nextBatch} (restam {remaining})";
        }
    }

    public string NavigationCounterLabel
    {
        get
        {
            if (_allResults.Count == 0) return string.Empty;
            var idx = GetSelectedResultIndex();
            return idx >= 0 ? $"{idx + 1} de {_allResults.Count}" : $"0 de {_allResults.Count}";
        }
    }

    public SearchViewModel(
        ISearchService searchService,
        IAuthenticationService authService,
        INoteService noteService,
        IDialogService dialogService)
    {
        _searchService = searchService;
        _authService = authService;
        _noteService = noteService;
        _dialogService = dialogService;

        _selectedModeOption = ModeOptions[0];
        _selectedScopeOption = ScopeOptions[0];
        _selectedSortOption = SortOptions[0];

        var allFoldersOption = new SearchFolderFilterOption(false, null, "Todas as pastas");
        FolderFilterOptions.Add(allFoldersOption);
        _selectedFolderOption = allFoldersOption;

        RefreshDetectedModeIndicator();
    }

    public async Task ActivateAsync(User currentUser)
    {
        var userChanged = _currentUser is null || _currentUser.Id != currentUser.Id;
        _currentUser = currentUser;
        CanSelectOtherUsers = currentUser.CanViewOtherDiaries;

        if (userChanged)
        {
            ClearResultsState();
            await LoadAvailableUsersAsync();
        }

        await LoadFolderFilterOptionsAsync();
    }

    partial void OnQueryChanged(string value)
    {
        if (!string.IsNullOrEmpty(ErrorMessage))
        {
            ErrorMessage = string.Empty;
        }
        RefreshDetectedModeIndicator();
    }

    partial void OnSelectedModeOptionChanged(SearchModeOption value)
    {
        ErrorMessage = string.Empty;
        RefreshDetectedModeIndicator();
    }

    partial void OnSelectedScopeOptionChanged(SearchScopeOption value)
    {
        if (value.Scope == SearchScope.Diaries && FolderFilterOptions.Count > 0)
        {
            SelectedFolderOption = FolderFilterOptions[0];
        }
    }

    partial void OnSelectedUserOptionChanged(SearchUserFilterOption? value)
    {
        if (_suppressUserReload || _currentUser is null) return;
        _ = LoadFolderFilterOptionsAsync();
    }

    private void RefreshDetectedModeIndicator()
    {
        var raw = (Query ?? string.Empty).Trim();
        var mode = SelectedModeOption.Mode;

        if (string.IsNullOrEmpty(raw))
        {
            IsDetectedModeInvalid = false;
            DetectedModeLabel = mode == SearchQueryMode.Auto
                ? "✨ Modo: Automático (AND, OR, %, \"frase\", -exclusão)"
                : $"🎯 Modo selecionado: {SelectedModeOption.Label}";
            return;
        }

        var parsed = SearchQueryParser.Parse(raw, mode);
        if (!parsed.IsValid)
        {
            IsDetectedModeInvalid = true;
            DetectedModeLabel = $"⚠️ {parsed.ErrorMessage}";
            return;
        }

        IsDetectedModeInvalid = false;
        DetectedModeLabel = mode == SearchQueryMode.Auto
            ? $"✨ Modo detectado: {parsed.InterpretedModeLabel}"
            : $"🎯 Modo aplicado: {parsed.InterpretedModeLabel}";
    }

    private async Task LoadAvailableUsersAsync()
    {
        _suppressUserReload = true;
        try
        {
            AvailableUsers.Clear();
            var allOption = new SearchUserFilterOption(null, "Todos os usuários");
            AvailableUsers.Add(allOption);

            if (_currentUser is { CanViewOtherDiaries: true })
            {
                var users = await _authService.ListActiveLoginOptionsAsync();
                foreach (var u in users)
                {
                    AvailableUsers.Add(new SearchUserFilterOption(u.Id, $"{u.FullName} (@{u.Username})"));
                }
            }

            SelectedUserOption = allOption;
        }
        finally
        {
            _suppressUserReload = false;
        }
    }

    public async Task LoadFolderFilterOptionsAsync()
    {
        if (_currentUser is null) return;

        var previousFilterByFolder = SelectedFolderOption?.FilterByFolder ?? false;
        var previousFolderId = SelectedFolderOption?.FolderId;

        var targetUserId = CanSelectOtherUsers && SelectedUserOption?.UserId is > 0
            ? SelectedUserOption.UserId.Value
            : _currentUser.Id;

        var treeOptions = await _noteService.GetFolderTreeOptionsAsync(targetUserId);

        FolderFilterOptions.Clear();
        var allOption = new SearchFolderFilterOption(false, null, "Todas as pastas");
        FolderFilterOptions.Add(allOption);

        foreach (var opt in treeOptions)
        {
            FolderFilterOptions.Add(new SearchFolderFilterOption(
                FilterByFolder: true,
                FolderId: opt.FolderId,
                Label: opt.DisplayLabel));
        }

        SelectedFolderOption = FolderFilterOptions.FirstOrDefault(o =>
            o.FilterByFolder == previousFilterByFolder && o.FolderId == previousFolderId) ?? allOption;
    }

    [RelayCommand]
    public Task SearchAsync() => ExecuteSearchAsync(triggeredByDebounce: false);

    public async Task SearchDebouncedAsync()
    {
        if (_currentUser is null) return;

        // Se o campo estiver vazio e não houver nenhum filtro ativo, limpa o estado sem varrer tudo
        var hasText = !string.IsNullOrWhiteSpace(Query);
        var hasAnyFilter = !string.IsNullOrWhiteSpace(StartDateBr) ||
                           !string.IsNullOrWhiteSpace(EndDateBr) ||
                           !string.IsNullOrWhiteSpace(ExactDateBr) ||
                           (SelectedFolderOption?.FilterByFolder ?? false);

        if (!hasText && !hasAnyFilter)
        {
            _searchCts?.Cancel();
            ClearResultsState();
            return;
        }

        await ExecuteSearchAsync(triggeredByDebounce: true);
    }

    private async Task ExecuteSearchAsync(bool triggeredByDebounce)
    {
        if (_currentUser is null) return;

        var parsed = SearchQueryParser.Parse(Query, SelectedModeOption.Mode);
        RefreshDetectedModeIndicator();

        if (!parsed.IsValid)
        {
            if (!triggeredByDebounce)
            {
                ErrorMessage = parsed.ErrorMessage ?? "Expressão de pesquisa inválida.";
                StatusMessage = "⚠️ Corrija a expressão de pesquisa para continuar.";
            }
            return;
        }

        ErrorMessage = string.Empty;

        if (!TryParseOptionalBrDate(StartDateBr, "Data inicial", out var startIso, showErrors: !triggeredByDebounce) ||
            !TryParseOptionalBrDate(EndDateBr, "Data final", out var endIso, showErrors: !triggeredByDebounce) ||
            !TryParseOptionalBrDate(ExactDateBr, "Data exata", out var exactIso, showErrors: !triggeredByDebounce))
        {
            return;
        }

        if (!string.IsNullOrEmpty(startIso) && !string.IsNullOrEmpty(endIso) &&
            string.CompareOrdinal(startIso, endIso) > 0)
        {
            if (!triggeredByDebounce)
            {
                ErrorMessage = "A data inicial não pode ser maior que a data final.";
            }
            return;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        IsSearching = true;
        StatusMessage = $"🔎 Pesquisando ({parsed.InterpretedModeLabel})...";

        try
        {
            var filterByFolder = IsFolderFilterEnabled && (SelectedFolderOption?.FilterByFolder ?? false);
            var folderId = filterByFolder ? SelectedFolderOption?.FolderId : null;

            var request = new SearchRequestDto(
                Query: (Query ?? string.Empty).Trim(),
                Scope: SelectedScopeOption.Scope,
                StartDateIso: startIso,
                EndDateIso: endIso,
                ExactDateIso: exactIso,
                OrderDesc: SelectedSortOption.OrderDesc,
                TargetUserId: CanSelectOtherUsers ? SelectedUserOption?.UserId : _currentUser.Id,
                MaxResults: 500,
                Mode: SelectedModeOption.Mode,
                FolderId: folderId,
                FilterByFolder: filterByFolder);

            var response = await _searchService.SearchAsync(_currentUser, request, ct);
            if (ct.IsCancellationRequested) return;

            if (!string.IsNullOrEmpty(response.ValidationError))
            {
                ErrorMessage = response.ValidationError;
                StatusMessage = "⚠️ Expressão de pesquisa inválida.";
                return;
            }

            _lastHighlightQuery = string.IsNullOrWhiteSpace(response.HighlightTermsQuery)
                ? request.Query
                : response.HighlightTermsQuery;
            _allResults = response.Items;
            LastElapsedMilliseconds = response.ElapsedMilliseconds;
            TotalFoundCount = response.TotalCount;
            HasSearched = true;

            DisplayedResults.Clear();
            AppendNextPageInternal(PageSize);
            SelectedResult = DisplayedResults.FirstOrDefault();

            UpdateSummaryStatus(response.InterpretedModeLabel);
        }
        catch (OperationCanceledException)
        {
            // Pesquisa anterior cancelada automaticamente por nova consulta
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Erro ao executar pesquisa: {ex.Message}";
            StatusMessage = "⚠️ Falha ao pesquisar.";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsSearching = false;
            }
        }
    }

    [RelayCommand]
    private async Task ApplyExampleQueryAsync(string? example)
    {
        if (string.IsNullOrWhiteSpace(example)) return;
        SelectedModeOption = ModeOptions[0]; // Automático
        Query = example;
        await ExecuteSearchAsync(triggeredByDebounce: false);
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _searchCts?.Cancel();
        Query = string.Empty;
        SelectedModeOption = ModeOptions[0];
        StartDateBr = string.Empty;
        EndDateBr = string.Empty;
        ExactDateBr = string.Empty;
        SelectedScopeOption = ScopeOptions[0];
        if (FolderFilterOptions.Count > 0)
        {
            SelectedFolderOption = FolderFilterOptions[0];
        }
        SelectedSortOption = SortOptions[0];
        if (AvailableUsers.Count > 0)
        {
            SelectedUserOption = AvailableUsers[0];
        }

        ClearResultsState();
        RefreshDetectedModeIndicator();
    }

    [RelayCommand]
    private void LoadMore()
    {
        if (!HasMoreResults) return;
        AppendNextPageInternal(PageSize);
        UpdateSummaryStatus();
    }

    [RelayCommand]
    private void ShowAll()
    {
        if (!HasMoreResults) return;
        AppendNextPageInternal(_allResults.Count - DisplayedResults.Count);
        UpdateSummaryStatus();
    }

    [RelayCommand]
    public async Task OpenResultAsync(SearchResultItemDto? item)
    {
        if (_currentUser is null || item is null) return;

        SelectedResult = item;
        var outcome = _dialogService.ShowNoteReaderDialog(_currentUser, item, _lastHighlightQuery);

        if (!string.IsNullOrWhiteSpace(outcome.NavigateSectionKey))
        {
            NavigationRequested?.Invoke(outcome.NavigateSectionKey, outcome.NavigateSubSection);
            return;
        }

        if (outcome.WasEdited)
        {
            var editedSource = item.SourceType;
            var editedId = item.ItemId;
            await ExecuteSearchAsync(triggeredByDebounce: false);
            var refreshed = _allResults.FirstOrDefault(r =>
                string.Equals(r.SourceType, editedSource, StringComparison.OrdinalIgnoreCase) &&
                r.ItemId == editedId);
            if (refreshed is not null)
            {
                EnsureIndexDisplayed(_allResults.ToList().IndexOf(refreshed));
                SelectedResult = refreshed;
            }
        }
    }

    [RelayCommand]
    private Task OpenPreviousResultAsync() => NavigateSequentialAsync(-1);

    [RelayCommand]
    private Task OpenNextResultAsync() => NavigateSequentialAsync(+1);

    private async Task NavigateSequentialAsync(int delta)
    {
        if (_allResults.Count == 0) return;

        var currentIdx = GetSelectedResultIndex();
        var nextIdx = currentIdx < 0
            ? (delta > 0 ? 0 : _allResults.Count - 1)
            : (currentIdx + delta + _allResults.Count) % _allResults.Count;

        EnsureIndexDisplayed(nextIdx);
        var target = _allResults[nextIdx];
        SelectedResult = target;
        await OpenResultAsync(target);
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (_allResults.Count == 0)
        {
            _dialogService.ShowInfo("Exportar CSV", "Execute uma pesquisa com resultados antes de exportar.");
            return;
        }

        var defaultName = $"pesquisa_anotacoes_{DateTime.Now:yyyyMMdd_HHmm}.csv";
        var path = _dialogService.PickSaveCsvFile(defaultName);
        if (string.IsNullOrWhiteSpace(path)) return;

        var res = await _searchService.ExportResultsToCsvAsync(_allResults, path);
        if (res.Success)
        {
            _dialogService.ShowInfo("Exportação Concluída", res.Message);
        }
        else
        {
            _dialogService.ShowError("Erro ao Exportar CSV", res.Message);
        }
    }

    private void AppendNextPageInternal(int count)
    {
        var start = DisplayedResults.Count;
        var end = Math.Min(_allResults.Count, start + Math.Max(0, count));
        for (var i = start; i < end; i++)
        {
            DisplayedResults.Add(_allResults[i]);
        }

        DisplayedCount = DisplayedResults.Count;
    }

    private void EnsureIndexDisplayed(int targetIndex)
    {
        if (targetIndex < DisplayedResults.Count) return;
        var needed = (targetIndex + 1) - DisplayedResults.Count;
        var roundedBatches = ((needed + PageSize - 1) / PageSize) * PageSize;
        AppendNextPageInternal(roundedBatches);
        UpdateSummaryStatus();
    }

    private int GetSelectedResultIndex()
    {
        if (SelectedResult is null || _allResults.Count == 0) return -1;
        for (var i = 0; i < _allResults.Count; i++)
        {
            if (ReferenceEquals(_allResults[i], SelectedResult) ||
                (_allResults[i].ItemId == SelectedResult.ItemId &&
                 string.Equals(_allResults[i].SourceType, SelectedResult.SourceType, StringComparison.OrdinalIgnoreCase)))
            {
                return i;
            }
        }
        return -1;
    }

    private void UpdateSummaryStatus(string? interpretedMode = null)
    {
        var modeSuffix = !string.IsNullOrWhiteSpace(interpretedMode) && !string.IsNullOrWhiteSpace(Query)
            ? $"  •  {interpretedMode}"
            : string.Empty;

        if (TotalFoundCount == 0)
        {
            StatusMessage = $"Nenhuma anotação encontrada ({LastElapsedMilliseconds} ms){modeSuffix}.";
            return;
        }

        var plural = TotalFoundCount == 1 ? "anotação encontrada" : "anotações encontradas";
        StatusMessage = DisplayedCount < TotalFoundCount
            ? $"✅ {TotalFoundCount} {plural}  •  exibindo {DisplayedCount} de {TotalFoundCount}  •  {LastElapsedMilliseconds} ms{modeSuffix}"
            : $"✅ {TotalFoundCount} {plural}  •  {LastElapsedMilliseconds} ms{modeSuffix}";
    }

    private void ClearResultsState()
    {
        _allResults = [];
        _lastHighlightQuery = string.Empty;
        DisplayedResults.Clear();
        SelectedResult = null;
        TotalFoundCount = 0;
        DisplayedCount = 0;
        HasSearched = false;
        IsSearching = false;
        ErrorMessage = string.Empty;
        StatusMessage = "Digite termos, operadores (OR, %, \"frase\", -excluir) ou escolha um filtro para pesquisar.";
    }

    private bool TryParseOptionalBrDate(string? input, string fieldLabel, out string? isoDate, bool showErrors)
    {
        isoDate = null;
        var clean = (input ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return true;

        if (DateFormatterBr.TryParseBrDate(clean, out var d))
        {
            isoDate = d.ToString("yyyy-MM-dd");
            return true;
        }

        if (showErrors)
        {
            ErrorMessage = $"{fieldLabel} inválida: '{clean}'. Use o formato DD/MM/AAAA (ou atalhos H, A, O, I, F, Q, W).";
        }
        return false;
    }
}
