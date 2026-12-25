using System.Diagnostics;
using System.IO;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.ViewModels;
using DailyNotes.Domain.Entities;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using Dapper;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace DailyNotes.Tests.Application;

public sealed class TaskAndCalendarTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly DatabaseInitializer _initializer;
    private readonly AuthenticationService _authService;
    private readonly DiaryService _diaryService;
    private readonly TaskService _taskService;
    private readonly TaskReminderService _reminderService;
    private readonly CalendarService _calendarService;
    private readonly IWindowsNotificationService _notificationMock;

    public TaskAndCalendarTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesTaskTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "tasks_test.db");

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
        var taskRepo = new TaskRepository(_factory);
        var calendarRepo = new CalendarRepository(_factory);
        _notificationMock = Substitute.For<IWindowsNotificationService>();
        _notificationMock.SendTaskNotificationAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<long?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));

        _diaryService = new DiaryService(diaryRepo, NullLogger<DiaryService>.Instance);
        _taskService = new TaskService(taskRepo, NullLogger<TaskService>.Instance);
        _reminderService = new TaskReminderService(taskRepo, _notificationMock, NullLogger<TaskReminderService>.Instance);
        _calendarService = new CalendarService(calendarRepo);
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
    public async Task TaskLifecycle_HistoricoAppendOnly_ConcluirReabrir_BuscaNoHistorico_EAbasKpis()
    {
        await _initializer.InitializeAsync();
        var user = (await _authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;
        var refNow = new DateTime(2026, 6, 15, 14, 0, 0);

        // 1. Cria tarefa com lembrete padrão (para hoje às 10:00 -> já atrasada em 14:00!)
        var created = (await _taskService.CreateTaskAsync(user.Id, new TaskCreateOrUpdateDto(
            Title: "Entrega Fiscal Mensal",
            Description: "Validar apuração ICMS",
            DueDate: "2026-06-15",
            DueTime: "10:00",
            Priority: "urgente",
            Category: "Fiscal",
            ReminderEnabled: true), now: refNow)).Value!;

        created.History.Should().ContainSingle(h => h.Note == "Tarefa cadastrada.");
        created.Reminders.Should().ContainSingle(r => r.ReminderType == "custom" && r.IsActive);

        // 2. Adiciona atualização de andamento (append-only) mudando para em_andamento
        var upd = await _taskService.AddProgressUpdateAsync(
            user.Id, created.Task.Id, "Conferência da tributação iniciada com sucesso.", "em_andamento", now: refNow.AddMinutes(5));
        upd.Success.Should().BeTrue();

        // 3. Conclui tarefa -> registra completed_at e desativa lembretes
        var comp = await _taskService.CompleteTaskAsync(user.Id, created.Task.Id, now: refNow.AddMinutes(10));
        comp.Success.Should().BeTrue();

        var afterComp = (await _taskService.GetTaskDetailAsync(user.Id, created.Task.Id))!;
        afterComp.Task.Status.Should().Be("concluida");
        afterComp.Task.CompletedAt.Should().Be("2026-06-15 14:10:00");
        afterComp.Reminders.Should().OnlyContain(r => !r.IsActive);
        afterComp.History.Should().HaveCount(3);

        // 4. Reabre tarefa -> limpa completed_at, reativa lembretes e preserva TODO o histórico
        var reopen = await _taskService.ReopenTaskAsync(user.Id, created.Task.Id, "pendente", now: refNow.AddMinutes(15));
        reopen.Success.Should().BeTrue();

        var afterReopen = (await _taskService.GetTaskDetailAsync(user.Id, created.Task.Id))!;
        afterReopen.Task.Status.Should().Be("pendente");
        afterReopen.Task.CompletedAt.Should().BeNull();
        afterReopen.Reminders.Should().OnlyContain(r => r.IsActive);
        afterReopen.History.Should().HaveCount(4);

        // 5. Busca sem acento deve localizar termo presente SOMENTE no histórico ("tributacao")
        var byHist = await _taskService.ListTasksAsync(user.Id, new TaskFilterDto(SearchQuery: "TRIBUTACAO"), now: refNow);
        byHist.Should().ContainSingle(t => t.Id == created.Task.Id);
        byHist[0].HistoryCount.Should().Be(4);

        // 6. Cria segunda tarefa futura (próximos dias) e valida KPIs/Abas
        await _taskService.CreateTaskAsync(user.Id, new TaskCreateOrUpdateDto(
            Title: "Planejar Sprint",
            DueDate: "2026-06-20",
            Priority: "baixa"), now: refNow);

        var counts = await _taskService.GetSummaryCountsAsync(user.Id, now: refNow);
        counts.Total.Should().Be(2);
        counts.Pendentes.Should().Be(2);
        counts.Atrasadas.Should().Be(1);
        counts.Hoje.Should().Be(1);
        counts.ProximosDias.Should().Be(1);

        var atrasadas = await _taskService.ListTasksAsync(user.Id, new TaskFilterDto(Tab: "atrasadas"), now: refNow);
        atrasadas.Should().ContainSingle(t => t.Id == created.Task.Id);
    }

    [Fact]
    public async Task Lembretes_4Tipos_AntiRepeticaoDiariaOverdue_RecorrenciaMensal_Agrupamento_ESnooze()
    {
        await _initializer.InitializeAsync();
        var user = (await _authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;

        // 1. Recorrência mensal em 31/01 -> deve avançar para 28/02 (sem overflow de data!)
        TaskReminderService.AdvanceRepeatDate("2026-01-31", "monthly").Should().Be("2026-02-28");
        TaskReminderService.AdvanceRepeatDate("2026-03-10", "weekly").Should().Be("2026-03-17");
        TaskReminderService.AdvanceRepeatDate("2026-03-10", "daily").Should().Be("2026-03-11");

        // 2. Tarefa atrasada com 3 lembretes devidos simultâneos (overdue + custom + due_day)
        var task = (await _taskService.CreateTaskAsync(user.Id, new TaskCreateOrUpdateDto(
            Title: "Pagar Guia",
            DueDate: "2026-05-10",
            DueTime: "10:00",
            Priority: "alta",
            ReminderEnabled: true,
            Reminders:
            [
                new TaskReminderInputDto("custom", "2026-05-10", "08:00", 0, "none", true),
                new TaskReminderInputDto("due_day", "", "09:00", 0, "none", true),
                new TaskReminderInputDto("overdue", "", "09:00", 0, "none", true)
            ]), now: new DateTime(2026, 5, 1, 8, 0, 0))).Value!.Task;

        // Dispara em 11/05 às 09:30 -> deve agrupar em 1 ÚNICO Toast priorizando 'overdue'!
        var day1 = new DateTime(2026, 5, 11, 9, 30, 0);
        var sent1 = await _reminderService.CheckAndNotifyDueRemindersAsync(user.Id, now: day1);
        sent1.Should().ContainSingle();
        sent1[0].Reminder.ReminderType.Should().Be("overdue");
        sent1[0].Title.Should().Contain("Tarefa Atrasada");

        // Segunda verificação no MESMO dia às 16:00 -> anti-repetição diária bloqueia novo disparo!
        var sentSameDay = await _reminderService.CheckAndNotifyDueRemindersAsync(user.Id, now: new DateTime(2026, 5, 11, 16, 0, 0));
        sentSameDay.Should().BeEmpty();

        // Dia seguinte às 09:05 -> overdue dispara novamente (e custom/due_day já foram marcados is_sent=1)
        var sentNextDay = await _reminderService.CheckAndNotifyDueRemindersAsync(user.Id, now: new DateTime(2026, 5, 12, 9, 5, 0));
        sentNextDay.Should().ContainSingle(d => d.Reminder.ReminderType == "overdue");

        // 3. Snooze +15 min deve reagendar custom e disparar no horário certo
        var snoozeBase = new DateTime(2026, 5, 12, 10, 0, 0);
        var snoozeRes = await _reminderService.SnoozeTaskReminderAsync(task.Id, 15, now: snoozeBase);
        snoozeRes.Success.Should().BeTrue();

        (await _reminderService.CheckAndNotifyDueRemindersAsync(user.Id, now: snoozeBase.AddMinutes(10))).Should().BeEmpty();
        var afterSnooze = await _reminderService.CheckAndNotifyDueRemindersAsync(user.Id, now: snoozeBase.AddMinutes(16));
        afterSnooze.Should().ContainSingle(d => d.Reminder.ReminderType == "custom");

        // 4. Parser de protocolo URL (prod e dev)
        var cmdOpen = TaskReminderService.ParseToastProtocolUrl("dailynotes://task/open?id=42");
        cmdOpen.Should().NotBeNull();
        cmdOpen!.Action.Should().Be("open_task");
        cmdOpen.TaskId.Should().Be(42);

        var cmdSnooze = TaskReminderService.ParseToastProtocolUrl("dailynotes-dev://task/snooze?id=42&minutes=15");
        cmdSnooze.Should().NotBeNull();
        cmdSnooze!.Action.Should().Be("snooze_task");
        cmdSnooze.TaskId.Should().Be(42);
        cmdSnooze.Minutes.Should().Be(15);
    }

    [Fact]
    public async Task CalendarService_ClassificacaoAgendamentoVsTarefa_AntiDuplicacaoLegacy_ELembreteOutraData()
    {
        await _initializer.InitializeAsync();
        var user = (await _authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;
        var refNow = new DateTime(2026, 8, 10, 10, 0, 0);

        // 1. Nota no Diário em 10/08
        await _diaryService.SaveEntryAsync(user, user.Id, "2026-08-10", "Reunião de alinhamento trimestral.");

        // 2. Tarefa pura (sem horário e sem lembrete) em 10/08 -> EventType == "task"
        await _taskService.CreateTaskAsync(user.Id, new TaskCreateOrUpdateDto(
            Title: "Organizar pastas",
            DueDate: "2026-08-10"), now: refNow);

        // 3. Tarefa com horário + lembrete customizado em OUTRA data (09/08) -> "schedule" em 10/08 e "task_reminder" em 09/08
        await _taskService.CreateTaskAsync(user.Id, new TaskCreateOrUpdateDto(
            Title: "Reunião Cliente",
            DueDate: "2026-08-10",
            DueTime: "15:00",
            ReminderEnabled: true,
            Reminders: [new TaskReminderInputDto("custom", "2026-08-09", "14:00", 0, "none", true)]), now: refNow);

        // 4. Schedule legado JÁ migrado (com tarefa vinculada por legacy_schedule_id) NÃO pode duplicar!
        await using (var conn = await _factory.OpenConnectionAsync())
        {
            await conn.ExecuteAsync(
                """
                INSERT INTO schedules (id, user_id, title, title_normalized, content, schedule_date, schedule_time, status, priority, created_at, updated_at)
                VALUES (901, @Uid, 'Legado Migrado', 'legado migrado', 'teste', '2026-08-10', '11:00', 'pendente', 'normal', '2026-08-01 09:00:00', '2026-08-01 09:00:00');
                INSERT INTO tarefas (user_id, title, title_normalized, start_date, due_date, due_time, priority, status, reminder_enabled, legacy_schedule_id, created_at, updated_at)
                VALUES (@Uid, 'Legado Migrado', 'legado migrado', '2026-08-01', '2026-08-10', '11:00', 'media', 'pendente', 1, 901, '2026-08-01 09:00:00', '2026-08-01 09:00:00');
                """,
                new { Uid = user.Id });
        }

        var month = await _calendarService.GetEventsForMonthAsync(user.Id, 2026, 8, "all", now: refNow);

        // Dia 09/08 tem apenas o lembrete antecipado customizado
        month["2026-08-09"].Should().ContainSingle(e => e.Source == "task_reminder" && e.EventType == "schedule" && e.TimeStr == "14:00");

        // Dia 10/08 tem: 2 agendamentos (Legado Migrado 11:00 [sem duplicar!] + Reunião Cliente 15:00), 1 tarefa pura, 1 nota do diário
        var day10 = month["2026-08-10"];
        day10.Should().HaveCount(4);
        day10.Count(e => e.Title == "Legado Migrado").Should().Be(1);
        day10.Select(e => e.EventType).Should().Equal("schedule", "schedule", "task", "note");

        var summary = _calendarService.SummarizeEvents(month, "2026-08");
        summary.DaysWithEvents.Should().Be(2);
        summary.Notes.Should().Be(1);
        summary.Schedules.Should().Be(3); // 2 no dia 10 + 1 lembrete no dia 09
        summary.Tasks.Should().Be(1);
        summary.Total.Should().Be(5);
    }

    [Fact]
    public async Task DevDataCopy_DeveLerTarefasHistoricosLembretesECalendarioSemDuplicarSchedulesLegados()
    {
        var devDb = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "dev-data", "data", "diario.db"));
        if (!File.Exists(devDb)) return;

        var paths = AppPaths.ForCustomDatabase(devDb);
        var factory = new SqliteConnectionFactory(paths);
        var taskRepo = new TaskRepository(factory);
        var calRepo = new CalendarRepository(factory);
        var taskService = new TaskService(taskRepo, NullLogger<TaskService>.Instance);
        var calService = new CalendarService(calRepo);

        await using var conn = await factory.OpenConnectionAsync();
        var userId = await conn.ExecuteScalarAsync<long>("SELECT user_id FROM tarefas ORDER BY id LIMIT 1");

        var sw = Stopwatch.StartNew();
        var tasks = await taskService.ListTasksAsync(userId);
        var counts = await taskService.GetSummaryCountsAsync(userId);
        var calEvents = await calService.GetEventsForMonthAsync(userId, 2026, 12);
        sw.Stop();

        tasks.Should().NotBeEmpty();
        counts.Total.Should().Be(tasks.Count);
        tasks.Sum(t => t.HistoryCount).Should().BeGreaterThanOrEqualTo(1);
        calEvents.Should().NotBeNull();
        sw.ElapsedMilliseconds.Should().BeLessThan(350);
    }

    [Fact]
    public async Task AoAbrirAgendamentosETarefas_NaoDeveMostrarTarefasConcluidas_MantendoAcessoNasAbas()
    {
        await _initializer.InitializeAsync();
        var user = (await _authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;
        var refNow = new DateTime(2026, 6, 15, 10, 0, 0);

        var tPendente = (await _taskService.CreateTaskAsync(user.Id, new TaskCreateOrUpdateDto(
            Title: "Tarefa Pendente", DueDate: "2026-06-16", Status: "pendente"), now: refNow)).Value!.Task;
        var tAndamento = (await _taskService.CreateTaskAsync(user.Id, new TaskCreateOrUpdateDto(
            Title: "Tarefa Em Andamento", DueDate: "2026-06-17", Status: "em_andamento"), now: refNow)).Value!.Task;
        var tConcluida = (await _taskService.CreateTaskAsync(user.Id, new TaskCreateOrUpdateDto(
            Title: "Tarefa Concluída", DueDate: "2026-06-14", Status: "concluida"), now: refNow)).Value!.Task;
        var tCancelada = (await _taskService.CreateTaskAsync(user.Id, new TaskCreateOrUpdateDto(
            Title: "Tarefa Cancelada", DueDate: "2026-06-14", Status: "cancelada"), now: refNow)).Value!.Task;

        // 1. Repositório/Serviço: filtro "abertas" exclui concluídas e canceladas
        var abertas = await _taskService.ListTasksAsync(user.Id, new TaskFilterDto(Tab: "abertas"), now: refNow);
        abertas.Select(t => t.Id).Should().BeEquivalentTo([tPendente.Id, tAndamento.Id]);

        var counts = await _taskService.GetSummaryCountsAsync(user.Id, now: refNow);
        counts.Abertas.Should().Be(2);
        counts.Concluidas.Should().Be(1);
        counts.Total.Should().Be(4);

        // 2. SchedulesViewModel ao abrir: inicia em "abertas" e NÃO mostra concluídas
        var dialogMock = Substitute.For<IDialogService>();
        var vm = new SchedulesViewModel(_taskService, _reminderService, _notificationMock, dialogMock);

        await vm.ActivateAsync(user);

        vm.ActiveTabKey.Should().Be(SchedulesViewModel.DefaultTabKey);
        vm.Tasks.Select(c => c.Task.Id).Should().BeEquivalentTo([tPendente.Id, tAndamento.Id]);
        vm.Tasks.Should().NotContain(c => c.IsCompleted || c.IsCanceled);
        vm.ConcluidasCount.Should().Be(1);
        vm.Tabs.First(t => t.Key == "abertas").Count.Should().Be(2);
        vm.Tabs.First(t => t.Key == "abertas").IsActive.Should().BeTrue();

        // 3. Usuário ainda pode consultar tarefas concluídas na aba Concluídas ou Todas
        await vm.SelectTabAsync("concluidas");
        vm.Tasks.Select(c => c.Task.Id).Should().Equal(tConcluida.Id);

        await vm.SelectTabAsync("todas");
        vm.Tasks.Select(c => c.Task.Id).Should().BeEquivalentTo([tPendente.Id, tAndamento.Id, tConcluida.Id, tCancelada.Id]);

        // 4. Ao abrir a seção novamente (ActivateAsync), volta automaticamente para "abertas" sem mostrar concluídas
        await vm.ActivateAsync(user);
        vm.ActiveTabKey.Should().Be("abertas");
        vm.Tasks.Select(c => c.Task.Id).Should().BeEquivalentTo([tPendente.Id, tAndamento.Id]);
        vm.Tasks.Should().NotContain(c => c.Task.Id == tConcluida.Id);

        // 5. Ao concluir uma tarefa aberta, ela desaparece da visão "abertas" e o KPI Concluídas incrementa
        var cardPendente = vm.Tasks.First(c => c.Task.Id == tPendente.Id);
        await vm.ToggleCompleteCommand.ExecuteAsync(cardPendente);
        vm.Tasks.Select(c => c.Task.Id).Should().Equal(tAndamento.Id);
        vm.ConcluidasCount.Should().Be(2);

        // 6. Limpar filtros também mantém a visão padrão sem concluídas
        await vm.SelectTabAsync("concluidas");
        await vm.ClearFiltersCommand.ExecuteAsync(null);
        vm.ActiveTabKey.Should().Be("abertas");
        vm.Tasks.Select(c => c.Task.Id).Should().Equal(tAndamento.Id);
    }
}
