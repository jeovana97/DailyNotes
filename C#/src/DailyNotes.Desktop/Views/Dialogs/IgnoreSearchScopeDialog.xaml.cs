using System.Windows;

namespace DailyNotes.Desktop.Views.Dialogs;

public enum IgnoreSearchScopeChoice
{
    Cancel = 0,
    OnlyFolder = 1,
    IncludeSubfolders = 2
}

public partial class IgnoreSearchScopeDialog : Window
{
    public IgnoreSearchScopeChoice Choice { get; private set; } = IgnoreSearchScopeChoice.Cancel;

    public IgnoreSearchScopeDialog(string folderName, int subfolderCount, bool targetIgnoreState)
    {
        InitializeComponent();
        TxtTitle.Text = targetIgnoreState ? "🚫 Ignorar Pasta na Pesquisa" : "✅ Reexibir Pasta na Pesquisa";
        TxtBody.Text = targetIgnoreState
            ? $"A pasta \"{folderName}\" possui {subfolderCount} subpasta(s).\n\nDeseja ocultar na Pesquisa Avançada apenas as notas diretas desta pasta ou também todas as suas subpastas?"
            : $"A pasta \"{folderName}\" possui {subfolderCount} subpasta(s).\n\nDeseja incluir novamente na Pesquisa Avançada apenas esta pasta ou também todas as suas subpastas?";
    }

    private void BtnOnlyFolder_Click(object sender, RoutedEventArgs e)
    {
        Choice = IgnoreSearchScopeChoice.OnlyFolder;
        DialogResult = true;
        Close();
    }

    private void BtnIncludeSubfolders_Click(object sender, RoutedEventArgs e)
    {
        Choice = IgnoreSearchScopeChoice.IncludeSubfolders;
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        Choice = IgnoreSearchScopeChoice.Cancel;
        DialogResult = false;
        Close();
    }
}
