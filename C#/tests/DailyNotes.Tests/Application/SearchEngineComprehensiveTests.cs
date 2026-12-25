using System.Diagnostics;
using System.IO;
using System.Windows;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Converters;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.ViewModels;
using DailyNotes.Desktop.Views;
using DailyNotes.Desktop.Views.Dialogs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Domain.Rules;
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

/// <summary>
/// Bateria completa dos 15 testes obrigatórios do Novo Mecanismo de Pesquisa Avançada
/// (Parser, AND, OR, %, frase exata, exclusão '-', acentos/caixa, prefixos, filtros combinados,
/// pastas ignoradas, grande volume, sync incremental FTS5, fallback sem FTS5, reabertura e UI/ViewModel).
/// </summary>
[Collection(WpfTestCollection.Name)]
public sealed class SearchEngineComprehensiveTests : IDisposable
{
    private static readonly object WpfInitLock = new();

    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly DatabaseInitializer _initializer;
    private readonly AuthenticationService _authService;
    private readonly DiaryService _diaryService;
    private readonly NoteService _noteService;
    private readonly SearchService _searchService;

    public SearchEngineComprehensiveTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesAdvSearch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "data", "adv_search.db");

        var paths = AppPaths.ForCustomDatabase(_dbPath);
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

    private async Task<User> InitAndCreateAdminAsync()
    {
        await _initializer.InitializeAsync();
        return (await _authService.CreateInitialAdminAsync("admin", "Administrador", "1234")).Value!;
    }

    // =========================================================================
    // PARSER E VALIDAÇÃO DE OPERADORES / EXPRESSÕES INVÁLIDAS
    // =========================================================================

    [Fact]
    public void Parser_InterpretacaoAutomatica_E_ValidacaoDeExpressoesInvalidas()
    {
        var pAnd = SearchQueryParser.Parse("Devolução Compra Fornecedor");
        pAnd.IsValid.Should().BeTrue();
        pAnd.PositiveGroups.Should().ContainSingle();
        pAnd.PositiveGroups[0].Terms.Select(t => t.NormalizedValue).Should().Equal("devolucao", "compra", "fornecedor");
        pAnd.InterpretedModeLabel.Should().Contain("AND");

        var pOr = SearchQueryParser.Parse("Devolução OR Compra");
        pOr.IsValid.Should().BeTrue();
        pOr.PositiveGroups.Should().HaveCount(2);
        pOr.InterpretedModeLabel.Should().Contain("OR");

        var pWild = SearchQueryParser.Parse("Devolu%Compr");
        pWild.IsValid.Should().BeTrue();
        pWild.PositiveGroups[0].Terms[0].Kind.Should().Be(SearchTermKind.WildcardSequence);
        pWild.PositiveGroups[0].Terms[0].WildcardSegments.Should().Equal("devolu", "compr");

        var pWildSpaced = SearchQueryParser.Parse("Devolu % Compr");
        pWildSpaced.IsValid.Should().BeTrue();
        pWildSpaced.PositiveGroups[0].Terms[0].Kind.Should().Be(SearchTermKind.WildcardSequence);
        pWildSpaced.PositiveGroups[0].Terms[0].WildcardSegments.Should().Equal("devolu", "compr");

        var pPhrase = SearchQueryParser.Parse("\"Devolução de compra\"");
        pPhrase.IsValid.Should().BeTrue();
        pPhrase.PositiveGroups[0].Terms[0].Kind.Should().Be(SearchTermKind.ExactPhrase);
        pPhrase.PositiveGroups[0].Terms[0].NormalizedValue.Should().Be("devolucao de compra");

        var pExcl = SearchQueryParser.Parse("Devolução -Cancelada");
        pExcl.IsValid.Should().BeTrue();
        pExcl.PositiveGroups[0].Terms.Select(t => t.NormalizedValue).Should().Equal("devolucao");
        pExcl.ExcludedTerms.Select(t => t.NormalizedValue).Should().Equal("cancelada");

        // Expressões inválidas e operadores incompatíveis
        SearchQueryParser.Parse("\"Devolução sem fechar").IsValid.Should().BeFalse();
        SearchQueryParser.Parse("\"\"").IsValid.Should().BeFalse();
        SearchQueryParser.Parse("OR Compra").IsValid.Should().BeFalse();
        SearchQueryParser.Parse("Compra OR").IsValid.Should().BeFalse();
        SearchQueryParser.Parse("Devolução OR OR Compra").IsValid.Should().BeFalse();
        SearchQueryParser.Parse("Devolução OR -Cancelada").IsValid.Should().BeFalse();
        SearchQueryParser.Parse("Devolução -").IsValid.Should().BeFalse();
        SearchQueryParser.Parse("Devolução --Cancelada").IsValid.Should().BeFalse();
        SearchQueryParser.Parse("%%%").IsValid.Should().BeFalse();
        SearchQueryParser.Parse("Compra -Compra").IsValid.Should().BeFalse();

        // FTS5 Match expression omite FTS5 quando algum ramo OR tem apenas termo curto (< 3 chars)
        var shortOr = SearchQueryParser.Parse("Devolucao OR sq");
        SearchRepository.BuildFts5MatchExpression(shortOr).Should().BeNull();

        var normalOr = SearchQueryParser.Parse("Devolucao OR Compra");
        SearchRepository.BuildFts5MatchExpression(normalOr).Should().Be("\"devolucao\" OR \"compra\"");
    }

    // =========================================================================
    // TESTES 1, 2, 3, 4, 5, 6: TODOS OS MODOS E OPERADORES DE PESQUISA
    // =========================================================================

    [Fact]
    public async Task Testes1a6_UmaPalavra_And_Or_Curinga_FraseExata_E_Exclusao()
    {
        var admin = await InitAndCreateAdminAsync();

        var n1 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Caso 1", "Devolução de compra realizada com fornecedor Alfa.")).Value!;
        var n2 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Caso 2", "Compra de mercadoria com devolução aprovada pelo fornecedor Beta.")).Value!;
        var n3 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Caso 3", "Processo de compra e posterior devolução registrada.")).Value!;
        var n4 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Caso 4", "Devolução referente à compra do lote 45.")).Value!;
        var n5 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Caso 5", "Devolvido produto com problema na compra.")).Value!;
        var n6 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Caso 6", "Devolução de mercadoria comprada na filial.")).Value!;
        var n7 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Caso 7", "Devolução cancelada por divergência de estoque.")).Value!;
        var n8 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Caso 8", "Somente compra de material de escritório.")).Value!;
        var n9 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Caso 9", "Código interno PROD_001 com sublinhado literal.")).Value!;

        // Teste 1: Pesquisa com uma palavra
        var r1 = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "mercadoria"));
        r1.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n2.Id, n6.Id]);

        // Teste 2: AND com 2 e 3 palavras (qualquer posição/ordem)
        var r2 = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Devolução Compra"));
        r2.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n1.Id, n2.Id, n3.Id, n4.Id, n6.Id]);

        var r2Three = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Devolução Compra Fornecedor"));
        r2Three.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n1.Id, n2.Id]);

        // Teste 3: OR (automático e modo manual)
        var r3 = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Devolução OR Compra"));
        r3.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n1.Id, n2.Id, n3.Id, n4.Id, n5.Id, n6.Id, n7.Id, n8.Id]);

        var r3Manual = await _searchService.SearchAsync(admin, new SearchRequestDto(
            Query: "escritorio estoque",
            Mode: SearchQueryMode.AnyTerm));
        r3Manual.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n7.Id, n8.Id]);

        // Teste 4: Curinga % respeitando sequência (NÃO deve encontrar n2/n3 onde Compra vem antes de Devolução)
        var r4 = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Devolu%Compr"));
        r4.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n1.Id, n4.Id, n6.Id]);

        var r4Devol = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Devol%Compr"));
        r4Devol.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n1.Id, n4.Id, n5.Id, n6.Id]);
        r4Devol.Items.Select(i => i.ItemId).Should().NotContain([n2.Id, n3.Id]);

        // Escape seguro de '_' em consultas LIKE com %
        var r4Underscore = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "PROD_001%sublinhado"));
        r4Underscore.Items.Select(i => i.ItemId).Should().Equal(n9.Id);
        var r4UnderscoreFalse = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "PRODX001%sublinhado"));
        r4UnderscoreFalse.Items.Should().BeEmpty();

        // Teste 5: Frase exata (entre aspas e modo manual)
        var r5 = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "\"Devolução de compra\""));
        r5.Items.Select(i => i.ItemId).Should().Equal(n1.Id);

        var r5Manual = await _searchService.SearchAsync(admin, new SearchRequestDto(
            Query: "mercadoria comprada",
            Mode: SearchQueryMode.ExactPhrase));
        r5Manual.Items.Select(i => i.ItemId).Should().Equal(n6.Id);

        // Teste 6: Exclusão de termos (-)
        var r6 = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Devolução -Cancelada"));
        r6.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n1.Id, n2.Id, n3.Id, n4.Id, n6.Id]);
        r6.Items.Select(i => i.ItemId).Should().NotContain(n7.Id);

        // Segurança: caracteres especiais / operadores FTS5 / SQL injection não quebram a busca
        var rSafe = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "'; DROP TABLE notes; --"));
        rSafe.TotalCount.Should().Be(0);
        (await _noteService.GetNoteAsync(admin.Id, n1.Id)).Should().NotBeNull("nenhuma nota pode ser modificada ou apagada pela consulta");
    }

    // =========================================================================
    // TESTES 7, 8, 9: ACENTUAÇÃO, CAIXA E PALAVRAS INCOMPLETAS / PREFIXO
    // =========================================================================

    [Fact]
    public async Task Testes7a9_Acentuacao_MaiusculasMinusculas_E_PalavrasIncompletas()
    {
        var admin = await InitAndCreateAdminAsync();

        var originalContent = "Conciliação bancária do Financeiro: Devolução e COMPRA junto ao Fornecedor Alfa (módulo SQL).";
        var note = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Fechamento Mensal", originalContent)).Value!;
        var noise = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Pesquisa de Mercado", "Análise na esquina comercial sem banco de dados.")).Value!;

        // Teste 7: Sem acentuação
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "devolucao"))).Items.Select(i => i.ItemId).Should().Equal(note.Id);
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "conciliacao"))).Items.Select(i => i.ItemId).Should().Equal(note.Id);

        // Teste 8: Maiúsculas e minúsculas
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "DEVOLUCAO"))).Items.Select(i => i.ItemId).Should().Equal(note.Id);
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "financeiro"))).Items.Select(i => i.ItemId).Should().Equal(note.Id);
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "compra"))).Items.Select(i => i.ItemId).Should().Equal(note.Id);

        // Teste 9: Palavras incompletas / prefixos
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Devol"))).Items.Select(i => i.ItemId).Should().Equal(note.Id);
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Compr"))).Items.Select(i => i.ItemId).Should().Equal(note.Id);
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Fornec"))).Items.Select(i => i.ItemId).Should().Equal(note.Id);
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Concil"))).Items.Select(i => i.ItemId).Should().Equal(note.Id);

        // Fragmento curto (<= 2 chars): exige início de palavra ('sq' casa 'SQL', mas NÃO 'pesquisa' nem 'esquina')
        var shortPrefix = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "sq"));
        shortPrefix.Items.Select(i => i.ItemId).Should().Equal(note.Id);
        shortPrefix.Items.Select(i => i.ItemId).Should().NotContain(noise.Id);

        // Integridade: o conteúdo original da nota permanece inalterado (com acentos e maiúsculas preservados)
        var reloaded = await _noteService.GetNoteAsync(admin.Id, note.Id);
        reloaded!.Content.Should().Be(originalContent);
    }

    // =========================================================================
    // TESTES 10, 11, 12: FILTROS COMBINADOS (DATA + PASTA + PASTAS IGNORADAS)
    // =========================================================================

    [Fact]
    public async Task Testes10a12_FiltrosDeData_FiltroDePasta_E_PastasIgnoradas()
    {
        var admin = await InitAndCreateAdminAsync();

        var financeiro = (await _noteService.CreateFolderAsync(admin.Id, "Financeiro")).Value!;
        var compras = (await _noteService.CreateFolderAsync(admin.Id, "Compras", financeiro.Id)).Value!;
        var ocultaSub = (await _noteService.CreateFolderAsync(admin.Id, "Arquivadas", financeiro.Id)).Value!;
        var rh = (await _noteService.CreateFolderAsync(admin.Id, "RH")).Value!;

        await _noteService.SetFolderIgnoreInSearchAsync(admin.Id, ocultaSub.Id, ignoreInSearch: true);

        await _diaryService.SaveEntryAsync(admin, admin.Id, "2026-04-10", "Diário: devolução referente à compra do trimestre.");
        await _diaryService.SaveEntryAsync(admin, admin.Id, "2026-05-15", "Diário: devolução de compra fora do período.");

        var nFinCompras = (await _noteService.SaveNoteAsync(admin.Id, null, compras.Id, "NF 101", "Devolução referente à compra #101.")).Value!;
        var nFinComprasAntiga = (await _noteService.SaveNoteAsync(admin.Id, null, compras.Id, "NF 050", "Devolução referente à compra antiga #050.")).Value!;
        var nFinIgnorada = (await _noteService.SaveNoteAsync(admin.Id, null, ocultaSub.Id, "NF Ignorada", "Devolução referente à compra arquivada.")).Value!;
        var nRh = (await _noteService.SaveNoteAsync(admin.Id, null, rh.Id, "RH Compra", "Devolução referente à compra de uniforme.")).Value!;
        var nRaiz = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Raiz Compra", "Devolução referente à compra na raiz.")).Value!;

        // Ajusta updated_at das notas para validar filtros de data combinados
        await using (var conn = await _factory.OpenConnectionAsync())
        {
            await conn.ExecuteAsync("UPDATE notes SET updated_at = '2026-04-12 10:00:00' WHERE id IN @Ids",
                new { Ids = new[] { nFinCompras.Id, nFinIgnorada.Id, nRh.Id, nRaiz.Id } });
            await conn.ExecuteAsync("UPDATE notes SET updated_at = '2026-01-05 09:00:00' WHERE id = @Id",
                new { Id = nFinComprasAntiga.Id });
        }

        // Teste 10: Devolu%Compr combinado com intervalo de data (Abril/2026) em todo o escopo
        var byPeriod = await _searchService.SearchAsync(admin, new SearchRequestDto(
            Query: "Devolu%Compr",
            StartDateIso: "2026-04-01",
            EndDateIso: "2026-04-30"));
        byPeriod.Items.Should().HaveCount(4); // 1 diário (10/04) + nFinCompras + nRh + nRaiz (exclui 05/01, 15/05 e nFinIgnorada!)
        byPeriod.Items.Should().NotContain(i => i.IsNote && i.ItemId == nFinIgnorada.Id);
        byPeriod.Items.Should().NotContain(i => i.IsNote && i.ItemId == nFinComprasAntiga.Id);

        // Teste 11 + 12: Combinar Devolu%Compr + Período + Pasta pai 'Financeiro' (inclui subpasta 'Compras', mas RESPEITA subpasta ignorada 'Arquivadas')
        var combined = await _searchService.SearchAsync(admin, new SearchRequestDto(
            Query: "Devolu%Compr",
            StartDateIso: "2026-04-01",
            EndDateIso: "2026-04-30",
            FolderId: financeiro.Id,
            FilterByFolder: true));
        combined.Items.Should().ContainSingle(i => i.IsNote && i.ItemId == nFinCompras.Id);

        // Filtro pela pasta raiz (Sem pasta)
        var onlyRoot = await _searchService.SearchAsync(admin, new SearchRequestDto(
            Query: "Devolu%Compr",
            FolderId: null,
            FilterByFolder: true));
        onlyRoot.Items.Should().ContainSingle(i => i.IsNote && i.ItemId == nRaiz.Id);

        // Selecionar diretamente uma pasta ignorada não retorna notas dela
        var directIgnored = await _searchService.SearchAsync(admin, new SearchRequestDto(
            Query: "Devolu%Compr",
            FolderId: ocultaSub.Id,
            FilterByFolder: true));
        directIgnored.Items.Should().BeEmpty();
    }

    // =========================================================================
    // TESTE 13: GRANDE VOLUME DE ANOTAÇÕES COM FTS5 TRIGRAM
    // =========================================================================

    [Fact]
    public async Task Teste13_GrandeVolumeDeAnotacoes_DesempenhoEPrecisaoComFts5()
    {
        var admin = await InitAndCreateAdminAsync();
        var folder = (await _noteService.CreateFolderAsync(admin.Id, "Operações")).Value!;

        // Insere 2.000 notas + 500 diários em transação única (os triggers FTS5 Trigram indexam em tempo real)
        await using (var conn = await _factory.OpenConnectionAsync())
        await using (var tx = conn.BeginTransaction())
        {
            const string insertNoteSql = """
                INSERT INTO notes (user_id, folder_id, title, title_normalized, content, content_normalized, formatting_json, created_at, updated_at)
                VALUES (@UserId, @FolderId, @Title, @TitleNorm, @Content, @ContentNorm, '{}', @Now, @Now)
                """;
            const string insertDiarySql = """
                INSERT INTO diaries (user_id, entry_date, content, content_normalized, formatting_json, created_at, updated_at)
                VALUES (@UserId, @EntryDate, @Content, @ContentNorm, '{}', @Now, @Now)
                """;

            for (var i = 1; i <= 2000; i++)
            {
                var content = i switch
                {
                    420 => "Relatório exclusivo: Devolução referente à compra especial do fornecedor ômega.",
                    1280 => "Relatório exclusivo: Devolução de compra cancelada pelo financeiro.",
                    1850 => "Auditoria trimestral: Compra grande com devolução parcial ao fornecedor ômega.",
                    _ => $"Registro operacional número {i} referente ao controle diário de estoque e logística da filial {(i % 15) + 1}."
                };
                var title = $"Documento #{i:0000}";
                await conn.ExecuteAsync(insertNoteSql, new
                {
                    UserId = admin.Id,
                    FolderId = folder.Id,
                    Title = title,
                    TitleNorm = TextNormalizer.NormalizeText(title),
                    Content = content,
                    ContentNorm = TextNormalizer.NormalizeText(content),
                    Now = "2026-06-15 12:00:00"
                }, tx);
            }

            var baseDate = new DateOnly(2024, 1, 1);
            for (var d = 0; d < 500; d++)
            {
                var dateIso = baseDate.AddDays(d).ToString("yyyy-MM-dd");
                var content = d == 333
                    ? "Diário especial: Devolução de compra conciliada com o fornecedor ômega."
                    : $"Anotação cotidiana de acompanhamento do dia {dateIso} sem pendências fiscais.";
                await conn.ExecuteAsync(insertDiarySql, new
                {
                    UserId = admin.Id,
                    EntryDate = dateIso,
                    Content = content,
                    ContentNorm = TextNormalizer.NormalizeText(content),
                    Now = $"{dateIso} 18:00:00"
                }, tx);
            }

            tx.Commit();
        }

        // Aquecimento
        _ = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "devolucao"));

        // Mede consulta complexa sobre 2.500 registros: AND + exclusão sem acentos
        var sw = Stopwatch.StartNew();
        var resAndExcl = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Devolucao Compra Fornecedor Omega -Cancelada"));
        var resWildcard = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "Devolu%Compr -Cancelada"));
        var resPhrase = await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "\"Devolução de compra\" -Cancelada"));
        sw.Stop();

        resAndExcl.TotalCount.Should().Be(3); // notas #0420, #1850 + diário d=333
        resWildcard.TotalCount.Should().Be(2); // nota #0420 + diário d=333 (nota #1850 tem Compra antes de Devolução; #1280 tem Cancelada)
        resPhrase.TotalCount.Should().Be(1); // apenas o diário d=333
        sw.ElapsedMilliseconds.Should().BeLessThan(600, "consultas FTS5 Trigram sobre 2.500 registros devem permanecer rápidas");
    }

    // =========================================================================
    // TESTE 14: EDIÇÃO E EXCLUSÃO ATUALIZAM O ÍNDICE AUTOMATICAMENTE
    // =========================================================================

    [Fact]
    public async Task Teste14_EdicaoEExclusaoDeNotasEDiarios_AtualizamIndiceAutomaticamente()
    {
        var admin = await InitAndCreateAdminAsync();

        var note = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Nota Dinâmica", "Termo AlfaOriginal antes da edição.")).Value!;
        await _diaryService.SaveEntryAsync(admin, admin.Id, "2026-07-01", "Diário BetaOriginal antes da edição.");

        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "AlfaOriginal"))).Items.Should().ContainSingle(i => i.ItemId == note.Id);
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "BetaOriginal"))).Items.Should().ContainSingle(i => i.IsDiary);

        // Edita nota e diário -> índice deve atualizar imediatamente sem reindexar manualmente
        await _noteService.SaveNoteAsync(admin.Id, note.Id, null, "Nota Dinâmica", "Termo AlfaAtualizado após edição.");
        await _diaryService.SaveEntryAsync(admin, admin.Id, "2026-07-01", "Diário BetaAtualizado após edição.");

        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "AlfaOriginal"))).Items.Should().BeEmpty();
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "AlfaAtualizado"))).Items.Should().ContainSingle(i => i.ItemId == note.Id);
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "BetaOriginal"))).Items.Should().BeEmpty();
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "BetaAtualizado"))).Items.Should().ContainSingle(i => i.IsDiary);

        // Exclui nota e diário -> somem da pesquisa e das tabelas FTS5
        (await _noteService.DeleteNoteAsync(admin.Id, note.Id)).Success.Should().BeTrue();
        (await _diaryService.DeleteEntryAsync(admin, admin.Id, "2026-07-01")).Success.Should().BeTrue();

        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "AlfaAtualizado"))).Items.Should().BeEmpty();
        (await _searchService.SearchAsync(admin, new SearchRequestDto(Query: "BetaAtualizado"))).Items.Should().BeEmpty();

        await using var conn = await _factory.OpenConnectionAsync();
        (await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM notes_fts_trigram WHERE note_id = @Id", new { Id = note.Id })).Should().Be(0);
        (await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM diaries_fts_trigram")).Should().Be(0);
    }

    // =========================================================================
    // TESTE 15: FECHAR/REABRIR, SYNC INCREMENTAL E FALLBACK SEM FTS5
    // =========================================================================

    [Fact]
    public async Task Teste15_ReaberturaDoBanco_SyncIncremental_EFallbackSemFts5()
    {
        var admin = await InitAndCreateAdminAsync();

        const string formattingJson = """{"font_family":"Segoe UI","font_size":14,"spans":[{"tag":"bold","start":"1.0","end":"1.9"}],"line_spacings":[{"line":1,"value":1.5}]}""";
        var n1 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Persistência 1", "Devolução de compra preservada.", formattingJson)).Value!;
        var n2 = (await _noteService.SaveNoteAsync(admin.Id, null, null, "Persistência 2", "Conciliação financeira preservada.")).Value!;

        // Simula dessincronização parcial do índice (ex.: remoção de 1 linha do FTS5 + inserção de órfão)
        await using (var conn = await _factory.OpenConnectionAsync())
        {
            await conn.ExecuteAsync("DELETE FROM notes_fts_trigram WHERE note_id = @Id", new { Id = n2.Id });
            await conn.ExecuteAsync("INSERT INTO notes_fts_trigram (note_id, title_norm, content_norm) VALUES (999999, 'orfao', 'orfao')");
        }

        // Simula fechar e reabrir completamente o aplicativo (pools limpos + novas instâncias)
        SqliteConnection.ClearAllPools();

        var paths2 = AppPaths.ForCustomDatabase(_dbPath);
        var factory2 = new SqliteConnectionFactory(paths2);
        var initializer2 = new DatabaseInitializer(factory2, NullLogger<DatabaseInitializer>.Instance);
        await initializer2.InitializeAsync(); // deve sincronizar incrementalmente sem perder nada!

        var noteRepo2 = new NoteRepository(factory2);
        var searchService2 = new SearchService(new SearchRepository(factory2), noteRepo2);

        // Valida que a sincronização incremental recuperou n2 e removeu o órfão 999999
        await using (var conn2 = await factory2.OpenConnectionAsync())
        {
            (await conn2.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM notes_fts_trigram WHERE note_id = @Id", new { Id = n2.Id })).Should().Be(1);
            (await conn2.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM notes_fts_trigram WHERE note_id = 999999")).Should().Be(0);
        }

        var afterReopen = await searchService2.SearchAsync(admin, new SearchRequestDto(Query: "Devolucao OR Conciliacao"));
        afterReopen.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n1.Id, n2.Id]);

        // Valida que a formatação original da nota permanece intacta
        var reloadedN1 = await noteRepo2.GetNoteByIdAsync(admin.Id, n1.Id);
        reloadedN1!.FormattingJson.Should().Be(formattingJson);

        // Fallback seguro: remove as tabelas FTS5 e confirma que TODOS os modos continuam funcionando!
        await using (var conn3 = await factory2.OpenConnectionAsync())
        {
            await conn3.ExecuteAsync("DROP TRIGGER IF EXISTS trg_notes_tri_ai; DROP TRIGGER IF EXISTS trg_notes_tri_ad; DROP TRIGGER IF EXISTS trg_notes_tri_au;");
            await conn3.ExecuteAsync("DROP TABLE IF EXISTS notes_fts_trigram;");
            await conn3.ExecuteAsync("DROP TABLE IF EXISTS diaries_fts_trigram;");
        }

        var fallbackOr = await searchService2.SearchAsync(admin, new SearchRequestDto(Query: "Devolucao OR Conciliacao"));
        fallbackOr.Items.Select(i => i.ItemId).Should().BeEquivalentTo([n1.Id, n2.Id]);

        var fallbackWild = await searchService2.SearchAsync(admin, new SearchRequestDto(Query: "Devolu%Compr"));
        fallbackWild.Items.Select(i => i.ItemId).Should().Equal(n1.Id);

        var fallbackExcl = await searchService2.SearchAsync(admin, new SearchRequestDto(Query: "Preservada -Conciliacao"));
        fallbackExcl.Items.Select(i => i.ItemId).Should().Equal(n1.Id);
    }

    // =========================================================================
    // TESTE DE INTERFACE (SearchViewModel + SearchView STA)
    // =========================================================================

    [Fact]
    public void SearchViewModel_E_SearchView_ModoAutomatico_Manual_Ajuda_FiltroPasta_E_Validacao()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                EnsureWpfAppInitialized();

                var admin = InitAndCreateAdminAsync().GetAwaiter().GetResult();
                var pastaComercial = _noteService.CreateFolderAsync(admin.Id, "Comercial").GetAwaiter().GetResult().Value!;
                var pastaSuporte = _noteService.CreateFolderAsync(admin.Id, "Suporte").GetAwaiter().GetResult().Value!;

                _noteService.SaveNoteAsync(admin.Id, null, pastaComercial.Id, "Proposta 1", "Devolução de compra aprovada.").GetAwaiter().GetResult();
                _noteService.SaveNoteAsync(admin.Id, null, pastaSuporte.Id, "Chamado 1", "Devolução de compra cancelada.").GetAwaiter().GetResult();

                var vm = new SearchViewModel(_searchService, _authService, _noteService, new NoOpDialogService());
                vm.ActivateAsync(admin).GetAwaiter().GetResult();

                // Modo padrão é Automático e pastas foram carregadas no combo
                vm.SelectedModeOption.Mode.Should().Be(SearchQueryMode.Auto);
                vm.FolderFilterOptions.Should().Contain(f => f.FilterByFolder && f.FolderId == pastaComercial.Id);

                // Indicação visual em tempo real do modo detectado
                vm.Query = "Devolu%Compr -Cancelada";
                vm.IsDetectedModeInvalid.Should().BeFalse();
                vm.DetectedModeLabel.Should().Contain("Sequência (%)").And.Contain("Exclusão (-)");

                vm.SearchAsync().GetAwaiter().GetResult();
                vm.TotalFoundCount.Should().Be(1);
                vm.DisplayedResults[0].Title.Should().Be("Proposta 1");

                // Expressão inválida exibe aviso claro sem quebrar nem lançar exceção
                vm.Query = "\"Frase sem fechar";
                vm.IsDetectedModeInvalid.Should().BeTrue();
                vm.SearchAsync().GetAwaiter().GetResult();
                vm.ErrorMessage.Should().Contain("Aspas não fechadas");

                // Filtro manual por pasta + modo manual OR
                vm.SelectedModeOption = vm.ModeOptions.First(m => m.Mode == SearchQueryMode.AnyTerm);
                vm.SelectedFolderOption = vm.FolderFilterOptions.First(f => f.FolderId == pastaSuporte.Id);
                vm.Query = "cancelada inexistente";
                vm.SearchAsync().GetAwaiter().GetResult();
                vm.TotalFoundCount.Should().Be(1);
                vm.DisplayedResults[0].Title.Should().Be("Chamado 1");

                // Instancia SearchView completa para validar XAML, Popup de ajuda e bindings sem erros
                var view = new SearchView { DataContext = vm };
                view.Measure(new Size(1100, 700));
                view.Arrange(new Rect(0, 0, 1100, 700));
                view.UpdateLayout();

                view.FindName("BtnSearchHelp").Should().NotBeNull();
                view.FindName("SearchHelpPopup").Should().NotBeNull();
                view.FindName("ModeIndicatorBadge").Should().NotBeNull();
                view.FindName("CboSearchMode").Should().NotBeNull();
                view.FindName("CboFolderFilter").Should().NotBeNull();

                // Limpar restaura todos os filtros ao estado inicial
                vm.ClearFiltersCommand.Execute(null);
                vm.Query.Should().BeEmpty();
                vm.SelectedModeOption.Mode.Should().Be(SearchQueryMode.Auto);
                vm.SelectedFolderOption!.FilterByFolder.Should().BeFalse();
                vm.TotalFoundCount.Should().Be(0);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        threadEx.Should().BeNull();
    }

    private static void EnsureWpfAppInitialized()
    {
        lock (WpfInitLock)
        {
            if (System.Windows.Application.Current is null)
            {
                try
                {
                    _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }
                catch (InvalidOperationException)
                {
                }
            }

            var app = System.Windows.Application.Current!;
            if (!app.Resources.Contains("BoolToVis"))
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/AnotacoesInteligente;component/Themes/AppStyles.xaml", UriKind.Absolute)
                });
                app.Resources["BoolToVis"] = new BoolToVisibilityConverter();
                app.Resources["InvBoolToVis"] = new BoolToVisibilityConverter { Invert = true };
                app.Resources["InvBool"] = new InverseBoolConverter();
                app.Resources["StrToVis"] = new StringNotEmptyToVisibilityConverter();
                app.Resources["StringNotEmptyToVis"] = new StringNotEmptyToVisibilityConverter();
                app.Resources["ActiveTag"] = new ActiveSectionTagConverter();
                app.Resources["HexToBrush"] = new HexToBrushConverter();
                app.Resources["StyleToWeight"] = new FontWeightFromStyleConverter();

                new ThemeManager().ApplySettings(AppSettings.CreateDefault());
            }
        }
    }

    private sealed class NoOpDialogService : IDialogService
    {
        public void ShowInfo(string title, string message) { }
        public void ShowError(string title, string message) { }
        public bool AskConfirmation(string title, string message) => false;
        public UnsavedChangesChoice AskUnsavedChanges(string message) => UnsavedChangesChoice.Cancel;
        public Task<bool> ShowRegisterCpfDialogAsync(User user) => Task.FromResult(false);
        public Task<bool> ShowSelfPasswordChangeDialogAsync(User user) => Task.FromResult(false);
        public Task<User?> ShowSwitchUserDialogAsync(User currentUser) => Task.FromResult<User?>(null);
        public Task<bool> ShowCreateUserDialogAsync(User requester) => Task.FromResult(false);
        public Task<bool> ShowEditUserDialogAsync(User requester, User targetUser) => Task.FromResult(false);
        public Task<bool> ShowResetPasswordDialogAsync(User requester, User targetUser) => Task.FromResult(false);
        public string? PickColor(string initialHex, string label) => null;
        public string? PickProfilePhotoFile() => null;
        public string? PickSaveTxtFile(string defaultFileName) => null;
        public string? PickSaveCsvFile(string defaultFileName) => null;
        public string? PickSaveNoteFile(string defaultTitle) => null;
        public void OpenFolderInExplorer(string folderPath) { }
        public void PrintPlainText(string title, string content) { }
        public NoteFolder? ShowFolderDialog(long userId, long? initialParentId = null, NoteFolder? editingFolder = null) => null;
        public (bool Confirmed, long? TargetFolderId) ShowMoveNoteDialog(long userId, string noteTitle, long? currentFolderId) => (false, null);
        public IgnoreSearchScopeChoice AskIgnoreSearchScope(string folderName, int subfolderCount, bool targetIgnoreState) => IgnoreSearchScopeChoice.Cancel;
        public NoteReaderOutcome ShowNoteReaderDialog(User requester, SearchResultItemDto item, string highlightQuery) => new(false, null, null);
        public TaskDetailDto? ShowTaskFormDialog(long userId, TaskDetailDto? editingDetail = null, string? initialDueDateIso = null) => null;
        public bool ShowTaskDetailDialog(long userId, long taskId) => false;
        public void ShowTaskHistoryDialog(TaskItem task) { }
        public string[] PickImportFiles(bool forNotes) => [];
        public string? PickFolder(string title, string? initialDirectory = null) => null;
        public string? PickSaveBackupDbFile(string defaultFileName, string? initialDirectory = null) => null;
        public string? PickOpenBackupDbFile(string? initialDirectory = null) => null;
        public void OpenUrlInBrowser(string url) { }
        public void ShowCustomDictionaryDialog() { }
        public void ShowShortcutsDialog() { }
        public void ShowWhatsNewDialog() { }
        public void ShowUpdateCheckDialog() { }
    }
}
