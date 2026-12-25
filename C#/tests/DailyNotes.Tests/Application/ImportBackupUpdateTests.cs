using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.RichEditor;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;
using DailyNotes.Infrastructure.Backup;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using DailyNotes.Infrastructure.Storage;
using DailyNotes.Infrastructure.Updates;
using Dapper;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DailyNotes.Tests.Application;

public sealed class ImportBackupUpdateTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;
    private readonly SqliteConnectionFactory _factory;
    private readonly DatabaseInitializer _initializer;
    private readonly AuthenticationService _authService;
    private readonly LocalImageService _imageService;
    private readonly DiaryService _diaryService;
    private readonly NoteService _noteService;
    private readonly DocumentReader _docReader;
    private readonly ImportService _importService;
    private readonly BackupService _backupService;

    // PNG válido 1x1 pixel (vermelho) e outro (azul) com hashes SHA-256 distintos
    private static readonly byte[] ValidPngA = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    private static readonly byte[] ValidPngB = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M/wHwAEBgIApD5fRAAAAABJRU5ErkJggg==");

    public ImportBackupUpdateTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesPhase8Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "phase8_test.db");

        _paths = AppPaths.ForCustomDatabase(dbPath);
        _factory = new SqliteConnectionFactory(_paths);
        _initializer = new DatabaseInitializer(_factory, NullLogger<DatabaseInitializer>.Instance);

        var userRepo = new UserRepository(_factory);
        var hasher = new Argon2Pbkdf2PasswordHasher();
        _authService = new AuthenticationService(
            userRepo,
            hasher,
            new CpfCryptoService(hasher),
            new WindowsDpapiProtector(),
            NullLogger<AuthenticationService>.Instance);

        _imageService = new LocalImageService(_paths, _factory, NullLogger<LocalImageService>.Instance);
        _diaryService = new DiaryService(new DiaryRepository(_factory), NullLogger<DiaryService>.Instance, _imageService);
        _noteService = new NoteService(new NoteRepository(_factory), NullLogger<NoteService>.Instance, _imageService);
        _docReader = new DocumentReader();
        _importService = new ImportService(
            _docReader, _diaryService, _noteService, new ImportHistoryRepository(_factory), NullLogger<ImportService>.Instance);
        _backupService = new BackupService(
            _paths, _factory, _initializer, _imageService, NullLogger<BackupService>.Instance);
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
    public async Task DocumentReader_DeveLerTxtUtf8Cp1252_DocxComFormatacao_Rtf_Html_EExtrairDataDoNome()
    {
        var docsDir = Path.Combine(_tempDir, "docs");
        Directory.CreateDirectory(docsDir);

        // 1. TXT UTF-8 e CP1252 (Latin-1 + Euro 0x80)
        var utf8File = Path.Combine(docsDir, "01 10 2026.txt");
        await File.WriteAllTextAsync(utf8File, "Anotação em UTF-8 com acentuação.", Encoding.UTF8);
        var rUtf8 = await _docReader.ReadDocumentAsync(utf8File);
        rUtf8.Content.Should().Be("Anotação em UTF-8 com acentuação.");

        var cp1252File = Path.Combine(docsDir, "latin.txt");
        await File.WriteAllBytesAsync(cp1252File, [0x43, 0x61, 0x66, 0xE9, 0x20, 0x80]); // "Café €" em Windows-1252
        var rCp = await _docReader.ReadDocumentAsync(cp1252File);
        rCp.FormatOrEncoding.Should().Be("windows-1252");
        rCp.Content.Should().Be("Café €");

        // 2. DOCX real (OOXML ZIP) com negrito, itálico, fonte Consolas e tabela
        var docxFile = Path.Combine(docsDir, "relatorio.docx");
        CreateSampleDocx(docxFile);
        var rDocx = await _docReader.ReadDocumentAsync(docxFile);
        rDocx.FormatOrEncoding.Should().Be("docx");
        rDocx.Content.Should().Contain("Título Negrito");
        rDocx.Content.Should().Contain("SELECT 1");
        rDocx.Content.Should().Contain("Col1\tCol2");
        rDocx.FormattingJson.Should().Contain("bold");
        rDocx.FormattingJson.Should().Contain("family:Consolas");

        // 3. RTF salvo como .doc
        var rtfDoc = Path.Combine(docsDir, "nota_rtf.doc");
        await File.WriteAllTextAsync(rtfDoc, @"{\rtf1\ansi{\fonttbl\f0 Arial;}Aten\'e7\'e3o!\par Segunda linha}", Encoding.ASCII);
        var rRtf = await _docReader.ReadDocumentAsync(rtfDoc);
        rRtf.FormatOrEncoding.Should().Be("rtf");
        rRtf.Content.Should().Be("Atenção!\nSegunda linha");

        // 4. HTML salvo como .doc
        var htmlDoc = Path.Combine(docsDir, "nota_html.doc");
        await File.WriteAllTextAsync(htmlDoc, "<html><head><style>body{color:red}</style></head><body><p>Olá &amp; Mundo</p><p>Linha 2</p></body></html>", Encoding.UTF8);
        var rHtml = await _docReader.ReadDocumentAsync(htmlDoc);
        rHtml.FormatOrEncoding.Should().Be("html-doc");
        rHtml.Content.Should().Contain("Olá & Mundo");
        rHtml.Content.Should().Contain("Linha 2");
        rHtml.Content.Should().NotContain("color:red");

        // 5. Detecção de data no nome do arquivo
        DateFormatterBr.ParseDateFromFilename("01 10 2026.txt").Should().Be("2026-10-01");
        DateFormatterBr.ParseDateFromFilename("2026-12-18.docx").Should().Be("2026-12-18");
        DateFormatterBr.ParseDateFromFilename("15_03_2025.doc").Should().Be("2025-03-15");
        DateFormatterBr.ParseDateFromFilename("Consulta SQL.sql").Should().BeNull();
    }

    [Fact]
    public async Task ImportService_DeveImportarPastaNotasEDiario_ComSkipMergeReplace_EImportHistory()
    {
        await _initializer.InitializeAsync();
        var user = (await _authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;
        var folder = (await _noteService.CreateFolderAsync(user.Id, "Scripts SQL")).Value!;

        var srcDir = Path.Combine(_tempDir, "src_import");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "Consulta Fiscal.sql"), "SELECT * FROM notas_fiscais;", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "18 12 2026.txt"), "Resumo do dia 18.", Encoding.UTF8);

        // 1. Importa pasta para Notas & Pastas
        var batchNotes = await _importService.ImportFolderToNotesAsync(user, srcDir, folder.Id, ConflictResolution.Skip);
        batchNotes.Imported.Should().Be(2);
        batchNotes.Errors.Should().Be(0);

        // 2. Reimporta com SKIP -> ambos ignorados
        var batchSkip = await _importService.ImportFolderToNotesAsync(user, srcDir, folder.Id, ConflictResolution.Skip);
        batchSkip.Skipped.Should().Be(2);
        batchSkip.Imported.Should().Be(0);

        // 3. Reimporta arquivo único com MERGE -> concatena com separador datado
        var sqlPath = Path.Combine(srcDir, "Consulta Fiscal.sql");
        await File.WriteAllTextAsync(sqlPath, "SELECT COUNT(*) FROM dual;", Encoding.UTF8);
        var mergeRes = await _importService.ImportNoteFileAsync(user, sqlPath, folder.Id, ConflictResolution.Merge);
        mergeRes.Status.Should().Be("imported");
        var mergedNote = (await _noteService.GetNoteByTitleInFolderAsync(user.Id, folder.Id, "Consulta Fiscal"))!;
        mergedNote.Content.Should().Contain("SELECT * FROM notas_fiscais;");
        mergedNote.Content.Should().Contain("--- CONTEÚDO IMPORTADO");
        mergedNote.Content.Should().Contain("SELECT COUNT(*) FROM dual;");

        // 4. Importa pasta para Diário (reconhece "18 12 2026.txt" e ignora .sql pois não é extensão do Diário)
        var batchDiary = await _importService.ImportFolderToDiaryAsync(user, srcDir, ConflictResolution.Replace);
        batchDiary.Imported.Should().Be(1);
        var diary = await _diaryService.GetEntryByDateAsync(user, user.Id, "2026-12-18");
        diary!.Content.Should().Be("Resumo do dia 18.");

        // 5. Verifica import_history
        var last = await _importService.GetLastImportAsync(user.Id);
        last.Should().NotBeNull();
        last!.Filename.Should().Be("18 12 2026.txt");
        last.TargetType.Should().Be("diary");
        (await _importService.CountImportsAsync(user.Id)).Should().Be(4);
    }

    [Fact]
    public async Task BackupService_Incremental2Fases_PreservaImagensDeTodosOsBackupsRetidos_RestauraWalSafe_EExportaTxt()
    {
        await _initializer.InitializeAsync();
        var user = (await _authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;

        var backupDir = Path.Combine(_tempDir, "backups_out");
        Directory.CreateDirectory(backupDir);

        // 1. Vincula imagem A no Diário e gera Backup do Dia 10/12
        var imgA = (await _imageService.ImportImageBytesAsync(ValidPngA, "a.png")).Value!;
        var fmtA = RichFormattingCodec.Serialize(
            new RichDocumentModel("Texto Dia 10", "Segoe UI", 15, [], [new RichImagePlacement(imgA.RelativePath, 1, 12, "a.png")]),
            "Segoe UI", 15);
        await _diaryService.SaveEntryAsync(user, user.Id, "2026-12-10", "Texto Dia 10", fmtA);

        var bkpDay10 = Path.Combine(backupDir, "backup_diario_auto_20261210_180000.db");
        var res1 = await _backupService.CreateDatabaseBackupAsync(bkpDay10, retentionDaysOverride: 7, referenceNow: new DateTime(2026, 12, 10, 18, 0, 0));
        res1.Success.Should().BeTrue();
        res1.Value!.CopiedNew.Should().Be(1);
        res1.Value.SkippedUnchanged.Should().Be(0);
        File.Exists(Path.Combine(backupDir, "images", BackupService.ManifestFilename)).Should().BeTrue();

        // 2. Segundo backup no mesmo dia sem alterar imagem -> 0 cópias novas, 1 mantida (incremental!), e substitui o .db anterior do mesmo dia
        var bkpDay10B = Path.Combine(backupDir, "backup_diario_auto_20261210_190000.db");
        var res2 = await _backupService.CreateDatabaseBackupAsync(bkpDay10B, retentionDaysOverride: 7, referenceNow: new DateTime(2026, 12, 10, 19, 0, 0));
        res2.Success.Should().BeTrue();
        res2.Value!.CopiedNew.Should().Be(0);
        res2.Value.SkippedUnchanged.Should().Be(1);
        File.Exists(bkpDay10).Should().BeFalse("backup anterior do mesmo dia deve ser substituído pela rotação diária");
        File.Exists(bkpDay10B).Should().BeTrue();

        // 3. No Dia 11/12, usuário substitui imgA por imgB na anotação e gera Backup do Dia 11/12
        var imgB = (await _imageService.ImportImageBytesAsync(ValidPngB, "b.png")).Value!;
        var fmtB = RichFormattingCodec.Serialize(
            new RichDocumentModel("Texto Dia 11", "Segoe UI", 15, [], [new RichImagePlacement(imgB.RelativePath, 1, 12, "b.png")]),
            "Segoe UI", 15);
        await _diaryService.SaveEntryAsync(user, user.Id, "2026-12-10", "Texto Dia 11", fmtB);

        var bkpDay11 = Path.Combine(backupDir, "backup_diario_auto_20261211_180000.db");
        var res3 = await _backupService.CreateDatabaseBackupAsync(bkpDay11, retentionDaysOverride: 7, referenceNow: new DateTime(2026, 12, 11, 18, 0, 0));
        res3.Success.Should().BeTrue();
        res3.Value!.CopiedNew.Should().Be(1);
        // MELHORIA CRÍTICA: imgA NÃO pode ser apagada do backup enquanto bkpDay10B ainda estiver dentro da janela de 7 dias!
        res3.Value.RemovedDeleted.Should().Be(0);

        // 4. Restaura o backup ANTIGO de 10/12 -> deve restaurar imgA e "Texto Dia 10" com 100% de sucesso!
        var restoreRes = await _backupService.RestoreDatabaseBackupAsync(bkpDay10B);
        restoreRes.Success.Should().BeTrue(restoreRes.Message);
        restoreRes.Value!.SafetyBackupPath.Should().NotBeNullOrEmpty();
        File.Exists(restoreRes.Value.SafetyBackupPath!).Should().BeTrue();

        var restoredDiary = await _diaryService.GetEntryByDateAsync(user, user.Id, "2026-12-10");
        restoredDiary!.Content.Should().Be("Texto Dia 10");
        File.Exists(_imageService.ResolveAbsolutePath(imgA.RelativePath)).Should().BeTrue();

        // 5. Exportação em lote TXT gera "10 12 2026.txt"
        var exportDir = Path.Combine(_tempDir, "batch_txt");
        var expRes = await _backupService.ExportDiaryEntriesToFolderAsync(user, user.Id, exportDir);
        expRes.Success.Should().BeTrue();
        expRes.Value!.ExportedCount.Should().Be(1);
        var exportedFile = Path.Combine(exportDir, "10 12 2026.txt");
        File.Exists(exportedFile).Should().BeTrue();
        (await File.ReadAllTextAsync(exportedFile, Encoding.UTF8)).Should().Be("Texto Dia 10");
    }

    [Fact]
    public async Task UpdateService_DeveParsearGitHubReleaseSemVerETratar404ComSeguranca()
    {
        const string releaseJson = """
            {
              "tag_name": "v2.1.0",
              "name": "Anotações Inteligente 2.1.0",
              "body": "Melhorias gerais de desempenho.",
              "html_url": "https://github.com/jeovana97/DailyNotes/releases/tag/v2.1.0",
              "assets": [
                {
                  "name": "AnotacoesInteligente_v2.1.0_Setup.exe",
                  "browser_download_url": "https://github.com/jeovana97/DailyNotes/releases/download/v2.1.0/Setup.exe",
                  "size": 15728640
                }
              ]
            }
            """;

        var httpNew = new HttpClient(new StubHttpHandler(HttpStatusCode.OK, releaseJson));
        var svcNew = new UpdateService(_paths, NullLogger<UpdateService>.Instance, httpNew);
        var checkNew = await svcNew.CheckForUpdatesAsync();

        checkNew.ErrorMessage.Should().BeNull();
        checkNew.HasUpdate.Should().BeTrue();
        checkNew.LatestVersion.Should().Be("2.1.0");
        checkNew.AssetName.Should().Be("AnotacoesInteligente_v2.1.0_Setup.exe");
        checkNew.DownloadUrl.Should().EndWith("Setup.exe");

        var http404 = new HttpClient(new StubHttpHandler(HttpStatusCode.NotFound, "{}"));
        var svc404 = new UpdateService(_paths, NullLogger<UpdateService>.Instance, http404);
        var check404 = await svc404.CheckForUpdatesAsync();

        check404.HasUpdate.Should().BeFalse();
        check404.ErrorMessage.Should().Contain("Nenhuma release");
    }

    [Fact]
    public async Task DevDataCopy_DeveLerImportHistoryEBackupSettingsReais()
    {
        var devDb = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "dev-data", "data", "diario.db"));
        if (!File.Exists(devDb)) return;

        var paths = AppPaths.ForCustomDatabase(devDb);
        var factory = new SqliteConnectionFactory(paths);
        var histRepo = new ImportHistoryRepository(factory);
        var bkpSvc = new BackupService(
            paths,
            factory,
            new DatabaseInitializer(factory, NullLogger<DatabaseInitializer>.Instance),
            new LocalImageService(paths, factory, NullLogger<LocalImageService>.Instance),
            NullLogger<BackupService>.Instance);

        await using var conn = await factory.OpenConnectionAsync();
        var userId = await conn.ExecuteScalarAsync<long>("SELECT user_id FROM import_history ORDER BY id DESC LIMIT 1");

        var totalImports = await histRepo.CountImportsAsync(userId);
        var lastImport = await histRepo.GetLastImportAsync(userId);
        var bkpSettings = await bkpSvc.GetAutoBackupSettingsAsync();

        totalImports.Should().BeGreaterThan(100);
        lastImport.Should().NotBeNull();
        lastImport!.Filename.Should().NotBeNullOrWhiteSpace();
        bkpSettings.RetentionDays.Should().BeGreaterThanOrEqualTo(1);
    }

    private static void CreateSampleDocx(string path)
    {
        const string docXml = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:body>
                <w:p>
                  <w:r>
                    <w:rPr><w:b/></w:rPr>
                    <w:t>Título Negrito</w:t>
                  </w:r>
                </w:p>
                <w:p>
                  <w:r>
                    <w:rPr><w:rFonts w:ascii="Consolas"/></w:rPr>
                    <w:t>SELECT 1 FROM dual</w:t>
                  </w:r>
                </w:p>
                <w:tbl>
                  <w:tr>
                    <w:tc><w:p><w:r><w:t>Col1</w:t></w:r></w:p></w:tc>
                    <w:tc><w:p><w:r><w:t>Col2</w:t></w:r></w:p></w:tc>
                  </w:tr>
                </w:tbl>
              </w:body>
            </w:document>
            """;

        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("word/document.xml");
        using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
        sw.Write(docXml);
    }

    private sealed class StubHttpHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
    }
}
