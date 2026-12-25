using System.Windows;
using System.Windows.Controls;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class ShortcutsDialog : Window
{
    private sealed record ShortcutEntry(string Keys, string Description, string Category);

    private static readonly ShortcutEntry[] AllShortcuts =
    [
        // Editor Rico
        new("Ctrl + S", "Salvar imediatamente a anotação do Diário ou Nota aberta", "Editor Rico"),
        new("Ctrl + B", "Aplicar ou remover Negrito na seleção", "Editor Rico"),
        new("Ctrl + I", "Aplicar ou remover Itálico na seleção", "Editor Rico"),
        new("Ctrl + U", "Aplicar ou remover Sublinhado na seleção", "Editor Rico"),
        new("Ctrl + Z", "Desfazer última alteração (histórico de 120 estados)", "Editor Rico"),
        new("Ctrl + Y", "Refazer alteração desfeita", "Editor Rico"),
        new("Ctrl + Shift + Z", "Alternativa para Refazer alteração", "Editor Rico"),
        new("Ctrl + C", "Copiar seleção em multi-formato (Word RTF, HTML Base64, Imagem e Texto)", "Editor Rico"),
        new("Ctrl + X", "Recortar seleção preservando formatação rica e imagens", "Editor Rico"),
        new("Ctrl + V", "Colar texto limpo, printscreen, arquivos de imagem ou conteúdo entre notas", "Editor Rico"),
        new("F5", "Inserir data e hora atual no cursor (DD/MM/AAAA HH:mm)", "Editor Rico"),
        new("Ctrl + Espaço", "Abrir assistente inteligente (ortografia, dicionário, palavras da nota e frases)", "Editor Rico"),
        new("Clique Direito", "Menu de contexto com sugestões ortográficas, adicionar ao dicionário e ações da imagem", "Editor Rico"),

        // Listas Multiníveis e SQL
        new("Tab", "Avançar nível de recuo em listas numeradas/marcadores (até 6 níveis)", "Listas & SQL"),
        new("Shift + Tab", "Recuar nível em listas numeradas/marcadores", "Listas & SQL"),
        new("Enter (em lista)", "Continuar próximo item da lista ou sair da lista em item vazio", "Listas & SQL"),
        new("Shift + Enter", "Quebrar linha dentro do bloco sem iniciar novo marcador", "Listas & SQL"),
        new("Backspace", "Recuar nível ou remover marcador no início do texto do item", "Listas & SQL"),
        new("Enter (em SQL)", "Auto-indentação contextual de cláusulas SQL Oracle (2º Enter volta à coluna 0)", "Listas & SQL"),

        // Pesquisa & Leitura
        new("Ctrl + F", "Abrir barra de localização interna dentro da nota ou leitor", "Pesquisa & Leitura"),
        new("F3", "Saltar para a próxima ocorrência encontrada", "Pesquisa & Leitura"),
        new("Shift + F3", "Voltar para a ocorrência anterior encontrada", "Pesquisa & Leitura"),
        new("Esc", "Fechar popup Ctrl+Space, barra Ctrl+F ou diálogo Somente Leitura", "Pesquisa & Leitura"),

        // Atalhos rápidos em campos de Data (DD/MM/AAAA)
        new("H", "Preencher data de Hoje no campo de data focado", "Campos de Data"),
        new("A", "Preencher data de Amanhã no campo de data focado", "Campos de Data"),
        new("O", "Preencher data de Ontem no campo de data focado", "Campos de Data"),
        new("I", "Preencher Início do mês atual (01/MM/AAAA)", "Campos de Data"),
        new("F", "Preencher Fim do mês atual (último dia/MM/AAAA)", "Campos de Data"),
        new("Q", "Preencher Início do ano atual (01/01/AAAA)", "Campos de Data"),
        new("W", "Preencher Fim do ano atual (31/12/AAAA)", "Campos de Data")
    ];

    public ShortcutsDialog()
    {
        InitializeComponent();
        ApplyFilter();
    }

    private void TxtFilter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var q = TextNormalizer.NormalizeText(TxtFilter.Text);
        var list = string.IsNullOrEmpty(q)
            ? AllShortcuts
            : AllShortcuts.Where(s =>
                TextNormalizer.NormalizeText(s.Keys).Contains(q, StringComparison.Ordinal) ||
                TextNormalizer.NormalizeText(s.Description).Contains(q, StringComparison.Ordinal) ||
                TextNormalizer.NormalizeText(s.Category).Contains(q, StringComparison.Ordinal)).ToArray();

        ListShortcuts.ItemsSource = list;
        TxtTotal.Text = $"Exibindo {list.Length} de {AllShortcuts.Length} atalhos";
    }
}
