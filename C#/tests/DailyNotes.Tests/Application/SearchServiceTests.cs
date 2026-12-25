using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Input;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Controls;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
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

public sealed class SearchServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly DatabaseInitializer _initializer;
    private readonly AuthenticationService _authService;
    private readonly DiaryService _diaryService;
    private readonly NoteService _noteService;
    private readonly SearchService _searchService;

    public SearchServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesSearchTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "search_test.db");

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

        var diaryRepo = new DiaryRepository(_factory);
        var noteRepo = new NoteRepository(_factory);
        var searchRepo = new SearchRepository(_factory);

        _diaryService = new DiaryService(diaryRepo, NullLogger<DiaryService>.Instance);
        _noteService = new NoteService(noteRepo, NullLogger<NoteService>.Instance);
        _searchService = new SearchService(searchRepo, noteRepo);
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
    public async Task BuscaUnificada_Fts5Trigram_E_FallbackCurto_SemAcentos_ComIgnoreInSearch()
    {
        await _initializer.InitializeAsync();
        var admin = (await _authService.CreateInitialAdminAsync("admin", "Administrador", "1234")).Value!;

        // Cria entradas de Diário (inclui emojis para validar surrogates UTF-16 na extração de snippets)
        await _diaryService.SaveEntryAsync(admin, admin.Id, "2026-03-10", "📌 Revisão da Tributação Estadual 🔍 no módulo fiscal.");
        await _diaryService.SaveEntryAsync(admin, admin.Id, "2026-03-20", "Reunião sobre SQL Oracle e performance.");

        // Cria pastas: uma normal, uma subpasta e uma ignorada
        var clientes = (await _noteService.CreateFolderAsync(admin.Id, "Clientes")).Value!;
        var fiscal = (await _noteService.CreateFolderAsync(admin.Id, "Fiscal", clientes.Id)).Value!;
        var arquivoMorto = (await _noteService.CreateFolderAsync(admin.Id, "Arquivo Morto")).Value!;
        var subMorto = (await _noteService.CreateFolderAsync(admin.Id, "2020", arquivoMorto.Id)).Value!;

        await _noteService.SaveNoteAsync(admin.Id, null, fiscal.Id, "Manual Tributação", "Guia completo de tributação NFe e ICMS.");
        await _noteService.SaveNoteAsync(admin.Id, null, null, "Nota Raiz", "Resumo rápido sobre tributação na raiz.");
        var ignoredNote = (await _noteService.SaveNoteAsync(admin.Id, null, subMorto.Id, "Legado Tributação", "Documento antigo de tributação que deve ser ignorado.")).Value!;

        // Marca 'Arquivo Morto' + subpastas como ignoradas na busca
        await _noteService.SetFolderIgnoreInSearchAsync(admin.Id, arquivoMorto.Id, ignoreInSearch: true, includeSubfolders: true);

        // 1. Busca FTS5 Trigram (>= 3 chars) sem acento e caixa diferente
        var resp = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "TRIBUTACAO"));
        resp.TotalCount.Should().Be(3); // 1 diário + 1 nota em Clientes/Fiscal + 1 nota na raiz (nota ignorada excluída!)
        resp.Items.Should().NotContain(i => i.IsNote && i.ItemId == ignoredNote.Id);
        resp.Items.Should().Contain(i => i.IsDiary && i.EntryDateIso == "2026-03-10");
        resp.Items.Should().Contain(i => i.IsNote && i.FolderPath == "Clientes / Fiscal" && i.Title == "Manual Tributação");
        resp.Items.Should().Contain(i => i.IsNote && i.FolderPath == "Raiz (Sem pasta)" && i.Title == "Nota Raiz");

        // 2. Fallback curto (< 3 chars, sem FTS5) usando instr()
        var shortResp = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "sq"));
        shortResp.Items.Should().ContainSingle(i => i.IsDiary && i.EntryDateIso == "2026-03-20");

        // 3. Reabilitar a pasta na busca faz a nota reaparecer imediatamente
        await _noteService.SetFolderIgnoreInSearchAsync(admin.Id, arquivoMorto.Id, ignoreInSearch: false, includeSubfolders: true);
        var respAfter = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "tributacao"));
        respAfter.TotalCount.Should().Be(4);
        respAfter.Items.Should().Contain(i => i.IsNote && i.ItemId == ignoredNote.Id && i.FolderPath == "Arquivo Morto / 2020");
    }

    [Fact]
    public async Task IsolamentoDePermissao_FiltrosDeData_Escopo_Ordenacao_EExportacaoCsv()
    {
        await _initializer.InitializeAsync();
        var admin = (await _authService.CreateInitialAdminAsync("admin", "Admin Master", "1234")).Value!;
        var common = (await _authService.CreateUserAsync(admin, "maria", "Maria Silva", "1234", role: "user", canViewAllDiaries: false)).Value!;

        await _diaryService.SaveEntryAsync(admin, admin.Id, "2026-01-05", "Relatório financeiro secreto do admin.");
        await _diaryService.SaveEntryAsync(common, common.Id, "2026-02-15", "Relatório financeiro mensal da Maria.");
        await _diaryService.SaveEntryAsync(common, common.Id, "2026-02-28", "Relatório financeiro de fechamento da Maria.");
        await _noteService.SaveNoteAsync(common.Id, null, null, "Planilha Financeira", "Relatório com ponto;vírgula e \"aspas\" no texto.");

        // Usuário comum NÃO vê registros do admin mesmo tentando forçar TargetUserId = admin.Id ou null
        var commonAttempt = await _searchService.SearchAsync(common, new SearchRequestDto(Query: "relatorio", TargetUserId: admin.Id));
        commonAttempt.Items.Should().OnlyContain(i => i.UserId == common.Id);
        commonAttempt.TotalCount.Should().Be(3);

        // Admin vê de todos quando TargetUserId = null, ou filtra por usuário específico
        var adminAll = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "relatorio", TargetUserId: null));
        adminAll.TotalCount.Should().Be(4);

        var adminOnlyAdmin = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "relatorio", TargetUserId: admin.Id));
        adminOnlyAdmin.Items.Should().ContainSingle(i => i.UserId == admin.Id);

        // Filtros de Escopo, Data Exata, Intervalo e Ordenação (ASC vs DESC)
        var onlyDiariesAsc = await _searchService.SearchAsync(common, new SearchRequestDto(
            Query: "relatorio",
            Scope: SearchScope.Diaries,
            StartDateIso: "2026-02-01",
            EndDateIso: "2026-02-28",
            OrderDesc: false));
        onlyDiariesAsc.Items.Select(i => i.EntryDateIso).Should().Equal("2026-02-15", "2026-02-28");

        var onlyDiariesDesc = await _searchService.SearchAsync(common, new SearchRequestDto(
            Query: "relatorio",
            Scope: SearchScope.Diaries,
            OrderDesc: true));
        onlyDiariesDesc.Items.Select(i => i.EntryDateIso).Should().Equal("2026-02-28", "2026-02-15");

        var exactDate = await _searchService.SearchAsync(common, new SearchRequestDto(
            Scope: SearchScope.Diaries,
            ExactDateIso: "2026-02-15"));
        exactDate.Items.Should().ContainSingle(i => i.EntryDateIso == "2026-02-15");

        // Exportação CSV PT-BR com UTF-8 BOM + separador ';' + escape seguro
        var csvPath = Path.Combine(_tempDir, "export_pesquisa.csv");
        var exportRes = await _searchService.ExportResultsToCsvAsync(commonAttempt.Items, csvPath);
        exportRes.Success.Should().BeTrue();

        var rawBytes = await File.ReadAllBytesAsync(csvPath);
        rawBytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF); // UTF-8 BOM para Excel

        var csvText = await File.ReadAllTextAsync(csvPath, Encoding.UTF8);
        csvText.Should().StartWith("Origem;Título / Pasta;Data;Usuário;Nome Completo;Trecho Encontrado;Última Alteração;Conteúdo Completo");
        csvText.Should().Contain("\"Relatório com ponto;vírgula e \"\"aspas\"\" no texto.\"");
    }

    [Fact]
    public void DateMaskBehavior_AtalhosRapidos_EColagemFormatada()
    {
        var today = new DateOnly(2026, 2, 18); // Fevereiro não bissexto (28 dias)

        DateMaskBehavior.TryResolveQuickShortcut(Key.H, today).Should().Be(new DateOnly(2026, 2, 18));
        DateMaskBehavior.TryResolveQuickShortcut(Key.A, today).Should().Be(new DateOnly(2026, 2, 19));
        DateMaskBehavior.TryResolveQuickShortcut(Key.O, today).Should().Be(new DateOnly(2026, 2, 17));
        DateMaskBehavior.TryResolveQuickShortcut(Key.I, today).Should().Be(new DateOnly(2026, 2, 1));
        DateMaskBehavior.TryResolveQuickShortcut(Key.F, today).Should().Be(new DateOnly(2026, 2, 28));
        DateMaskBehavior.TryResolveQuickShortcut(Key.Q, today).Should().Be(new DateOnly(2026, 1, 1));
        DateMaskBehavior.TryResolveQuickShortcut(Key.W, today).Should().Be(new DateOnly(2026, 12, 31));
        DateMaskBehavior.TryResolveQuickShortcut(Key.Z, today).Should().BeNull();

        DateMaskBehavior.TryNormalizePastedDate("2026-12-18").Should().Be("18/12/2026");
        DateMaskBehavior.TryNormalizePastedDate("2026-12-18 14:30:00").Should().Be("18/12/2026");
        DateMaskBehavior.TryNormalizePastedDate("18/12/2026").Should().Be("18/12/2026");
        DateMaskBehavior.TryNormalizePastedDate("18122026").Should().Be("18/12/2026");
        DateMaskBehavior.TryNormalizePastedDate("texto invalido").Should().BeNull();
    }

    [Fact]
    public async Task DevDataCopy_BuscaFts5UnificadaEm1337DiariosE234Notas_RapidaEIntegra()
    {
        var devDb = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "dev-data", "data", "diario.db"));
        if (!File.Exists(devDb)) return;

        var paths = AppPaths.ForCustomDatabase(devDb);
        var factory = new SqliteConnectionFactory(paths);
        var searchRepo = new SearchRepository(factory);
        var noteRepo = new NoteRepository(factory);
        var service = new SearchService(searchRepo, noteRepo);

        await using var conn = await factory.OpenConnectionAsync();
        var userId = await conn.ExecuteScalarAsync<long>("SELECT id FROM users ORDER BY id LIMIT 1");
        var adminUser = new User
        {
            Id = userId,
            Username = "admin",
            FullName = "Admin",
            Role = "admin",
            CanViewAllDiaries = true,
            IsActive = true
        };

        // Aquecimento rápido de cache SQLite + medição de busca real unificada (Diário + Pastas)
        _ = await service.SearchAsync(adminUser, new SearchRequestDto(Query: "select"));

        var sw = Stopwatch.StartNew();
        var resp = await service.SearchAsync(adminUser, new SearchRequestDto(Query: "select", Scope: SearchScope.All, MaxResults: 500));
        sw.Stop();

        resp.TotalCount.Should().BeGreaterThan(0);
        resp.Items.Should().OnlyContain(i => !string.IsNullOrWhiteSpace(i.FolderPath));
        resp.Items.Should().OnlyContain(i => !string.IsNullOrWhiteSpace(i.Snippet));
        sw.ElapsedMilliseconds.Should().BeLessThan(400, "busca FTS5 Trigram unificada sobre 1.337 diários + 234 notas deve responder em poucos milissegundos");
    }
}
