using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Entities;
using Dapper;

namespace DailyNotes.Infrastructure.Persistence.Repositories;

public sealed class SettingsRepository : ISettingsRepository
{
    private const string SettingsSelectColumns = """
        ID AS Id,
        USER_ID AS UserId,
        TEMA AS Tema,
        COR_FUNDO AS CorFundo,
        COR_PAINEL AS CorPainel,
        COR_MENU AS CorMenu,
        COR_BOTAO AS CorBotao,
        COR_TEXTO AS CorTexto,
        COR_DESTAQUE AS CorDestaque,
        COR_BORDA AS CorBorda,
        FONTE_GERAL AS FonteGeral,
        TAMANHO_FONTE AS TamanhoFonte,
        ESTILO_FONTE_GERAL AS EstiloFonteGeral,
        FONTE_ANOTACAO AS FonteAnotacao,
        TAMANHO_FONTE_ANOTACAO AS TamanhoFonteAnotacao,
        ESTILO_FONTE_ANOTACAO AS EstiloFonteAnotacao,
        TAMANHO_FONTE_MENU AS TamanhoFonteMenu,
        FOTO_PERFIL AS FotoPerfil,
        MENU_RECOLHIDO AS MenuRecolhido,
        DATA_ALTERACAO AS DataAlteracao
        """;

    private readonly ISqliteConnectionFactory _connectionFactory;

    public SettingsRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<AppSettings?> GetByUserIdAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<AppSettings>(new CommandDefinition(
            $"SELECT {SettingsSelectColumns} FROM CONFIGURACOES WHERE USER_ID = @UserId",
            new { UserId = userId },
            cancellationToken: ct));
    }

    public async Task<AppSettings?> GetLastSavedAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<AppSettings>(new CommandDefinition(
            $"SELECT {SettingsSelectColumns} FROM CONFIGURACOES ORDER BY DATA_ALTERACAO DESC, ID DESC LIMIT 1",
            cancellationToken: ct));
    }

    public async Task UpsertAsync(AppSettings settings, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO CONFIGURACOES (
                USER_ID, TEMA, COR_FUNDO, COR_PAINEL, COR_MENU, COR_BOTAO,
                COR_TEXTO, COR_DESTAQUE, COR_BORDA,
                FONTE_GERAL, TAMANHO_FONTE, ESTILO_FONTE_GERAL,
                FONTE_ANOTACAO, TAMANHO_FONTE_ANOTACAO, ESTILO_FONTE_ANOTACAO,
                TAMANHO_FONTE_MENU, FOTO_PERFIL, MENU_RECOLHIDO, DATA_ALTERACAO
            )
            VALUES (
                @UserId, @Tema, @CorFundo, @CorPainel, @CorMenu, @CorBotao,
                @CorTexto, @CorDestaque, @CorBorda,
                @FonteGeral, @TamanhoFonte, @EstiloFonteGeral,
                @FonteAnotacao, @TamanhoFonteAnotacao, @EstiloFonteAnotacao,
                @TamanhoFonteMenu, @FotoPerfil, @MenuRecolhido, @DataAlteracao
            )
            ON CONFLICT(USER_ID) DO UPDATE SET
                TEMA = excluded.TEMA,
                COR_FUNDO = excluded.COR_FUNDO,
                COR_PAINEL = excluded.COR_PAINEL,
                COR_MENU = excluded.COR_MENU,
                COR_BOTAO = excluded.COR_BOTAO,
                COR_TEXTO = excluded.COR_TEXTO,
                COR_DESTAQUE = excluded.COR_DESTAQUE,
                COR_BORDA = excluded.COR_BORDA,
                FONTE_GERAL = excluded.FONTE_GERAL,
                TAMANHO_FONTE = excluded.TAMANHO_FONTE,
                ESTILO_FONTE_GERAL = excluded.ESTILO_FONTE_GERAL,
                FONTE_ANOTACAO = excluded.FONTE_ANOTACAO,
                TAMANHO_FONTE_ANOTACAO = excluded.TAMANHO_FONTE_ANOTACAO,
                ESTILO_FONTE_ANOTACAO = excluded.ESTILO_FONTE_ANOTACAO,
                TAMANHO_FONTE_MENU = excluded.TAMANHO_FONTE_MENU,
                FOTO_PERFIL = excluded.FOTO_PERFIL,
                MENU_RECOLHIDO = excluded.MENU_RECOLHIDO,
                DATA_ALTERACAO = excluded.DATA_ALTERACAO
            """,
            new
            {
                settings.UserId,
                settings.Tema,
                settings.CorFundo,
                settings.CorPainel,
                settings.CorMenu,
                settings.CorBotao,
                settings.CorTexto,
                settings.CorDestaque,
                settings.CorBorda,
                settings.FonteGeral,
                settings.TamanhoFonte,
                settings.EstiloFonteGeral,
                settings.FonteAnotacao,
                settings.TamanhoFonteAnotacao,
                settings.EstiloFonteAnotacao,
                settings.TamanhoFonteMenu,
                settings.FotoPerfil,
                MenuRecolhido = settings.MenuRecolhido ? 1 : 0,
                settings.DataAlteracao
            },
            cancellationToken: ct));
    }

    public async Task SaveSidebarCollapsedAsync(long userId, bool collapsed, string updatedAt, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var updated = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE CONFIGURACOES SET MENU_RECOLHIDO = @Collapsed, DATA_ALTERACAO = @UpdatedAt WHERE USER_ID = @UserId",
            new { UserId = userId, Collapsed = collapsed ? 1 : 0, UpdatedAt = updatedAt },
            cancellationToken: ct));

        if (updated == 0)
        {
            var defaults = AppSettings.CreateDefault(userId, "claro");
            defaults.MenuRecolhido = collapsed;
            defaults.DataAlteracao = updatedAt;
            await UpsertAsync(defaults, ct);
        }
    }
}
