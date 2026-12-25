using System.IO;
using DailyNotes.Application.RichEditor;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Storage;
using DailyNotes.Infrastructure.Windows;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DailyNotes.Tests.Infrastructure;

public sealed class ImageAndSpellCheckTests : IDisposable
{
    private static readonly byte[] Png1x1 = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly DatabaseInitializer _initializer;
    private readonly LocalImageService _imageService;
    private readonly CustomDictionaryRepository _dictRepo;

    public ImageAndSpellCheckTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesPhase4Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "phase4.db");

        var paths = AppPaths.ForCustomDatabase(dbPath);
        _factory = new SqliteConnectionFactory(paths);
        _initializer = new DatabaseInitializer(_factory, NullLogger<DatabaseInitializer>.Instance);
        _imageService = new LocalImageService(paths, _factory, NullLogger<LocalImageService>.Instance);
        _dictRepo = new CustomDictionaryRepository(_factory);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task LocalImageService_DeveDeduplicarSha256AutoCurarProtegerSessaoELimparOrfas()
    {
        await _initializer.InitializeAsync();

        // 1. Importa PNG válido -> verifica dimensões, SHA-256 e arquivo físico
        var r1 = await _imageService.ImportImageBytesAsync(Png1x1, "print.png");
        r1.Success.Should().BeTrue();
        r1.Value!.Width.Should().Be(1);
        r1.Value.Height.Should().Be(1);
        r1.Value.RelativePath.Should().StartWith("images/").And.EndWith(".png");

        var absPath = _imageService.ResolveAbsolutePath(r1.Value.RelativePath);
        File.Exists(absPath).Should().BeTrue();

        // Proteção anti path traversal
        _imageService.ResolveAbsolutePath("../../Windows/win.ini").Should().BeEmpty();

        // 2. Deduplicação + auto-cura se o arquivo sumir do disco
        File.Delete(absPath);
        File.Exists(absPath).Should().BeFalse();

        var r2 = await _imageService.ImportImageBytesAsync(Png1x1, "duplicada.png");
        r2.Success.Should().BeTrue();
        r2.Value!.RelativePath.Should().Be(r1.Value.RelativePath);
        File.Exists(absPath).Should().BeTrue("a auto-cura deve restaurar o arquivo físico ausente");

        // 3. Enquanto pendente na sessão ativa, CleanupUnlinkedImages NÃO deve apagar a imagem
        (await _imageService.CleanupUnlinkedImagesAsync()).Should().Be(0);
        File.Exists(absPath).Should().BeTrue();

        // 4. Após liberar pendência sem vínculo no banco, CleanupUnlinkedImages remove com segurança
        _imageService.UnregisterPendingPaths([r1.Value.RelativePath]);
        (await _imageService.CleanupUnlinkedImagesAsync()).Should().Be(1);
        File.Exists(absPath).Should().BeFalse();
    }

    [Fact]
    public async Task WindowsSpellCheckService_DeveVerificarTextoSugerirEPersistirDicionarioPersonalizado()
    {
        await _initializer.InitializeAsync();

        using var spell = new WindowsSpellCheckService(_dictRepo, NullLogger<WindowsSpellCheckService>.Instance);
        await spell.InitializeAsync();

        if (!spell.IsAvailable)
        {
            return; // Ambiente sem provedor de idioma Windows instalado
        }

        spell.ActiveLanguage.Should().NotBeNullOrWhiteSpace();

        // Palavra claramente inventada deve ser detectada como erro
        const string fakeWord = "XyzDailyNotesTesteOrtografico";
        var errorsBefore = await spell.CheckTextAsync($"Texto normal com {fakeWord} aqui.");
        errorsBefore.Should().Contain(e => e.Word == fakeWord);

        // Adiciona ao dicionário personalizado SQLite -> não deve mais ser apontada como erro
        (await spell.AddToDictionaryAsync(fakeWord)).Should().BeTrue();
        var errorsAfterAdd = await spell.CheckTextAsync($"Texto normal com {fakeWord} aqui.");
        errorsAfterAdd.Should().NotContain(e => e.Word == fakeWord);

        // Sugestões reais do Windows para erro de digitação comum
        var suggestions = await spell.GetSuggestionsAsync("anotacooes", limit: 5);
        suggestions.Should().NotBeNull();

        // Remove do dicionário -> volta a ser detectada
        (await spell.RemoveFromDictionaryAsync(fakeWord)).Should().BeTrue();
        var errorsAfterRemove = await spell.CheckTextAsync($"Texto normal com {fakeWord} aqui.");
        errorsAfterRemove.Should().Contain(e => e.Word == fakeWord);
    }
}
