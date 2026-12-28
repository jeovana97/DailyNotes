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

public sealed record ConflictOptionDto(ConflictResolution Policy, string Label)
{
    public override string ToString() => Label;
}

public sealed record ImportLogRowViewModel(
    string StatusIcon,
    string StatusColorHex,
    string Filename,
    string TargetDescription,
    string Message);

public sealed partial class ImportViewModel : ViewModelBase
{
    private readonly IImportService _importService;
    private readonly INoteService _noteService;
    private readonly IDialogService _dialogService;

    private User? _currentUser;
    private CancellationTokenSource? _importCts;
    private long? _lastImportedFolderId;
    private long? _lastImportedNoteId;

    public event Action<string, string?>? NavigationRequested;
    public event Action<bool, long?, long?>? ImportCompleted;

    public IReadOnlyList<ConflictOptionDto> ConflictOptions { get; } =
    [
        new(ConflictResolution.Skip, "Ignorar arquivos que já existem"),
        new(ConflictResolution.Merge, "Mesclar com separador datado"),
        new(ConflictResolution.Replace, "Substituir o conteúdo existente")
    ];

    public ObservableCollection<FolderOptionDto> FolderOptions { get; } = [];
    public ObservableCollection<ImportLogRowViewModel> LogItems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiaryDestination))]
    [NotifyPropertyChangedFor(nameof(SupportedExtensionsHint))]
    private bool _isNotesDestination = true;

    public bool IsDiaryDestination
    {
        get => !IsNotesDestination;
        set
        {
            if (IsNotesDestination == value) IsNotesDestination = !value;
        }
    }

    public string SupportedExtensionsHint => IsNotesDestination
        ? "Formatos aceitos para Notas & Pastas: .txt, .docx, .doc, .sql, .xml e .bat (o nome do arquivo vira o título da nota)."
        : "Formatos aceitos para Diário: .txt, .docx e .doc com data no nome (ex.: '01 10 2026.txt' ou '2026-10-01.docx').";

    [ObservableProperty] private FolderOptionDto? _selectedFolderOption;
    [ObservableProperty] private ConflictOptionDto _selectedConflictOption;
    [ObservableProperty] private string _explicitDiaryDateBr = string.Empty;

    [ObservableProperty] private string _lastImportSummary = "Nenhum arquivo importado registrado ainda.";
    [ObservableProperty] private int _totalImportsHistoryCount;

    [ObservableProperty] private bool _isImporting;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _progressLabel = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResultSummary))]
    private int _lastBatchTotal;

    [ObservableProperty] private int _lastBatchImported;
    [ObservableProperty] private int _lastBatchSkipped;
    [ObservableProperty] private int _lastBatchErrors;

    public bool HasResultSummary => LastBatchTotal > 0;

    public ImportViewModel(
        IImportService importService,
        INoteService noteService,
        IDialogService dialogService)
    {
        _importService = importService;
        _noteService = noteService;
        _dialogService = dialogService;
        _selectedConflictOption = ConflictOptions[0];
    }

    public async Task ActivateAsync(User currentUser)
    {
        _currentUser = currentUser;
        await ReloadFoldersAndHistoryAsync();
    }

    private async Task ReloadFoldersAndHistoryAsync()
    {
        if (_currentUser is null) return;

        var foldersTask = _noteService.GetFolderTreeOptionsAsync(_currentUser.Id);
        var lastTask = _importService.GetLastImportAsync(_currentUser.Id);
        var countTask = _importService.CountImportsAsync(_currentUser.Id);

        await Task.WhenAll(foldersTask, lastTask, countTask);

        var hadPrevSelection = SelectedFolderOption is not null;
        var prevFolderId = SelectedFolderOption?.FolderId;

        FolderOptions.Clear();
        var options = foldersTask.Result;
        if (!options.Any(o => !o.FolderId.HasValue))
        {
            FolderOptions.Add(new FolderOptionDto(null, "📁 Sem pasta (Raiz)", "Raiz", 0, false));
        }

        foreach (var opt in options)
        {
            FolderOptions.Add(opt);
        }

        SelectedFolderOption = hadPrevSelection
            ? (FolderOptions.FirstOrDefault(o => o.FolderId == prevFolderId) ?? FolderOptions.FirstOrDefault())
            : FolderOptions.FirstOrDefault();
        TotalImportsHistoryCount = countTask.Result;

        var last = lastTask.Result;
        if (last is null)
        {
            LastImportSummary = "Nenhuma importação registrada ainda para este usuário.";
        }
        else if (string.Equals(last.TargetType, "diary", StringComparison.OrdinalIgnoreCase))
        {
            LastImportSummary = $"📄 {last.Filename}  →  📔 Diário ({last.DateBr})  •  em {last.ImportedAt}";
        }
        else
        {
            LastImportSummary = $"📄 {last.Filename}  →  📁 {last.FolderName}  •  em {last.ImportedAt}";
        }
    }

    [RelayCommand]
    private void SelectDestination(string destKey)
    {
        IsNotesDestination = !string.Equals(destKey, "diary", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private async Task ImportFilesAsync()
    {
        if (_currentUser is null || IsImporting) return;

        var files = _dialogService.PickImportFiles(forNotes: IsNotesDestination);
        if (files.Length == 0) return;

        string? explicitIso = null;
        if (IsDiaryDestination && files.Length == 1 && !string.IsNullOrWhiteSpace(ExplicitDiaryDateBr))
        {
            if (!DateFormatterBr.TryParseBrDate(ExplicitDiaryDateBr.Trim(), out var d))
            {
                _dialogService.ShowError("Data Inválida", "A data manual informada é inválida. Use o formato DD/MM/AAAA.");
                return;
            }
            explicitIso = d.ToString("yyyy-MM-dd");
        }

        var targetFolderId = SelectedFolderOption?.FolderId;
        var targetFolderPath = SelectedFolderOption?.FullPath ?? "Raiz (Sem pasta)";
        var conflictPolicy = SelectedConflictOption.Policy;
        var isNotes = IsNotesDestination;

        await RunImportBatchAsync(isNotes, targetFolderId, async (progress, ct) =>
        {
            var details = new List<ImportItemResultDto>(files.Length);
            int imported = 0, skipped = 0, errors = 0;
            long? lastNoteId = null;

            for (var i = 0; i < files.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var fp = files[i];
                progress.Report(new ImportProgressDto(i + 1, files.Length, System.IO.Path.GetFileName(fp)));

                var res = isNotes
                    ? await _importService.ImportNoteFileAsync(_currentUser, fp, targetFolderId, conflictPolicy, ct)
                    : await _importService.ImportDiaryFileAsync(_currentUser, fp, conflictPolicy, files.Length == 1 ? explicitIso : null, ct);

                details.Add(res);
                switch (res.Status)
                {
                    case "imported":
                        imported++;
                        if (res.NoteId.HasValue) lastNoteId = res.NoteId;
                        break;
                    case "skipped": skipped++; break;
                    default: errors++; break;
                }
            }

            return new ImportBatchResultDto(files.Length, imported, skipped, errors,
                isNotes ? targetFolderPath : "Diário", lastNoteId, details);
        });
    }

    [RelayCommand]
    private async Task ImportFolderAsync()
    {
        if (_currentUser is null || IsImporting) return;

        var folder = _dialogService.PickFolder(IsNotesDestination
            ? "Selecione a pasta com documentos para importar em Notas & Pastas"
            : "Selecione a pasta com arquivos datados para importar no Diário");
        if (string.IsNullOrWhiteSpace(folder)) return;

        var targetFolderId = SelectedFolderOption?.FolderId;
        var conflictPolicy = SelectedConflictOption.Policy;
        var isNotes = IsNotesDestination;

        await RunImportBatchAsync(isNotes, targetFolderId, (progress, ct) => isNotes
            ? _importService.ImportFolderToNotesAsync(_currentUser, folder, targetFolderId, conflictPolicy, progress, ct)
            : _importService.ImportFolderToDiaryAsync(_currentUser, folder, conflictPolicy, progress, ct));
    }

    [RelayCommand]
    private void CancelImport()
    {
        _importCts?.Cancel();
    }

    [RelayCommand]
    private void OpenDestinationModule()
    {
        if (IsNotesDestination)
        {
            string? subSection = null;
            if (LastBatchImported == 1 && _lastImportedNoteId.HasValue)
            {
                subSection = _lastImportedNoteId.Value.ToString();
            }
            else if (_lastImportedFolderId.HasValue)
            {
                subSection = $"folder:{_lastImportedFolderId.Value}";
            }

            NavigationRequested?.Invoke("notes", subSection);
            return;
        }

        NavigationRequested?.Invoke("diary", null);
    }

    private async Task RunImportBatchAsync(
        bool isNotesDestination,
        long? targetFolderId,
        Func<IProgress<ImportProgressDto>, CancellationToken, Task<ImportBatchResultDto>> work)
    {
        _importCts?.Cancel();
        _importCts?.Dispose();
        _importCts = new CancellationTokenSource();

        IsImporting = true;
        ProgressPercent = 0;
        ProgressLabel = "Preparando importação...";
        LogItems.Clear();

        var progress = new Progress<ImportProgressDto>(p =>
        {
            ProgressPercent = p.TotalFiles > 0 ? (double)p.CurrentIndex / p.TotalFiles * 100.0 : 0;
            ProgressLabel = $"Processando {p.CurrentIndex} de {p.TotalFiles}: {p.CurrentFilename}";
        });

        try
        {
            var result = await work(progress, _importCts.Token);

            LastBatchTotal = result.Total;
            LastBatchImported = result.Imported;
            LastBatchSkipped = result.Skipped;
            LastBatchErrors = result.Errors;

            if (isNotesDestination)
            {
                _lastImportedFolderId = targetFolderId;
                _lastImportedNoteId = result.LastNoteId;
            }
            else
            {
                _lastImportedFolderId = null;
                _lastImportedNoteId = null;
            }

            foreach (var d in result.Details)
            {
                var (icon, hex) = d.Status switch
                {
                    "imported" => ("✅", "#059669"),
                    "skipped" => ("⏭️", "#D97706"),
                    _ => ("❌", "#DC2626")
                };
                LogItems.Add(new ImportLogRowViewModel(icon, hex, d.Filename, d.TargetDescription, d.Message));
            }

            ProgressPercent = 100;
            ProgressLabel = result.Total == 0
                ? "Nenhum arquivo suportado encontrado na pasta selecionada."
                : $"Concluído: {result.Imported} importado(s), {result.Skipped} ignorado(s), {result.Errors} erro(s).";

            await ReloadFoldersAndHistoryAsync();

            if (result.Imported > 0)
            {
                ImportCompleted?.Invoke(isNotesDestination, targetFolderId, result.LastNoteId);
            }
        }
        catch (OperationCanceledException)
        {
            ProgressLabel = "Importação cancelada pelo usuário.";
        }
        catch (Exception ex)
        {
            _dialogService.ShowError("Erro na Importação", ex.Message);
            ProgressLabel = $"Falha: {ex.Message}";
        }
        finally
        {
            IsImporting = false;
        }
    }
}
