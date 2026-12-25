using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DailyNotes.Desktop.Controls;

public partial class CircularAvatarControl : UserControl
{
    public static readonly DependencyProperty PhotoPathProperty =
        DependencyProperty.Register(nameof(PhotoPath), typeof(string), typeof(CircularAvatarControl),
            new PropertyMetadata(string.Empty, OnVisualPropertyChanged));

    public static readonly DependencyProperty InitialsProperty =
        DependencyProperty.Register(nameof(Initials), typeof(string), typeof(CircularAvatarControl),
            new PropertyMetadata("U", OnVisualPropertyChanged));

    public static readonly DependencyProperty AvatarSizeProperty =
        DependencyProperty.Register(nameof(AvatarSize), typeof(double), typeof(CircularAvatarControl),
            new PropertyMetadata(42.0, OnVisualPropertyChanged));

    public string PhotoPath
    {
        get => (string)GetValue(PhotoPathProperty);
        set => SetValue(PhotoPathProperty, value);
    }

    public string Initials
    {
        get => (string)GetValue(InitialsProperty);
        set => SetValue(InitialsProperty, value);
    }

    public double AvatarSize
    {
        get => (double)GetValue(AvatarSizeProperty);
        set => SetValue(AvatarSizeProperty, value);
    }

    public CircularAvatarControl()
    {
        InitializeComponent();
        RefreshVisual();
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CircularAvatarControl ctrl)
        {
            ctrl.RefreshVisual();
        }
    }

    private void RefreshVisual()
    {
        var size = Math.Max(16.0, AvatarSize);
        AvatarRootGrid.Width = size;
        AvatarRootGrid.Height = size;
        InitialsText.FontSize = Math.Max(11, size * 0.36);

        var path = (PhotoPath ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = Math.Max(160, (int)Math.Ceiling(AvatarSize * 3));
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();

                var brush = new ImageBrush(bitmap)
                {
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center
                };
                RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
                brush.Freeze();

                PhotoEllipse.Fill = brush;
                PhotoEllipse.Visibility = Visibility.Visible;
                FallbackEllipse.Visibility = Visibility.Collapsed;
                InitialsText.Visibility = Visibility.Collapsed;
                return;
            }
            catch
            {
                // Fallback seguro para iniciais caso imagem esteja corrompida/ilegível
            }
        }

        PhotoEllipse.Visibility = Visibility.Collapsed;
        FallbackEllipse.Visibility = Visibility.Visible;
        InitialsText.Visibility = Visibility.Visible;
    }
}
