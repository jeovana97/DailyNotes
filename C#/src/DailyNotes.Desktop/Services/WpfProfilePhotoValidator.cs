using System.IO;
using System.Windows.Media.Imaging;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;

namespace DailyNotes.Desktop.Services;

/// <summary>
/// Valida arquivos de foto de perfil (JPG, JPEG, PNG existentes e decodificáveis via WIC),
/// mantendo apenas o caminho original sem duplicar arquivos em disco.
/// </summary>
public sealed class WpfProfilePhotoValidator : IProfilePhotoValidator
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png"
    };

    public OperationResult ValidatePhotoPath(string? filePath)
    {
        var clean = (filePath ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean))
        {
            return OperationResult.Ok();
        }

        if (!File.Exists(clean))
        {
            return OperationResult.Fail("O arquivo de foto de perfil informado não foi encontrado.");
        }

        var ext = Path.GetExtension(clean);
        if (!AllowedExtensions.Contains(ext))
        {
            return OperationResult.Fail("Formato de imagem não suportado. Selecione um arquivo JPG, JPEG ou PNG.");
        }

        try
        {
            using var stream = File.OpenRead(clean);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count == 0 || decoder.Frames[0].PixelWidth <= 0 || decoder.Frames[0].PixelHeight <= 0)
            {
                return OperationResult.Fail("A imagem selecionada está vazia ou corrompida.");
            }

            return OperationResult.Ok("Foto de perfil validada com sucesso.");
        }
        catch
        {
            return OperationResult.Fail("Não foi possível abrir a imagem selecionada. Verifique se o arquivo é um JPG ou PNG válido.");
        }
    }
}
