namespace DailyNotes.Desktop.ViewModels;

public sealed class ModulePlaceholderViewModel : ViewModelBase
{
    public string Icon { get; }
    public string Title { get; }
    public string PhaseLabel { get; }
    public string Description { get; }
    public string DatabaseStatus { get; }

    public ModulePlaceholderViewModel(
        string icon,
        string title,
        string phaseLabel,
        string description,
        string databaseStatus)
    {
        Icon = icon;
        Title = title;
        PhaseLabel = phaseLabel;
        Description = description;
        DatabaseStatus = databaseStatus;
    }
}
