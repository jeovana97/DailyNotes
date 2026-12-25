using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DailyNotes.Desktop.Services;
using Microsoft.Win32;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class ImageViewerDialog : Window
{
    private readonly string _absolutePath;
    private readonly string _relativePath;
    private readonly string _displayName;
    private readonly IRichClipboardService? _clipboardService;

    private double _zoom = 1.0;
    private bool _fitMode = true;

    public ImageViewerDialog(
        string absolutePath,
        string relativePath,
        string displayName,
        IRichClipboardService? clipboardService = null)
    {
        InitializeComponent();
        _absolutePath = absolutePath;
        _relativePath = relativePath;
        _displayName = displayName;
        _clipboardService = clipboardService;

        Title = $"Imagem — {displayName}";
        LoadImage();
        SizeChanged += (_, _) => { if (_fitMode) ApplyFitZoom(); };
    }

    private void LoadImage()
    {
        if (!File.Exists(_absolutePath))
        {
            TxtImageInfo.Text = $"⚠️ Arquivo não encontrado: {_displayName}";
            return;
        }

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(_absolutePath, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();

        ImgPreview.Source = bmp;
        TxtImageInfo.Text = $"🖼️ {_displayName}  ({bmp.PixelWidth} × {bmp.PixelHeight} px)";
        ApplyFitZoom();
    }

    private void ApplyFitZoom()
    {
        _fitMode = true;
        if (ImgPreview.Source is not BitmapSource bmp) return;

        var availW = Math.Max(200, ActualWidth - 80);
        var availH = Math.Max(200, ActualHeight - 130);
        var scale = Math.Min(1.0, Math.Min(availW / bmp.PixelWidth, availH / bmp.PixelHeight));
        SetZoomScale(scale, isFit: true);
    }

    private void SetZoomScale(double scale, bool isFit)
    {
        _fitMode = isFit;
        _zoom = Math.Clamp(scale, 0.15, 5.0);
        ZoomTransform.ScaleX = _zoom;
        ZoomTransform.ScaleY = _zoom;
        TxtZoomPercent.Text = isFit ? $"Ajustar ({Math.Round(_zoom * 100)}%)" : $"{Math.Round(_zoom * 100)}%";
    }

    private void BtnZoomIn_Click(object sender, RoutedEventArgs e) => SetZoomScale(_zoom * 1.25, isFit: false);
    private void BtnZoomOut_Click(object sender, RoutedEventArgs e) => SetZoomScale(_zoom / 1.25, isFit: false);
    private void BtnZoom100_Click(object sender, RoutedEventArgs e) => SetZoomScale(1.0, isFit: false);
    private void BtnZoomFit_Click(object sender, RoutedEventArgs e) => ApplyFitZoom();

    private void ImageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetZoomScale(e.Delta > 0 ? _zoom * 1.15 : _zoom / 1.15, isFit: false);
            e.Handled = true;
        }
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_clipboardService is not null)
        {
            _clipboardService.CopySingleImage(_relativePath, _displayName);
            MessageBox.Show(this, "Imagem copiada para a área de transferência!", "Copiar Imagem", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_absolutePath)) return;
        var ext = Path.GetExtension(_absolutePath);
        var dlg = new SaveFileDialog
        {
            Title = "Exportar Imagem",
            FileName = _displayName,
            DefaultExt = ext,
            Filter = $"Imagem (*{ext})|*{ext}|Todos os arquivos (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) == true)
        {
            File.Copy(_absolutePath, dlg.FileName, overwrite: true);
            MessageBox.Show(this, "Imagem exportada com sucesso!", "Exportar Imagem", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
