using System.Text.RegularExpressions;

namespace DailyNotes.Domain.Rules;

public static partial class UserValidator
{
    [GeneratedRegex(@"^[a-zA-Z0-9_\.]+$")]
    private static partial Regex UsernameRegex();

    public static (bool IsValid, string ErrorMessage) ValidateUsername(string? username)
    {
        var clean = (username ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean))
        {
            return (false, "O nome de usuário é obrigatório.");
        }

        if (clean.Length < 3)
        {
            return (false, "O nome de usuário deve ter pelo menos 3 caracteres.");
        }

        if (!UsernameRegex().IsMatch(clean))
        {
            return (false, "O usuário deve conter apenas letras, números, ponto (.) ou sublinhado (_).");
        }

        return (true, string.Empty);
    }

    public static (bool IsValid, string ErrorMessage) ValidatePassword(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return (false, "A senha é obrigatória.");
        }

        if (password.Length < 4)
        {
            return (false, "A senha deve ter pelo menos 4 caracteres.");
        }

        return (true, string.Empty);
    }

    public static (bool IsValid, string ErrorMessage) ValidateFullName(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
        {
            return (false, "O nome completo é obrigatório.");
        }

        return (true, string.Empty);
    }
}
