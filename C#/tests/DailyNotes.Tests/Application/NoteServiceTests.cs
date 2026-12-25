using System.Diagnostics;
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

public sealed class NoteServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly DatabaseInitializer _initializer;
    private readonly AuthenticationService _authService;
    private readonly NoteService _noteService;

    public NoteServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesNoteTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "notes_test.db");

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

        _noteService = new NoteService(new NoteRepository(_factory), NullLogger<NoteService>.Instance);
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
    public async Task PastasHomonimasPorId_ProtecaoCiclos_IgnoreInSearch_EMovimentacaoLeveDeNotas()
    {
        await _initializer.InitializeAsync();
        var user = (await _authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;

        // 1. Pastas homônimas em ramos diferentes devem ser permitidas (identificação estrita por ID)
        var clientes = (await _noteService.CreateFolderAsync(user.Id, "Clientes")).Value!;
        var fiscalRaiz = (await _noteService.CreateFolderAsync(user.Id, "Fiscal")).Value!;
        var fiscalClientes = (await _noteService.CreateFolderAsync(user.Id, "Fiscal", clientes.Id)).Value!;
        var subFiscal = (await _noteService.CreateFolderAsync(user.Id, "NFe", fiscalClientes.Id)).Value!;

        fiscalRaiz.Id.Should().NotBe(fiscalClientes.Id);

        // Homônima entre irmãs no mesmo nível deve ser bloqueada
        var dup = await _noteService.CreateFolderAsync(user.Id, "  FISCAL  ", clientes.Id);
        dup.Success.Should().BeFalse();

        // Mover 'Fiscal' (raiz) para dentro de 'Clientes / Fiscal' é válido por ID!
        var movedHomonima = await _noteService.MoveFolderAsync(user.Id, fiscalRaiz.Id, fiscalClientes.Id);
        movedHomonima.Success.Should().BeTrue();

        // 2. Proteção contra ciclos: não pode mover 'Clientes' para si mesma nem para 'NFe' (descendente)
        (await _noteService.MoveFolderAsync(user.Id, clientes.Id, clientes.Id)).Success.Should().BeFalse();
        (await _noteService.MoveFolderAsync(user.Id, clientes.Id, subFiscal.Id)).Success.Should().BeFalse();

        // Opções de árvore excluem a própria pasta e descendentes e possuem rótulos únicos
        var moveOptions = await _noteService.GetFolderTreeOptionsAsync(user.Id, excludeFolderId: fiscalClientes.Id);
        moveOptions.Select(o => o.FolderId).Should().NotContain([fiscalClientes.Id, subFiscal.Id, fiscalRaiz.Id]);
        moveOptions.Select(o => o.DisplayLabel).Should().OnlyHaveUniqueItems();

        // 3. Flag ignore_in_search: somente pasta vs pasta + subpastas
        var onlyParent = await _noteService.SetFolderIgnoreInSearchAsync(user.Id, clientes.Id, true, includeSubfolders: false);
        onlyParent.Success.Should().BeTrue();
        onlyParent.Value.Should().Be(1);
        (await _noteService.GetFolderAsync(user.Id, clientes.Id))!.IgnoreInSearch.Should().BeTrue();
        (await _noteService.GetFolderAsync(user.Id, fiscalClientes.Id))!.IgnoreInSearch.Should().BeFalse();

        var withSubs = await _noteService.SetFolderIgnoreInSearchAsync(user.Id, clientes.Id, true, includeSubfolders: true);
        withSubs.Success.Should().BeTrue();
        withSubs.Value.Should().Be(4);
        (await _noteService.GetFolderAsync(user.Id, subFiscal.Id))!.IgnoreInSearch.Should().BeTrue();

        // 4. Criar nota, buscar por título sem acento, mover de forma leve (O(1)) preservando formatação
        const string fmt = """{"font_family":"Consolas","font_size":14,"spans":[{"tag":"bold","start":"1.0","end":"1.6"}]}""";
        var note = (await _noteService.SaveNoteAsync(user.Id, null, subFiscal.Id, "Consulta Tributação NFe", "SELECT 1 FROM dual", fmt)).Value!;

        var found = await _noteService.SearchNotesByTitleAsync(user.Id, "tributacao");
        found.Should().ContainSingle(n => n.Id == note.Id);

        var moveNote = await _noteService.MoveNoteAsync(user.Id, note.Id, null); // move para Raiz
        moveNote.Success.Should().BeTrue();

        var reloaded = await _noteService.GetNoteAsync(user.Id, note.Id);
        reloaded!.FolderId.Should().BeNull();
        reloaded.FormattingJson.Should().Be(fmt);
        reloaded.Content.Should().Be("SELECT 1 FROM dual");

        // 5. Exclusão em cascata de pasta remove subpastas
        (await _noteService.DeleteFolderAsync(user.Id, clientes.Id)).Success.Should().BeTrue();
        (await _noteService.ListFoldersAsync(user.Id)).Should().BeEmpty();
        // A nota movida para a Raiz continua intacta!
        (await _noteService.GetNoteAsync(user.Id, note.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task DevDataCopy_DeveCarregar34Pastas234NotasEmProjecaoLeveEANotaDe230KBRapidamente()
    {
        var devDbPath = @"D:\Projetos\DailyNotes\C#\dev-data\data\diario.db";
        if (!File.Exists(devDbPath)) return;

        var paths = AppPaths.ForCustomDatabase(devDbPath, isDevMode: true);
        var factory = new SqliteConnectionFactory(paths);
        var noteService = new NoteService(new NoteRepository(factory), NullLogger<NoteService>.Instance);

        long ownerUserId;
        long biggestNoteId;
        await using (var conn = await factory.OpenConnectionAsync())
        {
            var top = await conn.QueryFirstAsync<(long Id, long UserId, int Len)>(
                "SELECT id, user_id, LENGTH(content) FROM notes ORDER BY LENGTH(content) DESC LIMIT 1");
            biggestNoteId = top.Id;
            ownerUserId = top.UserId;
            top.Len.Should().BeGreaterThan(200_000);
        }

        var sw = Stopwatch.StartNew();
        var folders = await noteService.ListFoldersAsync(ownerUserId);
        var summaries = await noteService.ListNoteSummariesAsync(ownerUserId);
        var options = await noteService.GetFolderTreeOptionsAsync(ownerUserId);
        var biggestNote = await noteService.GetNoteAsync(ownerUserId, biggestNoteId);
        sw.Stop();

        folders.Should().HaveCountGreaterThanOrEqualTo(20);
        summaries.Should().HaveCountGreaterThanOrEqualTo(100);
        options.Select(o => o.DisplayLabel).Should().OnlyHaveUniqueItems();
        biggestNote.Should().NotBeNull();
        biggestNote!.Content.Length.Should().BeGreaterThan(200_000);

        sw.ElapsedMilliseconds.Should().BeLessThan(300, "listagem leve + abertura da nota de 230 KB devem ser instantâneas");
    }
}
