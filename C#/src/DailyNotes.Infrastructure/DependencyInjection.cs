using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Services;
using DailyNotes.Infrastructure.Backup;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Notifications;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using DailyNotes.Infrastructure.Storage;
using DailyNotes.Infrastructure.Updates;
using DailyNotes.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace DailyNotes.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IAppPaths? customPaths = null)
    {
        var paths = customPaths ?? AppPaths.CreateDefault();
        services.AddSingleton<IAppPaths>(paths);

        // Banco de Dados SQLite + Dapper
        services.AddSingleton<ISqliteConnectionFactory, SqliteConnectionFactory>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<IUserRepository, UserRepository>();
        services.AddSingleton<ISettingsRepository, SettingsRepository>();
        services.AddSingleton<IDiaryRepository, DiaryRepository>();
        services.AddSingleton<INoteRepository, NoteRepository>();
        services.AddSingleton<ISearchRepository, SearchRepository>();
        services.AddSingleton<ITaskRepository, TaskRepository>();
        services.AddSingleton<ICalendarRepository, CalendarRepository>();
        services.AddSingleton<IImportHistoryRepository, ImportHistoryRepository>();
        services.AddSingleton<ICustomDictionaryRepository, CustomDictionaryRepository>();

        // Armazenamento, Documentos, Backup Incremental, Ortografia, Toast e Updates
        services.AddSingleton<IImageService, LocalImageService>();
        services.AddSingleton<IDocumentReader, DocumentReader>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IUpdateService, UpdateService>();
        services.AddSingleton<ISpellCheckService, WindowsSpellCheckService>();
        services.AddSingleton<IWindowsNotificationService, WindowsToastNotificationService>();

        // Criptografia interoperável com Python (Argon2id/PBKDF2, HMAC-CPF, Windows DPAPI)
        services.AddSingleton<IPasswordHasher, Argon2Pbkdf2PasswordHasher>();
        services.AddSingleton<ICpfCryptoService, CpfCryptoService>();
        services.AddSingleton<ICredentialProtector, WindowsDpapiProtector>();

        return services;
    }
}
