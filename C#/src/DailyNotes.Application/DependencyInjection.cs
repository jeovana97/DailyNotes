using DailyNotes.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DailyNotes.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton<IAuthenticationService, AuthenticationService>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IDiaryService, DiaryService>();
        services.AddSingleton<INoteService, NoteService>();
        services.AddSingleton<ISearchService, SearchService>();
        services.AddSingleton<ITaskService, TaskService>();
        services.AddSingleton<ITaskReminderService, TaskReminderService>();
        services.AddSingleton<ICalendarService, CalendarService>();
        services.AddSingleton<IImportService, ImportService>();
        return services;
    }
}
