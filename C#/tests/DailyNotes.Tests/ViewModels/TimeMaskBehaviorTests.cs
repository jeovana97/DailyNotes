using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DailyNotes.Desktop.Controls;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.ViewModels;

[Collection(WpfTestCollection.Name)]
public sealed class TimeMaskBehaviorTests
{
    [Theory]
    [InlineData("", false, "")]
    [InlineData("1", false, "1")]
    [InlineData("14", false, "14")]
    [InlineData("14", true, "14:")]
    [InlineData("143", true, "14:3")]
    [InlineData("1430", true, "14:30")]
    [InlineData("0900", true, "09:00")]
    [InlineData("09000", false, "09:00")]
    public void FormatTimeDigits_DeveFormatarCorretamenteComESemSeparadorFinal(string digits, bool trailing, string expected)
    {
        TimeMaskBehavior.FormatTimeDigits(digits, trailing).Should().Be(expected);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("0", true)]
    [InlineData("2", true)]
    [InlineData("3", false)]
    [InlineData("23", true)]
    [InlineData("24", false)]
    [InlineData("145", true)]
    [InlineData("146", false)]
    [InlineData("2359", true)]
    [InlineData("2360", false)]
    public void IsPlausibleTimePrefix_DeveValidarPreventivamenteHorasEMinutos(string digits, bool expected)
    {
        TimeMaskBehavior.IsPlausibleTimePrefix(digits).Should().Be(expected);
    }

    [Theory]
    [InlineData("0900", "09:00")]
    [InlineData("09000", "09:00")]
    [InlineData("9:5", "09:05")]
    [InlineData("9:30", "09:30")]
    [InlineData("14h30", "14:30")]
    [InlineData("14H05", "14:05")]
    [InlineData("08:45:12", "08:45")]
    [InlineData("25:99", "2")]
    [InlineData("abc", "")]
    public void NormalizePastedTime_DeveNormalizarFormatosComunsEFiltrarInvalidos(string raw, string expected)
    {
        TimeMaskBehavior.NormalizePastedTime(raw).Should().Be(expected);
    }

    [Fact]
    public void TextBoxComTimeMask_DeveFormatarDigitacaoZeroAEsquerdaBloqueioInvalidoEColagem()
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                var tb = new TextBox();
                TimeMaskBehavior.SetIsEnabled(tb, true);

                tb.MaxLength.Should().Be(5);

                // Simula atribuição direta de "09000" -> máscara corrige para "09:00"
                tb.Text = "09000";
                tb.Text.Should().Be("09:00");

                // Simula digitação sequencial "0", "9", "0", "0", "0" (5º dígito é ignorado!)
                tb.Text = string.Empty;
                SendTextInput(tb, "0");
                tb.Text.Should().Be("0");
                SendTextInput(tb, "9");
                tb.Text.Should().Be("09:");
                SendTextInput(tb, "0");
                tb.Text.Should().Be("09:0");
                SendTextInput(tb, "0");
                tb.Text.Should().Be("09:00");
                SendTextInput(tb, "0");
                tb.Text.Should().Be("09:00");

                // Auto-zero inteligente ao digitar "9" no campo vazio -> "09:" -> "3", "0" -> "09:30"
                tb.Text = string.Empty;
                SendTextInput(tb, "9");
                tb.Text.Should().Be("09:");
                SendTextInput(tb, "3");
                SendTextInput(tb, "0");
                tb.Text.Should().Be("09:30");

                // Bloqueia minuto >= 60 (ex.: "14:6") e letras
                tb.Text = string.Empty;
                SendTextInput(tb, "1");
                SendTextInput(tb, "4");
                tb.Text.Should().Be("14:");
                SendTextInput(tb, "6");
                tb.Text.Should().Be("14:");
                SendTextInput(tb, "a");
                tb.Text.Should().Be("14:");
                SendTextInput(tb, "5");
                SendTextInput(tb, "9");
                tb.Text.Should().Be("14:59");

                // Separador ':' após 1 dígito ("2:") -> "02:"
                tb.Text = string.Empty;
                SendTextInput(tb, "2");
                SendTextInput(tb, ":");
                tb.Text.Should().Be("02:");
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

    private static void SendTextInput(TextBox tb, string text)
    {
        var composition = new TextComposition(InputManager.Current, tb, text);
        var args = new TextCompositionEventArgs(InputManager.Current.PrimaryKeyboardDevice, composition)
        {
            RoutedEvent = UIElement.PreviewTextInputEvent
        };
        tb.RaiseEvent(args);
    }
}
