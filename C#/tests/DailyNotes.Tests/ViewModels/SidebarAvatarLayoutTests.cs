using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Controls;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.ViewModels;
using DailyNotes.Desktop.Views;
using DailyNotes.Domain.Entities;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace DailyNotes.Tests.ViewModels;

[Collection(WpfTestCollection.Name)]
public sealed class SidebarAvatarLayoutTests : IDisposable
{
    private readonly string _tempDir;

    public SidebarAvatarLayoutTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesAvatarLayoutTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void CircularAvatarControl_DeveRenderizarProporcionalECentralizadoParaFotosQuadradaPaisagemERetrato()
    {
        var squarePath = SaveSolidPng("square.png", 240, 240, Colors.CornflowerBlue);
        var landscapePath = SaveSolidPng("landscape.png", 640, 240, Colors.MediumSeaGreen);
        var portraitPath = SaveSolidPng("portrait.png", 240, 640, Colors.MediumPurple);

        RunOnStaThread(() =>
        {
            EnsureAppResourcesLoaded();

            foreach (var photoPath in new[] { squarePath, landscapePath, portraitPath })
            {
                var avatar = new CircularAvatarControl
                {
                    PhotoPath = photoPath,
                    Initials = "JG",
                    AvatarSize = 36
                };

                avatar.Measure(new Size(100, 100));
                avatar.Arrange(new Rect(0, 0, 100, 100));

                avatar.PhotoEllipse.Visibility.Should().Be(Visibility.Visible);
                avatar.FallbackEllipse.Visibility.Should().Be(Visibility.Collapsed);
                avatar.DesiredSize.Width.Should().Be(36);
                avatar.DesiredSize.Height.Should().Be(36);

                var brush = avatar.PhotoEllipse.Fill.Should().BeOfType<ImageBrush>().Subject;
                brush.Stretch.Should().Be(Stretch.UniformToFill);
                brush.AlignmentX.Should().Be(AlignmentX.Center);
                brush.AlignmentY.Should().Be(AlignmentY.Center);
            }
        });
    }

    [Fact]
    public void MainWindow_MenuRecolhidoEExpandido_DeveExibirFotoTotalmenteVisivelCentralizadaESemCortes()
    {
        var landscapePhoto = SaveSolidPng("perfil_wide.png", 600, 300, Colors.RoyalBlue);

        RunOnStaThread(() =>
        {
            EnsureAppResourcesLoaded();

            var vm = CreateMainWindowViewModel();
            vm.CurrentUser = new User
            {
                Id = 1,
                Username = "jeovana",
                FullName = "Jeovana Silva",
                Role = "admin"
            };
            vm.ProfilePhotoPath = landscapePhoto;

            var window = new MainWindow(vm);
            window.ApplyTemplate();

            // 1. Estado EXPANDIDO: preserva tamanho 44px, padding 10 e alinhamento à esquerda
            vm.IsSidebarCollapsed = false;
            var rootContent = (FrameworkElement)window.Content;
            rootContent.Measure(new Size(1240, 780));
            rootContent.Arrange(new Rect(0, 0, 1240, 780));
            rootContent.UpdateLayout();

            window.UserProfileCardBorder.Padding.Should().Be(new Thickness(10));
            window.BtnProfileAvatar.HorizontalAlignment.Should().Be(HorizontalAlignment.Left);
            window.BtnProfileAvatar.ActualWidth.Should().BeApproximately(44, 0.5);
            window.BtnProfileAvatar.ActualHeight.Should().BeApproximately(44, 0.5);

            // 2. Estado RECOLHIDO (SidebarWidth = 76px): foto totalmente dentro do card, proporcional e centralizada!
            vm.IsSidebarCollapsed = true;
            rootContent.Measure(new Size(1240, 780));
            rootContent.Arrange(new Rect(0, 0, 1240, 780));
            rootContent.UpdateLayout();

            window.UserProfileCardBorder.Padding.Should().Be(new Thickness(4, 6, 4, 6));
            window.BtnProfileAvatar.HorizontalAlignment.Should().Be(HorizontalAlignment.Center);

            var cardWidth = window.UserProfileCardBorder.ActualWidth;
            var cardInnerWidth = cardWidth
                                 - window.UserProfileCardBorder.BorderThickness.Left
                                 - window.UserProfileCardBorder.BorderThickness.Right
                                 - window.UserProfileCardBorder.Padding.Left
                                 - window.UserProfileCardBorder.Padding.Right;

            var avatarW = window.BtnProfileAvatar.ActualWidth;
            var avatarH = window.BtnProfileAvatar.ActualHeight;

            avatarW.Should().BeGreaterThanOrEqualTo(32);
            avatarW.Should().BeLessThanOrEqualTo(cardInnerWidth, "o avatar não pode ultrapassar a largura interna do card nem ser cortado");
            avatarW.Should().BeApproximately(avatarH, 0.5, "a foto circular deve permanecer 100% proporcional (1:1)");

            // Verifica centralização horizontal exata do avatar dentro do card recolhido
            var avatarTopLeft = window.BtnProfileAvatar.TranslatePoint(new Point(0, 0), window.UserProfileCardBorder);
            var avatarCenterX = avatarTopLeft.X + (avatarW / 2.0);
            var cardCenterX = cardWidth / 2.0;

            avatarTopLeft.X.Should().BeGreaterThanOrEqualTo(0, "não pode haver corte à esquerda");
            (avatarTopLeft.X + avatarW).Should().BeLessThanOrEqualTo(cardWidth, "não pode haver corte à direita");
            avatarCenterX.Should().BeApproximately(cardCenterX, 1.0, "o avatar deve estar centralizado horizontalmente no menu recolhido");

            // 3. Volta para EXPANDIDO: garante que nada foi alterado no estado expandido
            vm.IsSidebarCollapsed = false;
            rootContent.Measure(new Size(1240, 780));
            rootContent.Arrange(new Rect(0, 0, 1240, 780));
            rootContent.UpdateLayout();

            window.UserProfileCardBorder.Padding.Should().Be(new Thickness(10));
            window.BtnProfileAvatar.HorizontalAlignment.Should().Be(HorizontalAlignment.Left);
            window.BtnProfileAvatar.ActualWidth.Should().BeApproximately(44, 0.5);
        });
    }

    private static MainWindowViewModel CreateMainWindowViewModel()
    {
        var sp = Substitute.For<IServiceProvider>();
        var auth = Substitute.For<IAuthenticationService>();
        var settings = Substitute.For<ISettingsService>();
        var reminders = Substitute.For<ITaskReminderService>();
        var backup = Substitute.For<IBackupService>();
        var theme = Substitute.For<IThemeManager>();
        var dialog = Substitute.For<IDialogService>();
        var paths = Substitute.For<IAppPaths>();
        paths.AppName.Returns("Anotações Inteligente");
        paths.AppVersion.Returns("2.0.0");

        var loginVm = new LoginViewModel(auth, paths);
        return new MainWindowViewModel(sp, auth, settings, reminders, backup, theme, dialog, paths, loginVm);
    }

    private string SaveSolidPng(string fileName, int width, int height, Color color)
    {
        var stride = width * 4;
        var pixels = new byte[height * stride];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }

        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        var path = Path.Combine(_tempDir, fileName);
        using var fs = File.Create(path);
        encoder.Save(fs);
        return path;
    }

    private static void EnsureAppResourcesLoaded()
    {
        if (System.Windows.Application.Current is null)
        {
            _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        }

        var appResources = System.Windows.Application.Current!.Resources;
        if (!appResources.Contains("SecondaryButtonStyle"))
        {
            var dict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/AnotacoesInteligente;component/Themes/AppStyles.xaml", UriKind.Absolute)
            };
            appResources.MergedDictionaries.Add(dict);
        }

        if (!appResources.Contains("BoolToVis"))
        {
            appResources["BoolToVis"] = new DailyNotes.Desktop.Converters.BoolToVisibilityConverter();
            appResources["InvBoolToVis"] = new DailyNotes.Desktop.Converters.BoolToVisibilityConverter { Invert = true };
            appResources["InvBool"] = new DailyNotes.Desktop.Converters.InverseBoolConverter();
            appResources["ActiveTag"] = new DailyNotes.Desktop.Converters.ActiveSectionTagConverter();
            appResources["StrToVis"] = new DailyNotes.Desktop.Converters.StringNotEmptyToVisibilityConverter();
            appResources["StringNotEmptyToVis"] = new DailyNotes.Desktop.Converters.StringNotEmptyToVisibilityConverter();
            appResources["HexToBrush"] = new DailyNotes.Desktop.Converters.HexToBrushConverter();
            appResources["StyleToWeight"] = new DailyNotes.Desktop.Converters.FontWeightFromStyleConverter();
        }
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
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
}
