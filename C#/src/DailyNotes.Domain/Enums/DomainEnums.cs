namespace DailyNotes.Domain.Enums;

public enum UserRole
{
    User = 0,
    Admin = 1
}

public enum TaskStatusCode
{
    Pending = 0,
    InProgress = 1,
    Completed = 2,
    Canceled = 3
}

public enum TaskPriorityCode
{
    Low = 1,
    Medium = 2,
    High = 3,
    Urgent = 4
}

public enum ReminderTypeCode
{
    Custom = 0,
    DueDay = 1,
    Advance = 2,
    Overdue = 3
}

public enum RepeatIntervalCode
{
    None = 0,
    Daily = 1,
    Weekly = 2,
    Monthly = 3
}

public enum ConflictResolution
{
    Skip = 0,
    Replace = 1,
    Merge = 2
}

public enum SearchScope
{
    All = 0,
    Diaries = 1,
    Notes = 2
}

public enum SearchQueryMode
{
    Auto = 0,
    AllTerms = 1,
    AnyTerm = 2,
    Wildcard = 3,
    ExactPhrase = 4
}

public static class DomainEnumParser
{
    public static string ToDbValue(this UserRole role) =>
        role == UserRole.Admin ? "admin" : "user";

    public static UserRole ParseUserRole(string? raw) =>
        string.Equals(raw?.Trim(), "admin", StringComparison.OrdinalIgnoreCase)
            ? UserRole.Admin
            : UserRole.User;

    public static string NormalizeTaskStatus(string? raw) =>
        (raw ?? "pendente").Trim().ToLowerInvariant() switch
        {
            "pendente" or "notificado" => "pendente",
            "em_andamento" or "em andamento" or "andamento" => "em_andamento",
            "concluida" or "concluída" or "concluido" or "concluído" => "concluida",
            "cancelada" or "cancelado" => "cancelada",
            _ => "pendente"
        };

    public static string NormalizeTaskPriority(string? raw) =>
        (raw ?? "media").Trim().ToLowerInvariant() switch
        {
            "baixa" => "baixa",
            "media" or "média" or "normal" => "media",
            "alta" => "alta",
            "urgente" => "urgente",
            _ => "media"
        };

    public static string NormalizeRepeatInterval(string? raw) =>
        (raw ?? "none").Trim().ToLowerInvariant() switch
        {
            "daily" => "daily",
            "weekly" => "weekly",
            "monthly" => "monthly",
            _ => "none"
        };
}
