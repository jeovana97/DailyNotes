namespace DailyNotes.Domain.Entities;

/// <summary>
/// Entidade de usuário mapeada exatamente à tabela <c>users</c> do SQLite.
/// Nunca armazena CPF em texto puro (apenas hash Argon2id/PBKDF2, digest HMAC-SHA256 e 2 últimos dígitos).
/// </summary>
public sealed class User
{
    public long Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string? CpfHash { get; set; }
    public string? CpfLookupDigest { get; set; }
    public string CpfLast2 { get; set; } = string.Empty;
    public string Role { get; set; } = "user"; // "admin" ou "user"
    public bool CanViewAllDiaries { get; set; }
    public bool IsActive { get; set; } = true;
    public string ThemePreference { get; set; } = "dark"; // "dark" ou "light"
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;

    public bool IsAdmin => string.Equals(Role, "admin", StringComparison.OrdinalIgnoreCase);

    public bool HasCpf => !string.IsNullOrWhiteSpace(CpfHash);

    public string MaskedCpf =>
        HasCpf && CpfLast2.Trim().Length == 2
            ? $"•••.•••.•••-{CpfLast2.Trim()}"
            : string.Empty;

    /// <summary>
    /// Somente administradores explicitamente autorizados podem consultar diários de outros usuários.
    /// </summary>
    public bool CanViewOtherDiaries => IsAdmin && CanViewAllDiaries;

    public string RoleDisplay => IsAdmin ? "Administrador" : "Usuário";

    /// <summary>
    /// Extrai iniciais para o avatar padrão (1ª letra do 1º e último nome; ou 2 primeiras letras se palavra única).
    /// </summary>
    public string Initials
    {
        get
        {
            var source = string.IsNullOrWhiteSpace(FullName) ? Username : FullName;
            var parts = source.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return "U";
            }

            if (parts.Length == 1)
            {
                var word = parts[0];
                return word.Length >= 2
                    ? word[..2].ToUpperInvariant()
                    : word[..1].ToUpperInvariant();
            }

            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
        }
    }
}
