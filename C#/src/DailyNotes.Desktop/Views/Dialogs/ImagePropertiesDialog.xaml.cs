using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DailyNotes.Application.RichEditor;
using DailyNotes.Desktop.Services;
using Microsoft.Win32;

namespace DailyNotes.Desktop.Views.Dialogs;

public partial class ImagePropertiesDialog : Window
{
    private static readonly Brush CardBorderBrush = CreateFrozenBrush("#94A3B8");
    private static readonly Brush CardBackgroundBrush = CreateFrozenBrush("#1894A3B8");

    private readonly string _absolutePath;
    private readonly RichImageSegment _initialSegment;
    private readonly bool _isReadOnly;
    private readonly IRichClipboardService? _clipboardService;

    private int _originalWidth = RichImageDefaults.DefaultMaxWidthPx;
    private int _originalHeight = RichImageDefaults.DefaultMaxHeightPx;
    private bool _hasBitmap;
    private bool _useAutoDefaultSize;
    private bool _updatingControls = true;

    public RichImageSegment? UpdatedSegment { get; private set; }

    public ImagePropertiesDialog(
        string absolutePath,
        RichImageSegment currentSegment,
        bool isReadOnly = false,
        IRichClipboardService? clipboardService = null)
    {
        InitializeComponent();

        _absolutePath = absolutePath;
        _initialSegment = currentSegment;
        _isReadOnly = isReadOnly;
        _clipboardService = clipboardService;

        Title = $"Propriedades da Imagem — {currentSegment.Name}";

        LoadImageMetadata();
        PopulateControlsFromSegment(currentSegment);
        ApplyReadOnlyState();
        RefreshLivePreview();
    }

    private void LoadImageMetadata()
    {
        if (!string.IsNullOrEmpty(_absolutePath) && File.Exists(_absolutePath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(_absolutePath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                _originalWidth = Math.Max(1, bmp.PixelWidth);
                _originalHeight = Math.Max(1, bmp.PixelHeight);
                _hasBitmap = true;

                ImgLivePreview.Source = bmp;
                ImgLivePreview.Visibility = Visibility.Visible;
                TxtMissingWarning.Visibility = Visibility.Collapsed;

                var fileInfo = new FileInfo(_absolutePath);
                var sizeKb = fileInfo.Length / 1024.0;
                var sizeText = sizeKb >= 1024 ? $"{sizeKb / 1024.0:F2} MB" : $"{sizeKb:F1} KB";
                TxtFileMeta.Text = $"Original: {_originalWidth} × {_originalHeight} px  •  {sizeText}  •  {_initialSegment.RelativePath}";
                return;
            }
            catch
            {
                // Cai para estado de imagem indisponível
            }
        }

        _hasBitmap = false;
        ImgLivePreview.Visibility = Visibility.Collapsed;
        TxtMissingWarning.Text = $"⚠️ Arquivo da imagem não encontrado no disco ({_initialSegment.RelativePath})";
        TxtMissingWarning.Visibility = Visibility.Visible;
        TxtFileMeta.Text = $"Arquivo indisponível  •  {_initialSegment.RelativePath}";
    }

    private void PopulateControlsFromSegment(RichImageSegment seg)
    {
        _updatingControls = true;
        try
        {
            _useAutoDefaultSize = !seg.DisplayWidth.HasValue && !seg.DisplayHeight.HasValue;
            ChkKeepAspectRatio.IsChecked = seg.KeepAspectRatio;

            var (effW, effH) = ComputeEffectiveDimensions(seg.DisplayWidth, seg.DisplayHeight, seg.KeepAspectRatio);
            TxtWidth.Text = effW.ToString(CultureInfo.InvariantCulture);
            TxtHeight.Text = effH.ToString(CultureInfo.InvariantCulture);
            UpdateSliderFromWidth(effW);

            var align = RichImageDefaults.NormalizeAlignment(seg.Alignment);
            RbAlignLeft.IsChecked = align == "left";
            RbAlignCenter.IsChecked = align == "center";
            RbAlignRight.IsChecked = align == "right";

            TxtCaption.Text = seg.Name;
            ChkShowCaption.IsChecked = seg.ShowCaption;
            ChkShowBorder.IsChecked = seg.ShowBorder;
        }
        finally
        {
            _updatingControls = false;
        }
    }

    private void ApplyReadOnlyState()
    {
        if (!_isReadOnly) return;

        TxtWidth.IsEnabled = false;
        TxtHeight.IsEnabled = false;
        ChkKeepAspectRatio.IsEnabled = false;
        SldScale.IsEnabled = false;
        BtnPresetSmall.IsEnabled = false;
        BtnPresetMedium.IsEnabled = false;
        BtnPresetLarge.IsEnabled = false;
        BtnPresetOriginal.IsEnabled = false;
        BtnPresetReset.IsEnabled = false;
        RbAlignLeft.IsEnabled = false;
        RbAlignCenter.IsEnabled = false;
        RbAlignRight.IsEnabled = false;
        TxtCaption.IsEnabled = false;
        ChkShowCaption.IsEnabled = false;
        ChkShowBorder.IsEnabled = false;

        BtnApply.Visibility = Visibility.Collapsed;
        BtnCancel.Content = "Fechar";
        TxtFooterHint.Text = "Modo somente leitura — as propriedades estão disponíveis apenas para consulta.";
    }

    private (int Width, int Height) ComputeEffectiveDimensions(int? width, int? height, bool keepAspect)
    {
        if (!width.HasValue && !height.HasValue)
        {
            return ComputeAutoFitDimensions(_originalWidth, _originalHeight);
        }

        if (width.HasValue && height.HasValue)
        {
            var clampedW = Math.Clamp(width.Value, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
            var clampedH = Math.Clamp(height.Value, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
            if (!keepAspect) return (clampedW, clampedH);

            var propH = ComputeProportionalHeight(clampedW, _originalWidth, _originalHeight);
            return (clampedW, propH);
        }

        if (width.HasValue)
        {
            var w = Math.Clamp(width.Value, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
            return (w, ComputeProportionalHeight(w, _originalWidth, _originalHeight));
        }

        var h = Math.Clamp(height!.Value, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
        return (ComputeProportionalWidth(h, _originalWidth, _originalHeight), h);
    }

    internal static (int Width, int Height) ComputeAutoFitDimensions(int originalWidth, int originalHeight)
    {
        var ow = Math.Max(1, originalWidth);
        var oh = Math.Max(1, originalHeight);
        var ratio = Math.Min(
            1.0,
            Math.Min(
                (double)RichImageDefaults.DefaultMaxWidthPx / ow,
                (double)RichImageDefaults.DefaultMaxHeightPx / oh));

        var w = Math.Clamp((int)Math.Round(ow * ratio), RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
        var h = Math.Clamp((int)Math.Round(oh * ratio), RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
        return (w, h);
    }

    internal static int ComputeProportionalHeight(int targetWidth, int originalWidth, int originalHeight)
    {
        var ow = Math.Max(1, originalWidth);
        var oh = Math.Max(1, originalHeight);
        var computed = (int)Math.Round((double)targetWidth * oh / ow);
        return Math.Clamp(computed, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
    }

    internal static int ComputeProportionalWidth(int targetHeight, int originalWidth, int originalHeight)
    {
        var ow = Math.Max(1, originalWidth);
        var oh = Math.Max(1, originalHeight);
        var computed = (int)Math.Round((double)targetHeight * ow / oh);
        return Math.Clamp(computed, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
    }

    private void UpdateSliderFromWidth(int widthPx)
    {
        var pct = _originalWidth > 0 ? Math.Round(widthPx * 100.0 / _originalWidth) : 100;
        var clampedSlider = Math.Clamp(pct, SldScale.Minimum, SldScale.Maximum);
        SldScale.Value = clampedSlider;
        TxtScalePercent.Text = $"{pct:0}%";
    }

    private string GetSelectedAlignment()
    {
        if (RbAlignCenter.IsChecked == true) return "center";
        if (RbAlignRight.IsChecked == true) return "right";
        return RichImageDefaults.DefaultAlignment;
    }

    internal RichImageSegment BuildUpdatedSegment()
    {
        var keepAspect = ChkKeepAspectRatio.IsChecked != false;
        var showCaption = ChkShowCaption.IsChecked != false;
        var showBorder = ChkShowBorder.IsChecked != false;
        var align = GetSelectedAlignment();
        var caption = string.IsNullOrWhiteSpace(TxtCaption.Text)
            ? Path.GetFileName(_initialSegment.RelativePath)
            : TxtCaption.Text.Trim();

        int? finalW = null;
        int? finalH = null;

        if (!_useAutoDefaultSize)
        {
            if (int.TryParse(TxtWidth.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedW))
            {
                finalW = RichImageDefaults.NormalizeDimension(parsedW);
            }

            if (int.TryParse(TxtHeight.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedH))
            {
                finalH = RichImageDefaults.NormalizeDimension(parsedH);
            }

            if (keepAspect && finalW.HasValue)
            {
                finalH = ComputeProportionalHeight(finalW.Value, _originalWidth, _originalHeight);
            }
        }

        return _initialSegment with
        {
            Name = caption,
            DisplayWidth = finalW,
            DisplayHeight = finalH,
            Alignment = align,
            ShowCaption = showCaption,
            ShowBorder = showBorder,
            KeepAspectRatio = keepAspect
        };
    }

    private void RefreshLivePreview()
    {
        if (PreviewCardBorder is null || TxtCaption is null || ImgLivePreview is null) return;

        var previewSeg = BuildUpdatedSegment();

        // Alinhamento na pré-visualização
        PreviewCardBorder.HorizontalAlignment = previewSeg.Alignment switch
        {
            "center" => HorizontalAlignment.Center,
            "right" => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left
        };

        // Moldura / card
        if (previewSeg.ShowBorder)
        {
            PreviewCardBorder.BorderThickness = new Thickness(1);
            PreviewCardBorder.BorderBrush = CardBorderBrush;
            PreviewCardBorder.Background = CardBackgroundBrush;
            PreviewCardBorder.CornerRadius = new CornerRadius(8);
            PreviewCardBorder.Padding = new Thickness(8);
        }
        else
        {
            PreviewCardBorder.BorderThickness = new Thickness(0);
            PreviewCardBorder.BorderBrush = Brushes.Transparent;
            PreviewCardBorder.Background = Brushes.Transparent;
            PreviewCardBorder.CornerRadius = new CornerRadius(4);
            PreviewCardBorder.Padding = new Thickness(2);
        }

        // Legenda
        TxtPreviewCaption.Text = $"🖼️ {previewSeg.Name}";
        TxtPreviewCaption.Visibility = previewSeg.ShowCaption ? Visibility.Visible : Visibility.Collapsed;

        // Dimensões na imagem de pré-visualização
        var (effW, effH) = ComputeEffectiveDimensions(previewSeg.DisplayWidth, previewSeg.DisplayHeight, previewSeg.KeepAspectRatio);
        if (_hasBitmap)
        {
            if (previewSeg.DisplayWidth.HasValue || previewSeg.DisplayHeight.HasValue)
            {
                ImgLivePreview.ClearValue(MaxWidthProperty);
                ImgLivePreview.ClearValue(MaxHeightProperty);
                ImgLivePreview.Width = previewSeg.DisplayWidth ?? double.NaN;
                ImgLivePreview.Height = previewSeg.DisplayHeight ?? double.NaN;
                ImgLivePreview.Stretch = previewSeg.KeepAspectRatio ? Stretch.Uniform : Stretch.Fill;
            }
            else
            {
                ImgLivePreview.ClearValue(WidthProperty);
                ImgLivePreview.ClearValue(HeightProperty);
                ImgLivePreview.MaxWidth = RichImageDefaults.DefaultMaxWidthPx;
                ImgLivePreview.MaxHeight = RichImageDefaults.DefaultMaxHeightPx;
                ImgLivePreview.Stretch = Stretch.Uniform;
            }
        }

        var alignLabel = previewSeg.Alignment switch
        {
            "center" => "Centro",
            "right" => "Direita",
            _ => "Esquerda"
        };
        var modeLabel = _useAutoDefaultSize ? "Padrão automático" : (previewSeg.KeepAspectRatio ? "Proporcional" : "Livre");
        TxtPreviewBadge.Text = $"{effW} × {effH} px  •  {modeLabel}  •  {alignLabel}";
    }

    // =========================================================================
    // Eventos dos controles
    // =========================================================================

    private void NumericTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !e.Text.All(char.IsDigit);
    }

    private void TxtWidth_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingControls) return;
        if (!int.TryParse(TxtWidth.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) || w <= 0) return;

        _useAutoDefaultSize = false;
        _updatingControls = true;
        try
        {
            var clampedW = Math.Clamp(w, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
            if (ChkKeepAspectRatio.IsChecked != false)
            {
                var propH = ComputeProportionalHeight(clampedW, _originalWidth, _originalHeight);
                TxtHeight.Text = propH.ToString(CultureInfo.InvariantCulture);
            }
            UpdateSliderFromWidth(clampedW);
        }
        finally
        {
            _updatingControls = false;
        }

        RefreshLivePreview();
    }

    private void TxtHeight_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingControls) return;
        if (!int.TryParse(TxtHeight.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) || h <= 0) return;

        _useAutoDefaultSize = false;
        _updatingControls = true;
        try
        {
            var clampedH = Math.Clamp(h, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
            if (ChkKeepAspectRatio.IsChecked != false)
            {
                var propW = ComputeProportionalWidth(clampedH, _originalWidth, _originalHeight);
                TxtWidth.Text = propW.ToString(CultureInfo.InvariantCulture);
                UpdateSliderFromWidth(propW);
            }
        }
        finally
        {
            _updatingControls = false;
        }

        RefreshLivePreview();
    }

    private void ChkKeepAspectRatio_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingControls) return;

        if (ChkKeepAspectRatio.IsChecked != false &&
            int.TryParse(TxtWidth.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) &&
            w > 0)
        {
            _updatingControls = true;
            try
            {
                var clampedW = Math.Clamp(w, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
                TxtHeight.Text = ComputeProportionalHeight(clampedW, _originalWidth, _originalHeight).ToString(CultureInfo.InvariantCulture);
            }
            finally
            {
                _updatingControls = false;
            }
        }

        RefreshLivePreview();
    }

    private void SldScale_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingControls || !IsLoaded) return;

        var pct = Math.Round(e.NewValue);
        var newW = Math.Clamp((int)Math.Round(_originalWidth * pct / 100.0), RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
        var newH = ComputeProportionalHeight(newW, _originalWidth, _originalHeight);

        _useAutoDefaultSize = false;
        _updatingControls = true;
        try
        {
            TxtWidth.Text = newW.ToString(CultureInfo.InvariantCulture);
            TxtHeight.Text = newH.ToString(CultureInfo.InvariantCulture);
            TxtScalePercent.Text = $"{pct:0}%";
        }
        finally
        {
            _updatingControls = false;
        }

        RefreshLivePreview();
    }

    private void ApplyWidthPreset(int widthPx)
    {
        var clampedW = Math.Clamp(widthPx, RichImageDefaults.MinDimensionPx, RichImageDefaults.MaxDimensionPx);
        var propH = ComputeProportionalHeight(clampedW, _originalWidth, _originalHeight);

        _useAutoDefaultSize = false;
        _updatingControls = true;
        try
        {
            ChkKeepAspectRatio.IsChecked = true;
            TxtWidth.Text = clampedW.ToString(CultureInfo.InvariantCulture);
            TxtHeight.Text = propH.ToString(CultureInfo.InvariantCulture);
            UpdateSliderFromWidth(clampedW);
        }
        finally
        {
            _updatingControls = false;
        }

        RefreshLivePreview();
    }

    private void BtnPresetSmall_Click(object sender, RoutedEventArgs e) => ApplyWidthPreset(240);
    private void BtnPresetMedium_Click(object sender, RoutedEventArgs e) => ApplyWidthPreset(460);
    private void BtnPresetLarge_Click(object sender, RoutedEventArgs e) => ApplyWidthPreset(720);
    private void BtnPresetOriginal_Click(object sender, RoutedEventArgs e) => ApplyWidthPreset(_originalWidth);

    private void BtnPresetReset_Click(object sender, RoutedEventArgs e)
    {
        _useAutoDefaultSize = true;
        var (autoW, autoH) = ComputeAutoFitDimensions(_originalWidth, _originalHeight);
        _updatingControls = true;
        try
        {
            ChkKeepAspectRatio.IsChecked = true;
            TxtWidth.Text = autoW.ToString(CultureInfo.InvariantCulture);
            TxtHeight.Text = autoH.ToString(CultureInfo.InvariantCulture);
            UpdateSliderFromWidth(autoW);
        }
        finally
        {
            _updatingControls = false;
        }

        RefreshLivePreview();
    }

    private void AlignmentRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingControls) return;
        RefreshLivePreview();
    }

    private void TxtCaption_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingControls) return;
        RefreshLivePreview();
    }

    private void DisplayOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingControls) return;
        RefreshLivePreview();
    }

    private void BtnOpenViewer_Click(object sender, RoutedEventArgs e)
    {
        var current = BuildUpdatedSegment();
        var viewer = new ImageViewerDialog(_absolutePath, current.RelativePath, current.Name, _clipboardService)
        {
            Owner = this
        };
        viewer.ShowDialog();
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_clipboardService is null) return;
        var current = BuildUpdatedSegment();
        _clipboardService.CopySingleImage(current);
        MessageBox.Show(this, "Imagem copiada para a área de transferência!", "Copiar Imagem", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_absolutePath) || !File.Exists(_absolutePath)) return;

        var current = BuildUpdatedSegment();
        var ext = Path.GetExtension(_absolutePath);
        var dlg = new SaveFileDialog
        {
            Title = "Exportar Imagem",
            FileName = current.Name,
            DefaultExt = ext,
            Filter = $"Imagem (*{ext})|*{ext}|Todos os arquivos (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) == true)
        {
            File.Copy(_absolutePath, dlg.FileName, overwrite: true);
            MessageBox.Show(this, "Imagem exportada com sucesso!", "Exportar Imagem", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        if (_isReadOnly)
        {
            TryCloseDialog(false);
            return;
        }

        UpdatedSegment = BuildUpdatedSegment();
        TryCloseDialog(true);
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => TryCloseDialog(false);

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            TryCloseDialog(false);
            e.Handled = true;
        }
    }

    private void TryCloseDialog(bool result)
    {
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
        {
            DialogResult = result;
        }
        else
        {
            Close();
        }
    }

    // =========================================================================
    // Helpers internos para testes automatizados STA
    // =========================================================================

    internal void SetWidthForTest(int widthPx) => TxtWidth.Text = widthPx.ToString(CultureInfo.InvariantCulture);
    internal void SetHeightForTest(int heightPx) => TxtHeight.Text = heightPx.ToString(CultureInfo.InvariantCulture);
    internal void SetKeepAspectRatioForTest(bool keep) => ChkKeepAspectRatio.IsChecked = keep;
    internal void SetAlignmentForTest(string alignment)
    {
        var norm = RichImageDefaults.NormalizeAlignment(alignment);
        RbAlignLeft.IsChecked = norm == "left";
        RbAlignCenter.IsChecked = norm == "center";
        RbAlignRight.IsChecked = norm == "right";
    }
    internal void SetDisplayOptionsForTest(string caption, bool showCaption, bool showBorder)
    {
        TxtCaption.Text = caption;
        ChkShowCaption.IsChecked = showCaption;
        ChkShowBorder.IsChecked = showBorder;
    }

    private static Brush CreateFrozenBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
