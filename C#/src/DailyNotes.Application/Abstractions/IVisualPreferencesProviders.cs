using DailyNotes.Application.Common;

namespace DailyNotes.Application.Abstractions;

/// <summary>
/// Fornece a lista de famílias tipográficas instaladas no Windows (priorizando fontes principais).
/// </summary>
public interface ISystemFontsProvider
{
    IReadOnlyList<string> GetInstalledFontFamilies();
}

/// <summary>
/// Valida arquivos de foto de perfil (JPG, JPEG, PNG existentes e íntegros, sem duplicação).
/// </summary>
public interface IProfilePhotoValidator
{
    OperationResult ValidatePhotoPath(string? filePath);
}
