using System.Windows;

namespace DailyNotes.Desktop.Views.Dialogs;

public enum UnsavedChangesChoice
{
    Cancel = 0,
    Discard = 1,
    Save = 2
}

public partial class UnsavedChangesDialog : Window
{
    public UnsavedChangesChoice Choice { get; private set; } = UnsavedChangesChoice.Cancel;

    public UnsavedChangesDialog(string message)
    {
        InitializeComponent();
        TxtMessage.Text = message;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        Choice = UnsavedChangesChoice.Save;
        DialogResult = true;
        Close();
    }

    private void BtnDiscard_Click(object sender, RoutedEventArgs e)
    {
        Choice = UnsavedChangesChoice.Discard;
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        Choice = UnsavedChangesChoice.Cancel;
        DialogResult = false;
        Close();
    }
}
