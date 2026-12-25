using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class CustomDictionaryDialog : Window
{
    private sealed record WordRow(string Word, string CreatedAtBr);

    private readonly ICustomDictionaryRepository _dictRepo;
    private readonly ISpellCheckService _spellService;
    private List<WordRow> _allWords = [];

    public CustomDictionaryDialog(ICustomDictionaryRepository dictRepo, ISpellCheckService spellService)
    {
        InitializeComponent();
        _dictRepo = dictRepo;
        _spellService = spellService;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await ReloadWordsAsync();
        TxtNewWord.Focus();
    }

    private async Task ReloadWordsAsync()
    {
        var list = await _dictRepo.ListAllAsync();
        _allWords = list.Select(w => new WordRow(
            w.Word,
            string.IsNullOrWhiteSpace(w.CreatedAt) ? string.Empty : $"Adicionada em {DateFormatterBr.FormatTimestampBr(w.CreatedAt)}"))
            .OrderBy(w => w.Word, StringComparer.OrdinalIgnoreCase)
            .ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = TextNormalizer.NormalizeText(TxtFilter.Text);
        var filtered = string.IsNullOrEmpty(q)
            ? _allWords
            : _allWords.Where(w => TextNormalizer.NormalizeText(w.Word).Contains(q, StringComparison.Ordinal)).ToList();

        LstWords.ItemsSource = filtered;
        TxtCount.Text = $"{filtered.Count} de {_allWords.Count} palavra(s)";
    }

    private void TxtFilter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void TxtNewWord_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            BtnAdd_Click(sender, e);
            e.Handled = true;
        }
    }

    private async void BtnAdd_Click(object sender, RoutedEventArgs e)
    {
        var word = (TxtNewWord.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(word) || word.Contains(' '))
        {
            TxtStatus.Text = "⚠️ Informe uma única palavra válida (sem espaços).";
            return;
        }

        var ok = await _spellService.AddToDictionaryAsync(word);
        if (ok)
        {
            TxtNewWord.Clear();
            TxtStatus.Text = $"🟢 Palavra '{word}' adicionada ao dicionário.";
            await ReloadWordsAsync();
        }
        else
        {
            TxtStatus.Text = $"ℹ️ A palavra '{word}' já estava cadastrada.";
        }
        TxtNewWord.Focus();
    }

    private async void BtnRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string word }) return;

        var ok = await _spellService.RemoveFromDictionaryAsync(word);
        if (ok)
        {
            TxtStatus.Text = $"🗑️ Palavra '{word}' removida do dicionário.";
            await ReloadWordsAsync();
        }
    }
}
