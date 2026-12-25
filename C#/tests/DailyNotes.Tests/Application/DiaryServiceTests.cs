using System.IO;
using DailyNotes.Application.Services;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using Dapper;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DailyNotes.Tests.Application;

public sealed class DiaryServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly DatabaseInitializer _initializer;
    private readonly AuthenticationService _authService;
    private readonly DiaryService _diaryService;

    public DiaryServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesDiaryTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "diary_test.db");

        var paths = AppPaths.ForCustomDatabase(dbPath);
        _factory = new SqliteConnectionFactory(paths);
        _initializer = new DatabaseInitializer(_factory, NullLogger<DatabaseInitializer>.Instance);

        var userRepo = new UserRepository(_factory);
        var hasher = new Argon2Pbkdf2PasswordHasher();
        _authService = new AuthenticationService(
            userRepo,
            hasher,
            new CpfCryptoService(hasher),
            new WindowsDpapiProtector(),
            NullLogger<AuthenticationService>.Instance);

        _diaryService = new DiaryService(new DiaryRepository(_factory), NullLogger<DiaryService>.Instance);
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
    public async Task DiaryService_CrudUpsertPermissoesDatasAdjacentesFts5EExportacaoTxt()
    {
        await _initializer.InitializeAsync();

        var admin = (await _authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;
        var common = (await _authService.RegisterUserAsync("maria", "Maria Souza", "1234")).Value!;

        // 1. Salva 3 dias para Maria
        const string fmt = """{"font_family":"Consolas","font_size":14,"spans":[{"tag":"bold","start":"1.0","end":"1.6"}]}""";
        var s1 = await _diaryService.SaveEntryAsync(common, common.Id, "2026-12-10", "Reunião inicial", fmt);
        s1.Success.Should().BeTrue();
        s1.Value!.ContentNormalized.Should().Be("reuniao inicial");
        s1.Value.FormattingJson.Should().Be(fmt);

        // Upsert com formattingJson = null deve preservar a formatação existente
        var s1Updated = await _diaryService.SaveEntryAsync(common, common.Id, "2026-12-10", "Reunião inicial atualizada", formattingJson: null);
        s1Updated.Success.Should().BeTrue();
        s1Updated.Value!.FormattingJson.Should().Be(fmt);

        await _diaryService.SaveEntryAsync(common, common.Id, "2026-12-15", "Dia intermediário");
        await _diaryService.SaveEntryAsync(common, common.Id, "2026-12-18", "Fechamento da semana");

        // 2. Datas adjacentes
        var (prev, next) = await _diaryService.GetAdjacentDatesAsync(common, common.Id, "2026-12-15");
        prev.Should().Be("2026-12-10");
        next.Should().Be("2026-12-18");

        // 3. FTS5 Trigram atualizado automaticamente pelos triggers SQLite
        await using (var conn = await _factory.OpenConnectionAsync())
        {
            var hits = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM diaries_fts_trigram WHERE diaries_fts_trigram MATCH '\"reuniao\"'");
            hits.Should().Be(1);
        }

        // 4. Isolamento de permissões: Maria não acessa diário do Admin; Admin com CanViewAllDiaries acessa Maria
        var denied = await _diaryService.SaveEntryAsync(common, admin.Id, "2026-12-18", "Tentativa indevida");
        denied.Success.Should().BeFalse();

        var adminReadingMaria = await _diaryService.GetEntryByDateAsync(admin, common.Id, "2026-12-18");
        adminReadingMaria.Should().NotBeNull();
        adminReadingMaria!.Content.Should().Be("Fechamento da semana");

        // 5. Exportação para TXT UTF-8
        var exportPath = Path.Combine(_tempDir, "18 12 2026.txt");
        var exp = await _diaryService.ExportEntryToTxtAsync(adminReadingMaria, exportPath);
        exp.Success.Should().BeTrue();
        File.Exists(exportPath).Should().BeTrue();
        var txt = await File.ReadAllTextAsync(exportPath);
        txt.Should().Contain("18/12/2026").And.Contain("Fechamento da semana");
    }
}
