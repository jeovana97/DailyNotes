using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.Services;

public interface ISettingsService
{
    Task<AppSettings> GetSettingsAsync(long userId, string? fallbackThemePreference = null, CancellationToken ct = default);
    Task<AppSettings> GetLastSavedSettingsAsync(CancellationToken ct = default);
    Task<AppSettings> SaveSettingsAsync(AppSettings settings, bool? menuRecolhidoOverride = null, CancellationToken ct = default);
    Task<OperationResult<AppSettings>> ValidateAndSaveSettingsAsync(AppSettings settings, bool? menuRecolhidoOverride = null, CancellationToken ct = default);
    Task SaveSidebarCollapsedAsync(long userId, bool collapsed, CancellationToken ct = default);
    Task<AppSettings> ResetToDefaultsAsync(long userId, bool keepProfilePhoto = true, CancellationToken ct = default);
}

public sealed class SettingsService : ISettingsService
{
    private readonly ISettingsRepository _settingsRepo;
    private readonly IUserRepository _userRepo;
    private readonly IProfilePhotoValidator? _photoValidator;

    public SettingsService(
        ISettingsRepository settingsRepo,
        IUserRepository userRepo,
        IProfilePhotoValidator? photoValidator = null)
    {
        _settingsRepo = settingsRepo;
        _userRepo = userRepo;
        _photoValidator = photoValidator;
    }

    public async Task<AppSettings> GetSettingsAsync(long userId, string? fallbackThemePreference = null, CancellationToken ct = default)
    {
        var existing = await _settingsRepo.GetByUserIdAsync(userId, ct);
        if (existing is not null)
        {
            return existing.Sanitize();
        }

        var defaultTheme = string.Equals(fallbackThemePreference, "dark", StringComparison.OrdinalIgnoreCase)
            ? "escuro"
            : "claro";
        return AppSettings.CreateDefault(userId, defaultTheme);
    }

    public async Task<AppSettings> GetLastSavedSettingsAsync(CancellationToken ct = default)
    {
        var last = await _settingsRepo.GetLastSavedAsync(ct);
        return last is not null ? last.Sanitize() : AppSettings.CreateDefault(0, "claro");
    }

    public async Task<AppSettings> SaveSettingsAsync(AppSettings settings, bool? menuRecolhidoOverride = null, CancellationToken ct = default)
    {
        var copy = settings.Clone();
        if (menuRecolhidoOverride.HasValue)
        {
            copy.MenuRecolhido = menuRecolhidoOverride.Value;
        }
        else
        {
            var existing = await _settingsRepo.GetByUserIdAsync(copy.UserId, ct);
            if (existing is not null)
            {
                copy.MenuRecolhido = existing.MenuRecolhido;
            }
        }

        copy.Sanitize();
        var now = DateFormatterBr.CurrentTimestamp();
        copy.DataAlteracao = now;

        await _settingsRepo.UpsertAsync(copy, ct);
        await _userRepo.UpdateThemePreferenceAsync(copy.UserId, copy.AppearanceMode, now, ct);

        return copy;
    }

    public async Task<OperationResult<AppSettings>> ValidateAndSaveSettingsAsync(
        AppSettings settings,
        bool? menuRecolhidoOverride = null,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(settings.FotoPerfil) && _photoValidator is not null)
        {
            var validation = _photoValidator.ValidatePhotoPath(settings.FotoPerfil);
            if (!validation.Success)
            {
                return OperationResult<AppSettings>.Fail(validation.Message);
            }
        }

        var saved = await SaveSettingsAsync(settings, menuRecolhidoOverride, ct);
        return OperationResult<AppSettings>.Ok(saved, "Configurações salvas com sucesso!");
    }

    public Task SaveSidebarCollapsedAsync(long userId, bool collapsed, CancellationToken ct = default) =>
        _settingsRepo.SaveSidebarCollapsedAsync(userId, collapsed, DateFormatterBr.CurrentTimestamp(), ct);

    public async Task<AppSettings> ResetToDefaultsAsync(long userId, bool keepProfilePhoto = true, CancellationToken ct = default)
    {
        var current = await _settingsRepo.GetByUserIdAsync(userId, ct);
        var reset = AppSettings.CreateDefault(userId, "claro");
        if (keepProfilePhoto && current is not null)
        {
            reset.FotoPerfil = current.FotoPerfil;
        }

        if (current is not null)
        {
            reset.MenuRecolhido = current.MenuRecolhido;
        }

        return await SaveSettingsAsync(reset, reset.MenuRecolhido, ct);
    }
}
