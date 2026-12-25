using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Desktop.ViewModels;

public sealed class UserRowViewModel
{
    public User Model { get; }
    public bool CanDelete { get; }

    public long Id => Model.Id;
    public string UsernameDisplay => $"@{Model.Username}";
    public string FullName => Model.FullName;
    public string Initials => Model.Initials;
    public bool IsAdmin => Model.IsAdmin;
    public bool IsActive => Model.IsActive;
    public bool CanViewAllDiaries => Model.CanViewOtherDiaries;
    public string RoleBadge => Model.IsAdmin ? "🛡️ Administrador" : "👤 Usuário";
    public string StatusBadge => Model.IsActive ? "🟢 Ativo" : "⚪ Desativado";
    public string CpfStatusText => Model.HasCpf
        ? $"CPF: {Model.MaskedCpf}"
        : (Model.IsAdmin ? "⚠️ CPF obrigatório pendente" : "CPF não cadastrado");

    public UserRowViewModel(User model, long currentUserId)
    {
        Model = model;
        CanDelete = model.Id != currentUserId;
    }
}

public sealed partial class UsersViewModel : ViewModelBase
{
    private readonly IAuthenticationService _authService;
    private readonly IDialogService _dialogService;

    private User? _currentUser;
    private List<User> _allUsers = [];

    [ObservableProperty]
    private string _searchFilter = string.Empty;

    [ObservableProperty]
    private int _totalUsersCount;

    public ObservableCollection<UserRowViewModel> FilteredUsers { get; } = [];

    public UsersViewModel(IAuthenticationService authService, IDialogService dialogService)
    {
        _authService = authService;
        _dialogService = dialogService;
    }

    public async Task LoadAsync(User currentUser)
    {
        _currentUser = currentUser;
        await RefreshAsync();
    }

    partial void OnSearchFilterChanged(string value) => ApplyFilter();

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_currentUser is null || !_currentUser.IsAdmin)
        {
            FilteredUsers.Clear();
            TotalUsersCount = 0;
            return;
        }

        ClearMessages();
        IsBusy = true;
        try
        {
            var list = await _authService.ListUsersAsync(_currentUser);
            _allUsers = list.ToList();
            TotalUsersCount = _allUsers.Count;
            ApplyFilter();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyFilter()
    {
        FilteredUsers.Clear();
        if (_currentUser is null) return;

        var q = (SearchFilter ?? string.Empty).Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allUsers
            : _allUsers.Where(u =>
                u.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                u.Username.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                u.RoleDisplay.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var u in filtered)
        {
            FilteredUsers.Add(new UserRowViewModel(u, _currentUser.Id));
        }
    }

    [RelayCommand]
    private async Task CreateUserAsync()
    {
        if (_currentUser is null) return;
        if (await _dialogService.ShowCreateUserDialogAsync(_currentUser))
        {
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task EditUserAsync(UserRowViewModel? row)
    {
        if (_currentUser is null || row is null) return;
        if (await _dialogService.ShowEditUserDialogAsync(_currentUser, row.Model))
        {
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task ResetPasswordAsync(UserRowViewModel? row)
    {
        if (_currentUser is null || row is null) return;
        await _dialogService.ShowResetPasswordDialogAsync(_currentUser, row.Model);
    }

    [RelayCommand]
    private async Task DeleteUserAsync(UserRowViewModel? row)
    {
        if (_currentUser is null || row is null || !row.CanDelete) return;

        var confirmed = _dialogService.AskConfirmation(
            "Confirmar Exclusão",
            $"Deseja realmente excluir o usuário '{row.FullName}' (@{row.Model.Username})?\n\nTodas as anotações, pastas e tarefas vinculadas a esta conta serão removidas permanentemente.");

        if (!confirmed) return;

        var result = await _authService.DeleteUserAsync(_currentUser, row.Id);
        if (result.Success)
        {
            StatusMessage = result.Message;
            await RefreshAsync();
        }
        else
        {
            _dialogService.ShowError("Erro ao Excluir", result.Message);
        }
    }
}
