using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using DailyNotes.Desktop.Controls;
using DailyNotes.Desktop.Themes;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.ViewModels;

[Collection(WpfTestCollection.Name)]
public sealed partial class XamlResourceIntegrityTests
{
    [Fact]
    public void TodosOsStaticResourceNosArquivosXamlDevemExistirDefinidos()
    {
        var desktopDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "DailyNotes.Desktop"));
        Directory.Exists(desktopDir).Should().BeTrue($"pasta do Desktop deveria existir em {desktopDir}");

        var xamlFiles = Directory.GetFiles(desktopDir, "*.xaml", SearchOption.AllDirectories);
        xamlFiles.Should().NotBeEmpty();

        var definedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in xamlFiles)
        {
            var content = File.ReadAllText(file);
            foreach (Match m in DefinedKeyRegex().Matches(content))
            {
                definedKeys.Add(m.Groups[1].Value);
            }
        }

        var missing = new List<string>();
        foreach (var file in xamlFiles)
        {
            var lines = File.ReadAllLines(file);
            var rel = Path.GetRelativePath(desktopDir, file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match m in StaticResourceUsageRegex().Matches(lines[i]))
                {
                    var key = m.Groups[1].Value;
                    if (!definedKeys.Contains(key))
                    {
                        missing.Add($"{rel}:{i + 1} -> '{key}'");
                    }
                }
            }
        }

        missing.Should().BeEmpty("todo StaticResource referenciado em XAML precisa existir com nome exato (case-sensitive)");
    }

    [Fact]
    public void EstilosCompartilhadosDeComboBoxEDatePicker_DevemAplicarTemplateModernoEResponderATrocaDeTema()
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                var appResources = EnsureAppResourcesLoaded();

                appResources.Contains(typeof(ComboBox)).Should().BeTrue();
                appResources.Contains(typeof(ComboBoxItem)).Should().BeTrue();
                appResources.Contains(typeof(DatePicker)).Should().BeTrue();
                appResources.Contains("ModernComboBoxStyle").Should().BeTrue();
                appResources.Contains("ToolbarComboBoxStyle").Should().BeTrue();

                var themeManager = new ThemeManager();
                var lightTheme = ThemePresets.GetPreset("roxo");
                var darkTheme = ThemePresets.GetPreset("escuro");

                var lightSettings = AppSettings.CreateDefault();
                lightSettings.Tema = lightTheme.Key;
                lightSettings.CorFundo = lightTheme.CorFundo;
                lightSettings.CorPainel = lightTheme.CorPainel;
                lightSettings.CorMenu = lightTheme.CorMenu;
                lightSettings.CorBotao = lightTheme.CorBotao;
                lightSettings.CorTexto = lightTheme.CorTexto;
                lightSettings.CorDestaque = lightTheme.CorDestaque;
                lightSettings.CorBorda = lightTheme.CorBorda;
                themeManager.ApplySettings(lightSettings);

                var host = new StackPanel();
                var folderCombo = new ComboBox { ItemsSource = new[] { "Sem pasta (Raiz)", "Trabalho" }, SelectedIndex = 0 };
                var editableCombo = new ComboBox { IsEditable = true, ItemsSource = new[] { "Geral", "Urgente" } };
                var datePicker = new DatePicker { SelectedDate = new DateTime(2026, 12, 21) };
                var editor = new RichNoteEditor();

                host.Children.Add(folderCombo);
                host.Children.Add(editableCombo);
                host.Children.Add(datePicker);
                host.Children.Add(editor);

                folderCombo.ApplyTemplate();
                editableCombo.ApplyTemplate();
                datePicker.ApplyTemplate();
                editor.CboFontFamily.ApplyTemplate();
                editor.CboFontSize.ApplyTemplate();

                editor.CboFontFamily.Style.Should().BeSameAs(appResources["ToolbarComboBoxStyle"]);
                editor.CboFontSize.Style.Should().BeSameAs(appResources["ToolbarComboBoxStyle"]);
                editor.CboFontFamily.Height.Should().Be(30);
                editor.CboFontSize.Height.Should().Be(30);

                // Aplica tokens de tema no escopo do host (simulando a árvore viva da MainWindow)
                // e confirma atualização reativa via DynamicResource sem recriar controles
                host.Resources["SecondaryButtonBgBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(lightTheme.CorBotao));
                host.Resources["BorderBrushToken"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(lightTheme.CorBorda));

                var lightToolbarBg = ((SolidColorBrush)editor.CboFontFamily.Background).Color;
                lightToolbarBg.Should().Be((Color)ColorConverter.ConvertFromString(lightTheme.CorBotao));
                ((SolidColorBrush)folderCombo.BorderBrush).Color.Should().Be((Color)ColorConverter.ConvertFromString(lightTheme.CorBorda));

                // Troca para tema Escuro -> controles conectados devem refletir instantaneamente
                host.Resources["SecondaryButtonBgBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(darkTheme.CorBotao));
                host.Resources["BorderBrushToken"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(darkTheme.CorBorda));

                var darkToolbarBg = ((SolidColorBrush)editor.CboFontFamily.Background).Color;
                darkToolbarBg.Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorBotao));
                darkToolbarBg.Should().NotBe(lightToolbarBg);

                var darkFolderBorder = ((SolidColorBrush)folderCombo.BorderBrush).Color;
                darkFolderBorder.Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorBorda));
                ((SolidColorBrush)datePicker.BorderBrush).Color.Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorBorda));

                // Também valida que o ThemeManager atualiza os recursos globais corretamente
                var darkSettings = AppSettings.CreateDefault();
                darkSettings.Tema = darkTheme.Key;
                darkSettings.CorFundo = darkTheme.CorFundo;
                darkSettings.CorPainel = darkTheme.CorPainel;
                darkSettings.CorMenu = darkTheme.CorMenu;
                darkSettings.CorBotao = darkTheme.CorBotao;
                darkSettings.CorTexto = darkTheme.CorTexto;
                darkSettings.CorDestaque = darkTheme.CorDestaque;
                darkSettings.CorBorda = darkTheme.CorBorda;
                themeManager.ApplySettings(darkSettings);

                ((SolidColorBrush)appResources["SecondaryButtonBgBrush"]).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorBotao));
                ((SolidColorBrush)appResources["BorderBrushToken"]).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorBorda));
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    [Fact]
    public void CalendarioDoDatePicker_DeveUsarLayoutTematicoCompletoEResponderATrocaDeTema()
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                var appResources = EnsureAppResourcesLoaded();

                appResources.Contains(typeof(Calendar)).Should().BeTrue();
                appResources.Contains(typeof(ToolTip)).Should().BeTrue();
                appResources.Contains("ModernCalendarStyle").Should().BeTrue();
                appResources.Contains("ModernDatePickerCalendarStyle").Should().BeTrue();
                appResources.Contains("ModernCalendarItemStyle").Should().BeTrue();
                appResources.Contains("ModernCalendarDayButtonStyle").Should().BeTrue();
                appResources.Contains("ModernCalendarButtonStyle").Should().BeTrue();
                appResources.Contains("ModernDatePickerStyle").Should().BeTrue();

                var themeManager = new ThemeManager();
                var purpleTheme = ThemePresets.GetPreset("roxo");
                var darkTheme = ThemePresets.GetPreset("escuro");

                var purpleSettings = AppSettings.CreateDefault(themeKey: "roxo");
                themeManager.ApplySettings(purpleSettings);

                var host = new StackPanel();
                var datePicker = new DatePicker
                {
                    SelectedDate = new DateTime(2026, 12, 21),
                    MinWidth = 138,
                    MaxWidth = 190
                };
                host.Children.Add(datePicker);
                datePicker.ApplyTemplate();

                datePicker.CalendarStyle.Should().BeSameAs(appResources["ModernDatePickerCalendarStyle"]);

                var popup = datePicker.Template.FindName("PART_Popup", datePicker) as Popup;
                popup.Should().NotBeNull();
                popup!.Child.Should().BeOfType<Calendar>();

                var calendar = (Calendar)popup.Child!;
                calendar.Style.Should().BeSameAs(appResources["ModernDatePickerCalendarStyle"]);
                calendar.CalendarItemStyle.Should().BeSameAs(appResources["ModernCalendarItemStyle"]);
                calendar.CalendarDayButtonStyle.Should().BeSameAs(appResources["ModernCalendarDayButtonStyle"]);
                calendar.CalendarButtonStyle.Should().BeSameAs(appResources["ModernCalendarButtonStyle"]);

                // Vincula o calendário a um container temporário na árvore de teste para materializar
                // o template e validar cores dinâmicas em tempo real
                calendar.ApplyTemplate();
                var calendarItem = calendar.Template.FindName("PART_CalendarItem", calendar) as CalendarItem;
                calendarItem.Should().NotBeNull();
                calendarItem!.ApplyTemplate();

                calendarItem.Template.FindName("PART_PreviousButton", calendarItem).Should().BeOfType<Button>();
                calendarItem.Template.FindName("PART_HeaderButton", calendarItem).Should().BeOfType<Button>();
                calendarItem.Template.FindName("PART_NextButton", calendarItem).Should().BeOfType<Button>();
                var monthView = calendarItem.Template.FindName("PART_MonthView", calendarItem) as Grid;
                var yearView = calendarItem.Template.FindName("PART_YearView", calendarItem) as Grid;
                monthView.Should().NotBeNull();
                yearView.Should().NotBeNull();

                // Valida o DataTemplate temático dos títulos de dias da semana (D S T Q Q S S) em Template.Resources
                calendarItem.Template.Resources.Contains(CalendarItem.DayTitleTemplateResourceKey).Should().BeTrue();
                calendarItem.Template.Resources[CalendarItem.DayTitleTemplateResourceKey].Should().BeOfType<DataTemplate>();

                // Garante layout medido para materializar cabeçalhos dos dias da semana e os 42 CalendarDayButton
                calendar.Measure(new Size(400, 400));
                calendar.Arrange(new Rect(0, 0, 320, 320));
                calendar.UpdateLayout();

                // 7 cabeçalhos de dia da semana (linha 0: TextBlock criado via DayTitleTemplate) + 42 células de dia (linhas 1..6)
                var dayHeaders = monthView!.Children.OfType<TextBlock>().ToList();
                dayHeaders.Should().HaveCount(7);
                dayHeaders.Should().OnlyContain(tb => !string.IsNullOrWhiteSpace(tb.Text));

                var dayButtons = monthView.Children.OfType<CalendarDayButton>().ToList();
                dayButtons.Should().HaveCount(42);

                var selectedDay = dayButtons.Single(b => b.IsSelected);
                selectedDay.ApplyTemplate();
                var selectedDayBorder = selectedDay.Template.FindName("DayBorder", selectedDay) as Border;
                var selectedDayText = selectedDay.Template.FindName("NormalText", selectedDay) as ContentPresenter;
                selectedDayBorder.Should().NotBeNull();
                selectedDayText.Should().NotBeNull();

                // Aplica tokens do tema Roxo no host (simulando a árvore viva da MainWindow)
                host.Resources["PanelBgBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(purpleTheme.CorPainel));
                host.Resources["BorderBrushToken"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(purpleTheme.CorBorda));
                host.Resources["PrimaryBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(purpleTheme.CorDestaque));
                host.Resources["PrimaryFgBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(WcagContrastCalculator.ContrastTextColor(purpleTheme.CorDestaque)));

                // No tema Roxo, fundo do dia selecionado = PrimaryBrush (#7C3AED) e texto = PrimaryFgBrush (#FFFFFF)
                ((SolidColorBrush)selectedDayBorder!.Background).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(purpleTheme.CorDestaque));
                ((SolidColorBrush)TextElement.GetForeground(selectedDayText!)).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(WcagContrastCalculator.ContrastTextColor(purpleTheme.CorDestaque)));
                ((SolidColorBrush)calendar.Background).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(purpleTheme.CorPainel));

                // Troca para tema Escuro -> fundo do calendário, borda e dia selecionado atualizam instantaneamente via DynamicResource
                host.Resources["PanelBgBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(darkTheme.CorPainel));
                host.Resources["BorderBrushToken"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(darkTheme.CorBorda));
                host.Resources["PrimaryBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(darkTheme.CorDestaque));
                host.Resources["PrimaryFgBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(WcagContrastCalculator.ContrastTextColor(darkTheme.CorDestaque)));

                ((SolidColorBrush)calendar.Background).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorPainel));
                ((SolidColorBrush)calendar.BorderBrush).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorBorda));
                ((SolidColorBrush)selectedDayBorder.Background).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorDestaque));

                // Também valida atualização via ThemeManager nos recursos globais da aplicação
                var darkSettings = AppSettings.CreateDefault(themeKey: "escuro");
                themeManager.ApplySettings(darkSettings);
                ((SolidColorBrush)appResources["PanelBgBrush"]).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorPainel));
                ((SolidColorBrush)appResources["CalendarTodayBgBrush"]).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(
                        WcagContrastCalculator.BlendColors(darkTheme.CorDestaque, darkTheme.CorPainel, 0.25)));

                // Modo Year e Decade devem exibir a grade anual/decadal com CalendarButton temáticos
                calendar.DisplayMode = CalendarMode.Year;
                calendar.UpdateLayout();
                yearView!.Visibility.Should().Be(Visibility.Visible);
                monthView.Visibility.Should().Be(Visibility.Collapsed);
                yearView.Children.OfType<CalendarButton>().Should().HaveCount(12);

                calendar.DisplayMode = CalendarMode.Decade;
                calendar.UpdateLayout();
                yearView.Visibility.Should().Be(Visibility.Visible);
                monthView.Visibility.Should().Be(Visibility.Collapsed);

                calendar.DisplayMode = CalendarMode.Month;
                calendar.UpdateLayout();
                monthView.Visibility.Should().Be(Visibility.Visible);
                yearView.Visibility.Should().Be(Visibility.Collapsed);

                // Valida que o formato é curto (DD/MM/AAAA) e não corta o ano na largura mínima configurada
                datePicker.SelectedDateFormat.Should().Be(DatePickerFormat.Short);
                datePicker.Measure(new Size(300, 60));
                datePicker.Arrange(new Rect(0, 0, datePicker.DesiredSize.Width, datePicker.DesiredSize.Height));
                datePicker.UpdateLayout();
                var textBox = datePicker.Template.FindName("PART_TextBox", datePicker) as DatePickerTextBox;
                textBox.Should().NotBeNull();
                textBox!.Text.Should().Contain("2026");
                textBox.Text.Length.Should().BeLessThanOrEqualTo(12);
                textBox.ApplyTemplate();
                var contentHost = textBox.Template.FindName("PART_ContentHost", textBox) as ScrollViewer;
                contentHost.Should().NotBeNull();
                contentHost!.ExtentWidth.Should().BeLessThanOrEqualTo(contentHost.ViewportWidth + 0.5);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    [Fact]
    public void CheckBoxCompartilhado_DeveAplicarTemplateModernoEResponderATrocaDeTema()
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                var appResources = EnsureAppResourcesLoaded();

                appResources.Contains(typeof(CheckBox)).Should().BeTrue();
                appResources.Contains("ModernCheckBoxStyle").Should().BeTrue();

                var purpleTheme = ThemePresets.GetPreset("roxo");
                var darkTheme = ThemePresets.GetPreset("escuro");

                var host = new StackPanel();
                host.Resources["InputBgBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(purpleTheme.CorPainel));
                host.Resources["BorderBrushToken"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(purpleTheme.CorBorda));
                host.Resources["PrimaryBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(purpleTheme.CorDestaque));
                host.Resources["PrimaryFgBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(WcagContrastCalculator.ContrastTextColor(purpleTheme.CorDestaque)));
                host.Resources["TextPrimaryBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(purpleTheme.CorTexto));

                var checkedBox = new CheckBox { Content = "Auto-salvar (5s)", IsChecked = true };
                var uncheckedBox = new CheckBox { Content = "Desmarcado", IsChecked = false };
                var indeterminateBox = new CheckBox { Content = "Parcial", IsThreeState = true, IsChecked = null };

                host.Children.Add(checkedBox);
                host.Children.Add(uncheckedBox);
                host.Children.Add(indeterminateBox);

                checkedBox.ApplyTemplate();
                uncheckedBox.ApplyTemplate();
                indeterminateBox.ApplyTemplate();

                var checkedBorder = checkedBox.Template.FindName("CheckBoxBorder", checkedBox) as Border;
                var checkMark = checkedBox.Template.FindName("CheckMark", checkedBox) as System.Windows.Shapes.Path;
                var uncheckedBorder = uncheckedBox.Template.FindName("CheckBoxBorder", uncheckedBox) as Border;
                var uncheckedMark = uncheckedBox.Template.FindName("CheckMark", uncheckedBox) as System.Windows.Shapes.Path;
                var indeterminateMark = indeterminateBox.Template.FindName("IndeterminateMark", indeterminateBox) as Border;

                checkedBorder.Should().NotBeNull();
                checkMark.Should().NotBeNull();
                uncheckedBorder.Should().NotBeNull();
                uncheckedMark.Should().NotBeNull();
                indeterminateMark.Should().NotBeNull();

                // Estado marcado no tema Roxo: fundo PrimaryBrush (#7C3AED), marca visível em PrimaryFgBrush (#FFFFFF)
                checkMark!.Visibility.Should().Be(Visibility.Visible);
                ((SolidColorBrush)checkedBorder!.Background).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(purpleTheme.CorDestaque));
                ((SolidColorBrush)checkMark.Stroke).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(WcagContrastCalculator.ContrastTextColor(purpleTheme.CorDestaque)));

                // Estado desmarcado: fundo InputBgBrush, borda BorderBrushToken, marca oculta
                uncheckedMark!.Visibility.Should().Be(Visibility.Collapsed);
                ((SolidColorBrush)uncheckedBorder!.BorderBrush).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(purpleTheme.CorBorda));

                // Estado indeterminado: traço central visível
                indeterminateMark!.Visibility.Should().Be(Visibility.Visible);

                // Troca dinâmica para tema Escuro -> atualiza instantaneamente via DynamicResource
                host.Resources["BorderBrushToken"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(darkTheme.CorBorda));
                host.Resources["PrimaryBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(darkTheme.CorDestaque));
                host.Resources["PrimaryFgBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(WcagContrastCalculator.ContrastTextColor(darkTheme.CorDestaque)));

                ((SolidColorBrush)checkedBorder.Background).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorDestaque));
                ((SolidColorBrush)uncheckedBorder.BorderBrush).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(darkTheme.CorBorda));
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    [Fact]
    public void BarrasDeRolagemMinimalistas_DevemSerFinasArredondadasTematicasEComArrasteHabilitado()
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                var appResources = EnsureAppResourcesLoaded();

                appResources.Contains(typeof(ScrollBar)).Should().BeTrue();
                appResources.Contains(typeof(ScrollViewer)).Should().BeTrue();
                appResources.Contains("ModernScrollBarStyle").Should().BeTrue();
                appResources.Contains("ModernScrollViewerStyle").Should().BeTrue();

                var themeManager = new ThemeManager();
                var purpleSettings = AppSettings.CreateDefault(themeKey: "roxo");
                themeManager.ApplySettings(purpleSettings);

                appResources.Contains("ScrollBarThumbBrush").Should().BeTrue();
                appResources.Contains("ScrollBarThumbHoverBrush").Should().BeTrue();
                appResources.Contains("ScrollBarThumbDragBrush").Should().BeTrue();
                appResources.Contains("ScrollBarTrackHoverBrush").Should().BeTrue();

                var purpleThumbColor = ((SolidColorBrush)appResources["ScrollBarThumbBrush"]).Color;

                var host = new StackPanel();
                var scrollViewer = new ScrollViewer
                {
                    Width = 220,
                    Height = 140,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
                    Content = new Border { Width = 600, Height = 500 }
                };
                var listBox = new ListBox
                {
                    Width = 220,
                    Height = 120,
                    ItemsSource = Enumerable.Range(1, 40).Select(i => $"Item {i}").ToList()
                };
                var editor = new RichNoteEditor { Width = 300, Height = 160 };

                host.Children.Add(scrollViewer);
                host.Children.Add(listBox);
                host.Children.Add(editor);

                host.Measure(new Size(400, 600));
                host.Arrange(new Rect(0, 0, 400, 600));
                host.UpdateLayout();

                scrollViewer.ApplyTemplate();
                var vBar = scrollViewer.Template.FindName("PART_VerticalScrollBar", scrollViewer) as ScrollBar;
                var hBar = scrollViewer.Template.FindName("PART_HorizontalScrollBar", scrollViewer) as ScrollBar;
                vBar.Should().NotBeNull();
                hBar.Should().NotBeNull();

                // Largura vertical e altura horizontal reduzidas (9px vs 17px padrão Windows) e discretas em repouso
                vBar!.Width.Should().Be(9);
                hBar!.Height.Should().Be(9);
                vBar.Opacity.Should().BeLessThan(0.75, "em repouso a barra deve ficar discreta");
                hBar.Opacity.Should().BeLessThan(0.75, "em repouso a barra deve ficar discreta");

                // Track vertical e horizontal devem permanecer habilitados para arraste contínuo e com direção correta
                vBar.ApplyTemplate();
                hBar.ApplyTemplate();
                var vTrack = vBar.Template.FindName("PART_Track", vBar) as Track;
                var hTrack = hBar.Template.FindName("PART_Track", hBar) as Track;
                vTrack.Should().NotBeNull();
                hTrack.Should().NotBeNull();
                vTrack!.IsEnabled.Should().BeTrue();
                hTrack!.IsEnabled.Should().BeTrue();
                vTrack.IsDirectionReversed.Should().BeTrue();
                hTrack.IsDirectionReversed.Should().BeFalse();

                // Thumb arredondado com área de pega confortável (MinHeight/MinWidth >= 28) e cor temática
                vTrack.Thumb.Should().NotBeNull();
                hTrack.Thumb.Should().NotBeNull();
                vTrack.Thumb!.MinHeight.Should().BeGreaterThanOrEqualTo(28);
                hTrack.Thumb!.MinWidth.Should().BeGreaterThanOrEqualTo(28);

                vTrack.Thumb.ApplyTemplate();
                var vThumbPill = vTrack.Thumb.Template.FindName("ThumbPill", vTrack.Thumb) as Border;
                vThumbPill.Should().NotBeNull();
                vThumbPill!.Width.Should().BeLessThanOrEqualTo(5);
                vThumbPill.CornerRadius.TopLeft.Should().BeGreaterThan(0);

                // Troca para tema Escuro -> tokens de ScrollBar atualizam dinamicamente
                var darkSettings = AppSettings.CreateDefault(themeKey: "escuro");
                themeManager.ApplySettings(darkSettings);

                var darkThumbColor = ((SolidColorBrush)appResources["ScrollBarThumbBrush"]).Color;
                darkThumbColor.Should().NotBe(purpleThumbColor);
                ((SolidColorBrush)appResources["ScrollBarThumbDragBrush"]).Color
                    .Should().Be((Color)ColorConverter.ConvertFromString(ThemePresets.GetPreset("escuro").CorDestaque));

                // Verifica propagação reativa via DynamicResource no host
                host.Resources["ScrollBarThumbBrush"] = new SolidColorBrush(darkThumbColor);
                ((SolidColorBrush)vThumbPill.Background).Color.Should().Be(darkThumbColor);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private static readonly object WpfInitLock = new();

    private static ResourceDictionary EnsureAppResourcesLoaded()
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
                    // Outro teste paralelo acabou de inicializar Application.Current neste AppDomain
                }
            }

            var appResources = System.Windows.Application.Current!.Resources;
            if (!appResources.Contains("ModernScrollBarStyle"))
            {
                var dict = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/AnotacoesInteligente;component/Themes/AppStyles.xaml", UriKind.Absolute)
                };
                appResources.MergedDictionaries.Add(dict);
            }

            return appResources;
        }
    }

    [GeneratedRegex(@"x:Key=""([^""]+)""")]
    private static partial Regex DefinedKeyRegex();

    [GeneratedRegex(@"\{StaticResource\s+([^\}\s,]+)")]
    private static partial Regex StaticResourceUsageRegex();
}
