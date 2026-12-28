using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.RichEditor;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Views.Dialogs;
using DailyNotes.Domain.Rules;
using Microsoft.Win32;

namespace DailyNotes.Desktop.Controls;

public partial class RichNoteEditor : UserControl
{
    private static readonly string[] DefaultFonts =
    [
        "Segoe UI", "Arial", "Calibri", "Consolas", "Courier New",
        "Georgia", "Tahoma", "Times New Roman", "Verdana"
    ];

    private static readonly int[] DefaultSizes = [10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32];

    private static readonly Brush MatchHighlightBrush = CreateFrozenBrush("#FDE68A");
    private static readonly Brush MatchHighlightFgBrush = CreateFrozenBrush("#1E293B");
    private static readonly Brush CurrentMatchBgBrush = CreateFrozenBrush("#EA580C");
    private static readonly Brush CurrentMatchFgBrush = CreateFrozenBrush("#FFFFFF");
    private static readonly Brush ClearForegroundSentinelBrush = CreateFrozenBrush("#010203");
    private static readonly TextDecorationCollection SpellErrorDecoration = BuildSpellErrorDecoration();
    private static readonly TextDecorationCollection EmptyTextDecorations = BuildEmptyTextDecorations();

    private const string InternalDragImageFormat = "DailyNotes.InternalDragImage.v1";
    private const string InternalDragSelectionFormat = "DailyNotes.InternalDragSelection.v1";
    private static readonly HashSet<string> SupportedDropImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"
    };

    private sealed record InternalImageDragPayload(
        RichNoteEditor SourceEditor,
        InlineUIContainer SourceContainer,
        RichImageSegment ImageSegment);

    private sealed record InternalSelectionDragPayload(
        RichNoteEditor SourceEditor,
        IReadOnlyList<IReadOnlyList<RichLineSegment>> Lines,
        bool ContainsImages);

    private const int DoubleClickThresholdMs = 500;
    private const double DoubleClickMaxDistancePx = 8.0;

    private enum ImagePointerState
    {
        Idle,
        PressedSingleClick,
        PressedSecondClick,
        Dragging
    }

    private ImagePointerState _imagePointerState = ImagePointerState.Idle;
    private Point? _imageDragStartPoint;
    private InlineUIContainer? _pressedImageContainer;
    private Border? _pressedImageCard;
    private bool _isDraggingInternalImage;
    private TextPointer? _activeDragSelStart;
    private TextPointer? _activeDragSelEnd;
    private InlineUIContainer? _lastCompletedClickContainer;
    private long _lastCompletedClickTickMs;
    private Point _lastCompletedClickPoint;

    public static readonly DependencyProperty ParagraphLineSpacingProperty =
        DependencyProperty.RegisterAttached(
            "ParagraphLineSpacing",
            typeof(double),
            typeof(RichNoteEditor),
            new FrameworkPropertyMetadata(RichLineSpacingDefaults.DefaultSpacing));

    public static double GetParagraphLineSpacing(Paragraph? paragraph) =>
        paragraph is null
            ? RichLineSpacingDefaults.DefaultSpacing
            : RichLineSpacingDefaults.Normalize((double)paragraph.GetValue(ParagraphLineSpacingProperty));

    public static void SetParagraphLineSpacing(Paragraph paragraph, double value) =>
        paragraph.SetValue(ParagraphLineSpacingProperty, RichLineSpacingDefaults.Normalize(value));

    public static readonly DependencyProperty ParagraphIndentLevelProperty =
        DependencyProperty.RegisterAttached(
            "ParagraphIndentLevel",
            typeof(int),
            typeof(RichNoteEditor),
            new FrameworkPropertyMetadata(RichIndentDefaults.DefaultLevel));

    public static int GetParagraphIndentLevel(Paragraph? paragraph) =>
        paragraph is null
            ? RichIndentDefaults.DefaultLevel
            : RichIndentDefaults.Normalize((int)paragraph.GetValue(ParagraphIndentLevelProperty));

    public static void SetParagraphIndentLevel(Paragraph paragraph, int level) =>
        paragraph.SetValue(ParagraphIndentLevelProperty, RichIndentDefaults.Normalize(level));

    internal Func<InlineUIContainer, RichImageSegment, RichImageSegment?>? ImagePropertiesHandlerOverride { get; set; }
    internal Action<InlineUIContainer, RichImageSegment>? ImageDragStartedOverride { get; set; }
    internal Func<double, double?>? CustomLineSpacingHandlerOverride { get; set; }
    internal Func<string, string?>? CustomTextColorHandlerOverride { get; set; }

    private double? _pendingEnterLineSpacing;
    private int? _pendingEnterIndentLevel;
    private Paragraph? _pendingEnterSourceParagraph;
    private string _lastSelectedTextColorHex = "#DC2626";

    private readonly EditorHistoryStack _history = new(120);
    private readonly InNoteSearchEngine _searchEngine = new();
    private readonly DispatcherTimer _historyDebounceTimer;
    private readonly DispatcherTimer _findDebounceTimer;
    private readonly DispatcherTimer _spellDebounceTimer;

    private IImageService? _imageService;
    private IRichClipboardService? _clipboardService;
    private ISpellCheckService? _spellService;
    private ImageThumbnailCache? _thumbnailCache;

    private string _defaultFontFamily = "Segoe UI";
    private int _defaultFontSize = 15;
    private string _baseFontFamily = "Segoe UI";
    private int _baseFontSize = 15;
    private string? _defaultTextColorHex;
    private string _imagesRootDirectory = string.Empty;
    private bool _isDarkTheme;

    private bool _suppressChangeTracking;
    private bool _syncingToolbar;
    private bool _isReadOnly;
    private bool _spellCheckEnabled = true;

    private IReadOnlyList<InNoteMatch> _findMatches = [];
    private int _currentFindIndex = -1;
    private readonly List<(TextRange Range, Brush? OriginalLocalForeground)> _activeHighlightRanges = [];
    private readonly List<TextRange> _activeSyntaxRanges = [];
    private readonly HashSet<Brush> _activeSyntaxBrushes = new(ReferenceEqualityComparer.Instance);
    private readonly List<TextRange> _activeSpellRanges = [];
    private IReadOnlyList<SpellingErrorSpan> _currentSpellingErrors = [];
    private CancellationTokenSource? _spellCheckCts;

    public event EventHandler? ContentModified;
    public event EventHandler? SaveRequested;
    public event Action<string>? SpellStatusChanged;
    public event Action<int, int>? FindStateChanged;

    public int MatchCount => _findMatches.Count;
    public int CurrentMatchNumber => _currentFindIndex >= 0 && _currentFindIndex < _findMatches.Count ? _currentFindIndex + 1 : 0;
    public string GetMatchCounterText() => $"{CurrentMatchNumber} de {MatchCount}";

    public bool IsReadOnly
    {
        get => _isReadOnly;
        set
        {
            _isReadOnly = value;
            EditorBox.IsReadOnly = value;
            FormattingToolbarBorder.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public bool SpellCheckEnabled
    {
        get => _spellCheckEnabled;
        set
        {
            _spellCheckEnabled = value;
            if (!value)
            {
                _spellDebounceTimer.Stop();
                _spellCheckCts?.Cancel();
                ClearSpellUnderlines();
                _currentSpellingErrors = [];
                SpellStatusChanged?.Invoke("🔤 Ortografia: desativada");
            }
            else
            {
                ScheduleSpellCheck();
            }
        }
    }

    public RichNoteEditor()
    {
        InitializeComponent();

        CboFontFamily.ItemsSource = DefaultFonts.ToList();
        CboFontSize.ItemsSource = DefaultSizes.ToList();
        CboFontFamily.SelectedItem = _baseFontFamily;
        CboFontSize.SelectedItem = _baseFontSize;

        _historyDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _historyDebounceTimer.Tick += (_, _) =>
        {
            _historyDebounceTimer.Stop();
            RecordCurrentSnapshot();
        };

        _findDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _findDebounceTimer.Tick += (_, _) =>
        {
            _findDebounceTimer.Stop();
            ExecuteFindInNote();
        };

        _spellDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _spellDebounceTimer.Tick += (_, _) =>
        {
            _spellDebounceTimer.Stop();
            _ = RunSpellCheckAsync();
        };

        DataObject.AddCopyingHandler(EditorBox, EditorBox_OnCopying);
        DataObject.AddPastingHandler(EditorBox, EditorBox_OnPasting);
        EditorBox.ContextMenu = new ContextMenu();
        UpdateUndoRedoButtons();
        SyncLineSpacingToolbarState();
    }

    public void ConfigureServices(
        IImageService? imageService,
        IRichClipboardService? clipboardService,
        ISpellCheckService? spellService,
        ImageThumbnailCache? thumbnailCache)
    {
        _imageService = imageService;
        _clipboardService = clipboardService;
        _spellService = spellService;
        _thumbnailCache = thumbnailCache;
    }

    public void ConfigureDefaults(
        string defaultFontFamily,
        int defaultFontSize,
        string imagesRootDirectory,
        bool isDarkTheme = false,
        string? defaultTextColorHex = null)
    {
        _defaultFontFamily = string.IsNullOrWhiteSpace(defaultFontFamily) ? "Segoe UI" : defaultFontFamily.Trim();
        _defaultFontSize = Math.Clamp(defaultFontSize, 8, 72);
        _imagesRootDirectory = imagesRootDirectory ?? string.Empty;
        _isDarkTheme = isDarkTheme;
        _defaultTextColorHex = RichFormattingCodec.NormalizeHexColor(defaultTextColorHex);

        EnsureFontInCombo(_defaultFontFamily);
        ApplyDocumentBaseForeground(EditorBox.Document);
    }

    /// <summary>
    /// Atualiza dinamicamente fonte padrão, cor personalizada do texto e modo claro/escuro
    /// no documento aberto sem sobrescrever formatações ou cores aplicadas manualmente em trechos específicos.
    /// </summary>
    public void ApplyThemeDefaults(
        string defaultFontFamily,
        int defaultFontSize,
        string? defaultTextColorHex,
        bool isDarkTheme)
    {
        var darkChanged = _isDarkTheme != isDarkTheme;
        _defaultFontFamily = string.IsNullOrWhiteSpace(defaultFontFamily) ? "Segoe UI" : defaultFontFamily.Trim();
        _defaultFontSize = Math.Clamp(defaultFontSize, 8, 72);
        _defaultTextColorHex = RichFormattingCodec.NormalizeHexColor(defaultTextColorHex);
        _isDarkTheme = isDarkTheme;

        EnsureFontInCombo(_defaultFontFamily);
        EnsureSizeInCombo(_defaultFontSize);

        ApplyDocumentBaseForeground(EditorBox.Document);

        // Em documentos ainda vazios, sincroniza também a fonte/tamanho base do FlowDocument
        if (string.IsNullOrEmpty(GetPlainTextFast()) && !HasAnyInlineImage(EditorBox.Document))
        {
            _baseFontFamily = _defaultFontFamily;
            _baseFontSize = _defaultFontSize;
            if (EditorBox.Document is not null)
            {
                EditorBox.Document.FontFamily = new FontFamily(_baseFontFamily);
                EditorBox.Document.FontSize = _baseFontSize;
            }
            SyncToolbarToBase();
        }

        if (darkChanged && _activeSyntaxRanges.Count > 0)
        {
            ApplySyntaxHighlighting(GetPlainTextFast());
        }
    }

    private void ApplyDocumentBaseForeground(FlowDocument? doc)
    {
        var hasDynamicTextBrush = System.Windows.Application.Current?.TryFindResource("TextPrimaryBrush") is Brush;
        if (hasDynamicTextBrush)
        {
            EditorBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            EditorBox.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "TextPrimaryBrush");
            doc?.SetResourceReference(TextElement.ForegroundProperty, "TextPrimaryBrush");
        }
        else if (_defaultTextColorHex is not null)
        {
            var brush = CreateFrozenBrush(_defaultTextColorHex);
            EditorBox.Foreground = brush;
            EditorBox.CaretBrush = brush;
            if (doc is not null)
            {
                doc.Foreground = brush;
            }
        }
    }

    private static bool HasAnyInlineImage(FlowDocument? doc)
    {
        if (doc is null) return false;
        foreach (var para in doc.Blocks.OfType<Paragraph>())
        {
            if (ContainsInlineImage(para.Inlines)) return true;
        }
        return false;
    }

    private static bool ContainsInlineImage(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is InlineUIContainer { Tag: RichImageSegment }) return true;
            if (inline is Span span && ContainsInlineImage(span.Inlines)) return true;
        }
        return false;
    }

    /// <summary>
    /// Carrega um documento a partir de <c>(plainText, formattingJson)</c> montando o <see cref="FlowDocument"/>
    /// integralmente <b>off-tree</b> em tempo linear O(N + K log K) — fluido mesmo em notas de 230 KB.
    /// </summary>
    public void LoadDocument(string? plainText, string? formattingJson)
    {
        _historyDebounceTimer.Stop();
        _spellDebounceTimer.Stop();
        _spellCheckCts?.Cancel();
        ResetImageInteractionState(clearLastClickHistory: true);
        AssistPopup.IsOpen = false;
        BtnLineSpacing.IsChecked = false;
        _pendingEnterLineSpacing = null;
        _pendingEnterSourceParagraph = null;
        ClearFindHighlights();
        _activeSyntaxRanges.Clear();
        _activeSpellRanges.Clear();
        _currentSpellingErrors = [];

        var model = RichFormattingCodec.Parse(plainText, formattingJson, _defaultFontFamily, _defaultFontSize);
        _baseFontFamily = model.BaseFontFamily;
        _baseFontSize = model.BaseFontSize;

        EnsureFontInCombo(_baseFontFamily);
        EnsureSizeInCombo(_baseFontSize);

        var doc = BuildFlowDocumentOffTree(model);

        _suppressChangeTracking = true;
        try
        {
            EditorBox.Document = doc;
            ApplyDocumentBaseForeground(doc);
            EditorBox.CaretPosition = doc.ContentEnd;
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        SyncToolbarToBase();
        SyncLineSpacingToolbarState();
        var serialized = RichFormattingCodec.Serialize(model, _defaultFontFamily, _defaultFontSize);
        _history.Reset(new EditorSnapshot(model.PlainText, serialized, model.PlainText.Length));
        UpdateUndoRedoButtons();

        // Realce automático XML/SQL não-destrutivo em documentos de tamanho razoável
        if (model.PlainText.Length <= 120_000 &&
            (XmlSqlSyntaxHighlighter.LooksLikeXml(model.PlainText) || XmlSqlSyntaxHighlighter.LooksLikeSql(model.PlainText)))
        {
            ApplySyntaxHighlighting(model.PlainText);
        }

        if (FindBarBorder.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(TxtFindQuery.Text))
        {
            ExecuteFindInNote();
        }

        if (!IsReadOnly && _spellCheckEnabled)
        {
            ScheduleSpellCheck(initialLoad: true);
        }
    }

    public (string PlainText, string FormattingJson) ExtractDocument()
    {
        var (lines, lineSpacings, indents) = ExtractLineSegmentsAndSpacingsFromFlowDocument(EditorBox.Document);
        var model = RichFormattingCodec.FromLineSegments(lines, _baseFontFamily, _baseFontSize, lineSpacings, indents);
        var json = RichFormattingCodec.Serialize(model, _defaultFontFamily, _defaultFontSize);
        return (model.PlainText, json);
    }

    public string GetPlainTextFast()
    {
        var sb = new StringBuilder();
        var first = true;
        foreach (var para in EditorBox.Document.Blocks.OfType<Paragraph>())
        {
            if (!first) sb.Append('\n');
            first = false;
            AppendInlinePlainText(para.Inlines, sb);
        }

        return sb.ToString();
    }

    public void FocusEditorAtEnd()
    {
        EditorBox.Focus();
        EditorBox.CaretPosition = EditorBox.Document.ContentEnd;
    }

    public void FocusEditorPreservingPosition()
    {
        EditorBox.Focus();
    }

    public void ScrollToStart()
    {
        if (EditorBox.Document is null) return;

        var startPos = EditorBox.Document.Blocks.OfType<Paragraph>().FirstOrDefault()?.ContentStart
                       ?? EditorBox.Document.ContentStart;
        EditorBox.CaretPosition = startPos;
        EditorBox.ScrollToHome();
        if (FindVisualScrollViewer(EditorBox) is { } sv)
        {
            sv.ScrollToTop();
            sv.ScrollToHome();
        }
    }

    private static ScrollViewer? FindVisualScrollViewer(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var nested = FindVisualScrollViewer(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    /// <summary>
    /// Copia a seleção atual (se houver) ou todo o conteúdo do documento (com formatação rica e imagens)
    /// para a área de transferência do Windows.
    /// </summary>
    public bool CopySelectionOrAllToClipboard()
    {
        if (!EditorBox.Selection.IsEmpty)
        {
            if (_clipboardService is not null)
            {
                CopySelectionToRichClipboard();
                return true;
            }

            var selectedText = EditorBox.Selection.Text;
            if (string.IsNullOrEmpty(selectedText)) return false;
            Clipboard.SetText(selectedText);
            return true;
        }

        var (lines, _, _) = ExtractLineSegmentsAndSpacingsFromFlowDocument(EditorBox.Document);
        var hasContent = lines.Any(line => line.Count > 0);
        if (!hasContent) return false;

        if (_clipboardService is not null)
        {
            var singleImageOnly = lines.Count == 1 &&
                                  lines[0].Count == 1 &&
                                  lines[0][0] is RichImageSegment;
            _clipboardService.CopyRichContent(lines, _baseFontFamily, _baseFontSize, singleImageOnly);
            return true;
        }

        var plain = GetPlainTextFast();
        if (string.IsNullOrEmpty(plain)) return false;
        Clipboard.SetText(plain);
        return true;
    }

    public void OpenFindBar()
    {
        FindBarBorder.Visibility = Visibility.Visible;

        var selected = EditorBox.Selection.Text;
        if (!string.IsNullOrWhiteSpace(selected) && !selected.Contains('\n') && selected.Length <= 120)
        {
            TxtFindQuery.Text = selected.Trim();
        }

        TxtFindQuery.Focus();
        TxtFindQuery.SelectAll();

        if (!string.IsNullOrWhiteSpace(TxtFindQuery.Text))
        {
            ExecuteFindInNote();
        }
    }

    public void CloseFindBar()
    {
        _findDebounceTimer.Stop();
        ClearFindHighlights();
        _findMatches = [];
        _currentFindIndex = -1;
        TxtFindCounter.Text = "0 de 0";
        FindStateChanged?.Invoke(0, 0);
        FindBarBorder.Visibility = Visibility.Collapsed;
        EditorBox.Focus();
    }

    /// <summary>
    /// Destaca externamente uma consulta (ex.: vinda da Pesquisa Avançada) e opcionalmente posiciona na 1ª ocorrência,
    /// permitindo navegação direta via <c>F3</c> / <c>Shift+F3</c> mesmo com a barra Ctrl+F recolhida.
    /// </summary>
    public void HighlightExternalQuery(string? query, bool scrollToFirstMatch = true)
    {
        _findDebounceTimer.Stop();
        ClearFindHighlights();

        var clean = (query ?? string.Empty).Trim();
        TxtFindQuery.Text = clean;
        _findDebounceTimer.Stop();

        if (string.IsNullOrWhiteSpace(clean))
        {
            _findMatches = [];
            _currentFindIndex = -1;
            TxtFindCounter.Text = "0 de 0";
            FindStateChanged?.Invoke(0, 0);
            return;
        }

        var plain = GetPlainTextFast();
        var matches = _searchEngine.FindLiteralMatches(plain, clean);
        if (matches.Count == 0)
        {
            // Fallback inteligente para expressões da Pesquisa Avançada (AND, OR, %, "frase", -exclusão)
            var terms = ExtractHighlightTerms(clean);
            if (terms.Count > 0)
            {
                var combined = new List<InNoteMatch>();
                foreach (var term in terms)
                {
                    combined.AddRange(_searchEngine.FindLiteralMatches(plain, term));
                }

                combined.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
                var nonOverlapping = new List<InNoteMatch>(combined.Count);
                var lastEnd = -1;
                foreach (var m in combined)
                {
                    if (m.StartOffset >= lastEnd)
                    {
                        nonOverlapping.Add(m);
                        lastEnd = m.StartOffset + m.Length;
                    }
                }

                matches = nonOverlapping;
            }
        }

        _findMatches = matches;
        if (_findMatches.Count == 0)
        {
            _currentFindIndex = -1;
            TxtFindCounter.Text = "0 de 0";
            FindStateChanged?.Invoke(0, 0);
            return;
        }

        _currentFindIndex = 0;
        ApplyFindHighlightsOnly();
        if (scrollToFirstMatch)
        {
            if (IsLoaded)
            {
                FocusCurrentFindMatch();
            }
            else
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, FocusCurrentFindMatch);
            }
        }
    }

    private static List<string> ExtractHighlightTerms(string rawQuery)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddTerm(string? candidate)
        {
            var trimmed = (candidate ?? string.Empty).Trim('"', '\'', ' ', '\t');
            if (trimmed.Length < 2) return;
            if (string.Equals(trimmed, "OR", StringComparison.Ordinal) ||
                string.Equals(trimmed, "AND", StringComparison.Ordinal))
            {
                return;
            }

            if (seen.Add(trimmed)) results.Add(trimmed);
        }

        var i = 0;
        while (i < rawQuery.Length)
        {
            while (i < rawQuery.Length && char.IsWhiteSpace(rawQuery[i])) i++;
            if (i >= rawQuery.Length) break;

            if (rawQuery[i] == '"')
            {
                var end = rawQuery.IndexOf('"', i + 1);
                if (end > i + 1)
                {
                    AddTerm(rawQuery[(i + 1)..end]);
                    i = end + 1;
                    continue;
                }
            }

            var start = i;
            while (i < rawQuery.Length && !char.IsWhiteSpace(rawQuery[i])) i++;
            var token = rawQuery[start..i];
            if (token.StartsWith('-')) continue; // ignora termos excluídos

            if (token.Contains('%'))
            {
                foreach (var part in token.Split('%', StringSplitOptions.RemoveEmptyEntries))
                {
                    AddTerm(part);
                }
            }
            else
            {
                AddTerm(token);
            }
        }

        return results;
    }

    public void NavigateNextMatch() => NavigateFindMatch(1);
    public void NavigatePreviousMatch() => NavigateFindMatch(-1);

    // =========================================================================
    // Construção Off-Tree e Extração do FlowDocument
    // =========================================================================

    private FlowDocument BuildFlowDocumentOffTree(RichDocumentModel model)
    {
        var lineSegments = RichFormattingCodec.BuildLineSegments(model);
        var lineSpacingMap = RichFormattingCodec.BuildLineSpacingMap(model, lineSegments.Count);
        var indentMap = RichFormattingCodec.BuildParagraphIndentMap(model, lineSegments.Count);
        var rawLines = model.PlainText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

        var doc = new FlowDocument
        {
            FontFamily = new FontFamily(model.BaseFontFamily),
            FontSize = model.BaseFontSize,
            PagePadding = new Thickness(14, 12, 14, 14),
            TextAlignment = TextAlignment.Left
        };
        ApplyDocumentBaseForeground(doc);

        for (var i = 0; i < lineSegments.Count; i++)
        {
            var segs = lineSegments[i];
            var para = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };

            var isListLine = false;
            if (i < rawLines.Length)
            {
                var listInfo = MultilevelListEngine.ParseLine(rawLines[i]);
                if (listInfo.Kind != ListKind.None)
                {
                    isListLine = true;
                    var (marginLeft, textIndent) = MultilevelListEngine.GetVisualMargins(listInfo);
                    para.Margin = new Thickness(marginLeft, 0, 0, 2);
                    para.TextIndent = textIndent;
                }
            }

            if (!isListLine && indentMap.TryGetValue(i + 1, out var indentLevel))
            {
                ApplyParagraphIndent(para, indentLevel);
            }

            foreach (var seg in segs)
            {
                if (seg is RichTextRunSegment runSeg)
                {
                    para.Inlines.Add(CreateRunFromSegment(runSeg));
                }
                else if (seg is RichImageSegment imgSeg)
                {
                    para.TextAlignment = ToTextAlignment(imgSeg.Alignment);
                    para.Inlines.Add(CreateInlineImageContainer(imgSeg));
                }
            }

            if (lineSpacingMap.TryGetValue(i + 1, out var spacing))
            {
                ApplyLineSpacingToParagraph(para, spacing);
            }

            doc.Blocks.Add(para);
        }

        return doc;
    }

    private static Run CreateRunFromSegment(RichTextRunSegment runSeg)
    {
        var run = new Run(runSeg.Text);
        if (runSeg.Bold) run.FontWeight = FontWeights.Bold;
        if (runSeg.Italic) run.FontStyle = FontStyles.Italic;

        if (runSeg.Underline || runSeg.Overstrike)
        {
            var decorations = new TextDecorationCollection();
            if (runSeg.Underline) decorations.Add(TextDecorations.Underline);
            if (runSeg.Overstrike) decorations.Add(TextDecorations.Strikethrough);
            run.TextDecorations = decorations;
        }

        if (!string.IsNullOrWhiteSpace(runSeg.FontFamily))
        {
            run.FontFamily = new FontFamily(runSeg.FontFamily);
        }

        if (runSeg.FontSize.HasValue)
        {
            run.FontSize = runSeg.FontSize.Value;
        }

        var normColor = RichFormattingCodec.NormalizeHexColor(runSeg.ForegroundHex);
        if (normColor is not null)
        {
            run.Foreground = CreateFrozenBrush(normColor);
        }

        return run;
    }

    private InlineUIContainer CreateInlineImageContainer(RichImageSegment imgSeg)
    {
        var fullPath = ResolveImageFullPath(imgSeg.RelativePath);
        UIElement content;

        var decodeWidth = imgSeg.DisplayWidth is > 520 ? 1200 : 520;
        BitmapImage? bmp = null;
        if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
        {
            bmp = _thumbnailCache is not null
                ? _thumbnailCache.GetOrLoad(fullPath, decodeWidth)
                : LoadThumbnailDirect(fullPath, decodeWidth);
        }

        if (bmp is not null)
        {
            var stack = new StackPanel();
            var imgControl = new Image
            {
                Source = bmp,
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand
            };
            RenderOptions.SetBitmapScalingMode(imgControl, BitmapScalingMode.HighQuality);

            if (imgSeg.DisplayWidth.HasValue || imgSeg.DisplayHeight.HasValue)
            {
                if (imgSeg.DisplayWidth.HasValue) imgControl.Width = imgSeg.DisplayWidth.Value;
                if (imgSeg.DisplayHeight.HasValue) imgControl.Height = imgSeg.DisplayHeight.Value;
                imgControl.Stretch = imgSeg.KeepAspectRatio ? Stretch.Uniform : Stretch.Fill;
            }
            else
            {
                imgControl.MaxWidth = RichImageDefaults.DefaultMaxWidthPx;
                imgControl.MaxHeight = RichImageDefaults.DefaultMaxHeightPx;
                imgControl.Stretch = Stretch.Uniform;
            }

            stack.Children.Add(imgControl);

            if (imgSeg.ShowCaption)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"🖼️ {imgSeg.Name}",
                    FontSize = 11,
                    Opacity = 0.72,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            content = stack;
        }
        else
        {
            content = BuildMissingImagePlaceholder(imgSeg.Name);
        }

        var card = new Border
        {
            Child = content,
            CornerRadius = imgSeg.ShowBorder ? new CornerRadius(8) : new CornerRadius(4),
            BorderThickness = imgSeg.ShowBorder ? new Thickness(1) : new Thickness(0),
            BorderBrush = imgSeg.ShowBorder ? new SolidColorBrush(Color.FromRgb(148, 163, 184)) : Brushes.Transparent,
            Background = imgSeg.ShowBorder ? new SolidColorBrush(Color.FromArgb(24, 148, 163, 184)) : Brushes.Transparent,
            Padding = imgSeg.ShowBorder ? new Thickness(8) : new Thickness(2),
            Margin = new Thickness(0, 4, 0, 4),
            ToolTip = IsReadOnly
                ? $"{imgSeg.Name} — Duplo clique: propriedades e visualização"
                : $"{imgSeg.Name} — Duplo clique: propriedades da imagem | Arraste para mover",
            Cursor = Cursors.Hand
        };

        var container = new InlineUIContainer(card)
        {
            Tag = imgSeg,
            BaselineAlignment = BaselineAlignment.Center
        };
        card.Tag = container;

        // Todos os eventos de clique, seleção, arraste e duplo clique sobre imagens são coordenados
        // por uma única máquina de estados em EditorHostBorder (fora do FlowDocument), eliminando
        // disputas de captura/eventos entre card, InlineUIContainer e RichTextBox.

        // Menu de contexto da imagem inline
        var menu = new ContextMenu();

        var miProps = new MenuItem { Header = "⚙️ Propriedades da Imagem...", FontWeight = FontWeights.SemiBold };
        miProps.Click += (_, _) => OpenImageProperties(container);
        menu.Items.Add(miProps);

        var miZoom = new MenuItem { Header = "🔍 Ampliar / Tela Cheia" };
        miZoom.Click += (_, _) =>
        {
            var latestSeg = container.Tag as RichImageSegment ?? imgSeg;
            OpenImageViewer(ResolveImageFullPath(latestSeg.RelativePath), latestSeg);
        };
        menu.Items.Add(miZoom);

        var miCopy = new MenuItem { Header = "📋 Copiar Imagem" };
        miCopy.Click += (_, _) =>
        {
            var latestSeg = container.Tag as RichImageSegment ?? imgSeg;
            _clipboardService?.CopySingleImage(latestSeg);
        };
        menu.Items.Add(miCopy);

        var miExport = new MenuItem { Header = "💾 Exportar Imagem..." };
        miExport.Click += (_, _) =>
        {
            var latestSeg = container.Tag as RichImageSegment ?? imgSeg;
            ExportSingleImage(ResolveImageFullPath(latestSeg.RelativePath), latestSeg.Name);
        };
        menu.Items.Add(miExport);

        if (!IsReadOnly)
        {
            menu.Items.Add(new Separator());
            var miRemove = new MenuItem { Header = "🗑️ Remover Imagem" };
            miRemove.Click += (_, _) => RemoveInlineImageContainer(container);
            menu.Items.Add(miRemove);
        }

        card.ContextMenu = menu;
        return container;
    }

    private void ResetImageInteractionState(bool clearLastClickHistory = true)
    {
        if (EditorHostBorder.IsMouseCaptured)
        {
            EditorHostBorder.ReleaseMouseCapture();
        }

        _imagePointerState = ImagePointerState.Idle;
        _imageDragStartPoint = null;
        _pressedImageContainer = null;
        _pressedImageCard = null;
        _isDraggingInternalImage = false;

        if (clearLastClickHistory)
        {
            _lastCompletedClickContainer = null;
            _lastCompletedClickTickMs = 0;
        }
    }

    private void EditorHostBorder_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingInternalImage) return;

        var hit = FindImageCardFromSource(e.OriginalSource as DependencyObject)
                  ?? FindImageCardAtEditorPoint(e.GetPosition(EditorBox));
        if (hit is null)
        {
            ResetImageInteractionState(clearLastClickHistory: true);
            return;
        }

        var (card, container) = hit.Value;
        var clickPos = e.GetPosition(this);
        var nowMs = Environment.TickCount64;

        BeginImagePointerPress(card, container, clickPos, e.ClickCount, nowMs, captureMouse: true);
        e.Handled = true;
    }

    private void EditorHostBorder_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_imagePointerState is not (ImagePointerState.PressedSingleClick or ImagePointerState.PressedSecondClick))
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ResetImageInteractionState(clearLastClickHistory: false);
            return;
        }

        var currentPos = e.GetPosition(this);
        if (TryStartImageDragOnMove(currentPos))
        {
            e.Handled = true;
        }
    }

    private void EditorHostBorder_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_imagePointerState is not (ImagePointerState.PressedSingleClick or ImagePointerState.PressedSecondClick))
        {
            return;
        }

        var upPos = e.GetPosition(this);
        var nowMs = Environment.TickCount64;
        CompleteImagePointerRelease(upPos, nowMs, deferDialogOpen: true);
        e.Handled = true;
    }

    private void EditorHostBorder_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_imagePointerState is ImagePointerState.PressedSingleClick or ImagePointerState.PressedSecondClick &&
            !_isDraggingInternalImage)
        {
            _imagePointerState = ImagePointerState.Idle;
            _imageDragStartPoint = null;
            _pressedImageContainer = null;
            _pressedImageCard = null;
        }
    }

    private void BeginImagePointerPress(
        Border card,
        InlineUIContainer container,
        Point clickPos,
        int clickCount,
        long nowTickMs,
        bool captureMouse)
    {
        // Mesmo em um 2º clique rápido, NÃO disparamos duplo clique no MouseDown:
        // aguardamos MouseMove (prioridade para arraste) ou MouseUp sem movimento (confirma duplo clique).
        var isSecondClick = IsSecondClickCandidate(container, clickPos, clickCount, nowTickMs);

        _pressedImageCard = card;
        _pressedImageContainer = container;
        _imageDragStartPoint = clickPos;
        _imagePointerState = isSecondClick
            ? ImagePointerState.PressedSecondClick
            : ImagePointerState.PressedSingleClick;

        if (captureMouse)
        {
            EditorHostBorder.CaptureMouse();
        }
    }

    private bool TryStartImageDragOnMove(Point currentPos)
    {
        if (IsReadOnly ||
            _isDraggingInternalImage ||
            _imagePointerState is not (ImagePointerState.PressedSingleClick or ImagePointerState.PressedSecondClick) ||
            !_imageDragStartPoint.HasValue ||
            _pressedImageContainer is not { Parent: not null } container ||
            _pressedImageCard is not { } card)
        {
            return false;
        }

        var dx = Math.Abs(currentPos.X - _imageDragStartPoint.Value.X);
        var dy = Math.Abs(currentPos.Y - _imageDragStartPoint.Value.Y);
        var minDx = Math.Max(4.0, SystemParameters.MinimumHorizontalDragDistance);
        var minDy = Math.Max(4.0, SystemParameters.MinimumVerticalDragDistance);

        if (dx < minDx && dy < minDy)
        {
            return false;
        }

        // Movimento detectado: arraste SEMPRE vence e cancela qualquer duplo clique pendente!
        if (EditorHostBorder.IsMouseCaptured)
        {
            EditorHostBorder.ReleaseMouseCapture();
        }

        _imagePointerState = ImagePointerState.Dragging;
        _isDraggingInternalImage = true;
        _imageDragStartPoint = null;
        _pressedImageContainer = null;
        _pressedImageCard = null;
        _lastCompletedClickContainer = null;
        _lastCompletedClickTickMs = 0;

        var currentSeg = container.Tag as RichImageSegment;
        if (currentSeg is null)
        {
            ResetImageInteractionState(clearLastClickHistory: true);
            return false;
        }

        if (ImageDragStartedOverride is not null)
        {
            try
            {
                ImageDragStartedOverride(container, currentSeg);
            }
            finally
            {
                ResetImageInteractionState(clearLastClickHistory: true);
            }
            return true;
        }

        var prevOpacity = card.Opacity;
        card.Opacity = 0.55;
        try
        {
            var dragData = new DataObject();
            dragData.SetData(InternalDragImageFormat, new InternalImageDragPayload(this, container, currentSeg));
            DragDrop.DoDragDrop(EditorHostBorder, dragData, DragDropEffects.Move);
        }
        finally
        {
            card.Opacity = prevOpacity;
            ResetImageInteractionState(clearLastClickHistory: true);
        }

        return true;
    }

    private void CompleteImagePointerRelease(Point upPos, long nowTickMs, bool deferDialogOpen)
    {
        var state = _imagePointerState;
        var container = _pressedImageContainer;

        if (EditorHostBorder.IsMouseCaptured)
        {
            EditorHostBorder.ReleaseMouseCapture();
        }

        _imagePointerState = ImagePointerState.Idle;
        _imageDragStartPoint = null;
        _pressedImageContainer = null;
        _pressedImageCard = null;

        if (container is null || container.Parent is null)
        {
            _lastCompletedClickContainer = null;
            return;
        }

        if (state == ImagePointerState.PressedSecondClick)
        {
            // Duplo clique confirmado sem arraste -> limpa histórico e abre janela de propriedades!
            _lastCompletedClickContainer = null;
            _lastCompletedClickTickMs = 0;

            if (deferDialogOpen)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => OpenImageProperties(container));
            }
            else
            {
                OpenImageProperties(container);
            }
            return;
        }

        // Clique simples sem arraste -> seleciona a imagem e registra timestamp para eventual 2º clique
        _lastCompletedClickContainer = container;
        _lastCompletedClickTickMs = nowTickMs;
        _lastCompletedClickPoint = upPos;

        if (!IsReadOnly)
        {
            EditorBox.Selection.Select(container.ElementStart, container.ElementEnd);
            EditorBox.Focus();
        }
    }

    internal bool IsSecondClickCandidate(InlineUIContainer container, Point clickPos, int clickCount, long nowTickMs)
    {
        if (!ReferenceEquals(_lastCompletedClickContainer, container)) return false;

        if (clickCount >= 2)
        {
            var dx2 = Math.Abs(clickPos.X - _lastCompletedClickPoint.X);
            var dy2 = Math.Abs(clickPos.Y - _lastCompletedClickPoint.Y);
            return dx2 <= DoubleClickMaxDistancePx && dy2 <= DoubleClickMaxDistancePx;
        }

        var elapsed = nowTickMs - _lastCompletedClickTickMs;
        if (elapsed < 0 || elapsed > DoubleClickThresholdMs) return false;

        var dx = Math.Abs(clickPos.X - _lastCompletedClickPoint.X);
        var dy = Math.Abs(clickPos.Y - _lastCompletedClickPoint.Y);
        return dx <= DoubleClickMaxDistancePx && dy <= DoubleClickMaxDistancePx;
    }

    // Helpers internos para testes automatizados STA da máquina de estados clique / arraste / duplo clique
    internal void SimulateImageMouseDownForTest(InlineUIContainer container, Point pos, int clickCount, long nowTickMs)
    {
        var card = container.Child as Border ?? new Border();
        BeginImagePointerPress(card, container, pos, clickCount, nowTickMs, captureMouse: false);
    }

    internal bool SimulateImageMouseMoveForTest(Point currentPos) => TryStartImageDragOnMove(currentPos);

    internal void SimulateImageMouseUpForTest(Point upPos, long nowTickMs) =>
        CompleteImagePointerRelease(upPos, nowTickMs, deferDialogOpen: false);

    internal bool SimulateImageClickForTest(InlineUIContainer container, Point clickPos, int clickCount, long nowTickMs)
    {
        var card = container.Child as Border ?? new Border();
        BeginImagePointerPress(card, container, clickPos, clickCount, nowTickMs, captureMouse: false);
        var willOpenProperties = _imagePointerState == ImagePointerState.PressedSecondClick;
        CompleteImagePointerRelease(clickPos, nowTickMs + 10, deferDialogOpen: false);
        return willOpenProperties;
    }

    private static (Border Card, InlineUIContainer Container)? FindImageCardFromSource(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is Border border &&
                border.Tag is InlineUIContainer container &&
                container.Tag is RichImageSegment)
            {
                return (border, container);
            }

            if (current is RichTextBox)
            {
                break;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private (Border Card, InlineUIContainer Container)? FindImageCardAtEditorPoint(Point pointInEditor)
    {
        var ptr = EditorBox.GetPositionFromPoint(pointInEditor, snapToText: false);
        if (ptr is null) return null;

        InlineUIContainer? container = ptr.Parent as InlineUIContainer;
        if (container is null && ptr.GetAdjacentElement(LogicalDirection.Forward) is InlineUIContainer fwd)
        {
            container = fwd;
        }
        else if (container is null && ptr.GetAdjacentElement(LogicalDirection.Backward) is InlineUIContainer bwd)
        {
            container = bwd;
        }

        if (container is { Tag: RichImageSegment, Child: Border card })
        {
            var topLeft = card.TranslatePoint(new Point(0, 0), EditorBox);
            var bounds = new Rect(topLeft, new Size(card.ActualWidth, card.ActualHeight));
            if (bounds.Width > 0 && bounds.Height > 0 && bounds.Contains(pointInEditor))
            {
                return (card, container);
            }
        }

        return null;
    }

    internal void OpenImageProperties(InlineUIContainer container)
    {
        if (container.Parent is null || container.Tag is not RichImageSegment currentSeg) return;

        ResetImageInteractionState(clearLastClickHistory: true);

        try
        {
            if (ImagePropertiesHandlerOverride is not null)
            {
                var overrideResult = ImagePropertiesHandlerOverride(container, currentSeg);
                if (!IsReadOnly && overrideResult is not null && overrideResult != currentSeg)
                {
                    ApplyImageProperties(container, overrideResult);
                }
                return;
            }

            var fullPath = ResolveImageFullPath(currentSeg.RelativePath);
            var dialog = new ImagePropertiesDialog(fullPath, currentSeg, IsReadOnly, _clipboardService)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() == true && !IsReadOnly && dialog.UpdatedSegment is { } updated && updated != currentSeg)
            {
                ApplyImageProperties(container, updated);
            }
        }
        finally
        {
            ResetImageInteractionState(clearLastClickHistory: true);
        }
    }

    internal bool ApplyImageProperties(InlineUIContainer targetContainer, RichImageSegment updatedSegment)
    {
        if (IsReadOnly || targetContainer.Parent is not Paragraph para) return false;

        var normalized = updatedSegment with
        {
            Name = string.IsNullOrWhiteSpace(updatedSegment.Name)
                ? Path.GetFileName(updatedSegment.RelativePath)
                : updatedSegment.Name.Trim(),
            DisplayWidth = RichImageDefaults.NormalizeDimension(updatedSegment.DisplayWidth),
            DisplayHeight = RichImageDefaults.NormalizeDimension(updatedSegment.DisplayHeight),
            Alignment = RichImageDefaults.NormalizeAlignment(updatedSegment.Alignment)
        };

        RecordCurrentSnapshot();
        _suppressChangeTracking = true;
        InlineUIContainer replacement;
        try
        {
            replacement = CreateInlineImageContainer(normalized);
            para.Inlines.InsertBefore(targetContainer, replacement);
            para.Inlines.Remove(targetContainer);
            para.TextAlignment = ToTextAlignment(normalized.Alignment);
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        EditorBox.Selection.Select(replacement.ElementStart, replacement.ElementEnd);
        EditorBox.Focus();
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static TextAlignment ToTextAlignment(string? alignment) =>
        RichImageDefaults.NormalizeAlignment(alignment) switch
        {
            "center" => TextAlignment.Center,
            "right" => TextAlignment.Right,
            _ => TextAlignment.Left
        };

    private void OpenImageViewer(string fullPath, RichImageSegment imgSeg)
    {
        var viewer = new ImageViewerDialog(fullPath, imgSeg.RelativePath, imgSeg.Name, _clipboardService)
        {
            Owner = Window.GetWindow(this)
        };
        viewer.ShowDialog();
    }

    private void ExportSingleImage(string fullPath, string displayName)
    {
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return;
        var ext = Path.GetExtension(fullPath);
        var dlg = new SaveFileDialog
        {
            Title = "Exportar Imagem",
            FileName = displayName,
            DefaultExt = ext,
            Filter = $"Imagem (*{ext})|*{ext}|Todos os arquivos (*.*)|*.*"
        };

        if (dlg.ShowDialog(Window.GetWindow(this)) == true)
        {
            File.Copy(fullPath, dlg.FileName, overwrite: true);
        }
    }

    private void RemoveInlineImageContainer(InlineUIContainer container)
    {
        if (IsReadOnly) return;
        RecordCurrentSnapshot();

        if (container.Parent is Paragraph para)
        {
            para.Inlines.Remove(container);
            if (para.Inlines.Count == 0 && EditorBox.Document.Blocks.Count > 1)
            {
                EditorBox.Document.Blocks.Remove(para);
            }
        }

        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
    }

    private static BitmapImage? LoadThumbnailDirect(string absolutePath, int decodePixelWidth = 520)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodePixelWidth > 0)
            {
                bmp.DecodePixelWidth = decodePixelWidth;
            }
            bmp.UriSource = new Uri(absolutePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static UIElement BuildMissingImagePlaceholder(string name) =>
        new TextBlock
        {
            Text = $"🖼️ Imagem vinculada: {name}",
            FontSize = 12,
            FontStyle = FontStyles.Italic,
            Opacity = 0.8
        };

    private string ResolveImageFullPath(string relativePath)
    {
        if (_imageService is not null)
        {
            var resolved = _imageService.ResolveAbsolutePath(relativePath);
            if (!string.IsNullOrEmpty(resolved)) return resolved;
        }

        if (string.IsNullOrWhiteSpace(_imagesRootDirectory) || string.IsNullOrWhiteSpace(relativePath))
        {
            return string.Empty;
        }

        var clean = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var imagesPrefix = "images" + Path.DirectorySeparatorChar;
        if (clean.StartsWith(imagesPrefix, StringComparison.OrdinalIgnoreCase))
        {
            clean = clean[imagesPrefix.Length..];
        }

        return Path.Combine(_imagesRootDirectory, clean);
    }

    private (List<IReadOnlyList<RichLineSegment>> Lines, List<double> LineSpacings, List<int> Indents) ExtractLineSegmentsAndSpacingsFromFlowDocument(FlowDocument doc)
    {
        var result = new List<IReadOnlyList<RichLineSegment>>();
        var spacings = new List<double>();
        var indents = new List<int>();
        var baseFam = _baseFontFamily;
        var baseSz = _baseFontSize;

        foreach (var para in doc.Blocks.OfType<Paragraph>())
        {
            var startCount = result.Count;
            var currentLine = new List<RichLineSegment>();
            CollectInlines(para.Inlines, currentLine, result, baseFam, baseSz,
                inheritedBold: false, inheritedItalic: false, inheritedUnderline: false, inheritedStrike: false,
                inheritedFamily: null, inheritedSize: null, inheritedColorHex: null);
            result.Add(currentLine);

            var paraSpacing = GetParagraphLineSpacing(para);
            var isListPara = MultilevelListEngine.ParseLine(GetParagraphText(para)).Kind != ListKind.None;
            var paraIndent = isListPara ? RichIndentDefaults.DefaultLevel : GetParagraphIndentLevel(para);

            var emittedLines = result.Count - startCount;
            for (var k = 0; k < emittedLines; k++)
            {
                spacings.Add(paraSpacing);
                indents.Add(paraIndent);
            }
        }

        if (result.Count == 0)
        {
            result.Add([]);
            spacings.Add(RichLineSpacingDefaults.DefaultSpacing);
            indents.Add(RichIndentDefaults.DefaultLevel);
        }

        return (result, spacings, indents);
    }

    private void CollectInlines(
        InlineCollection inlines,
        List<RichLineSegment> currentLine,
        List<IReadOnlyList<RichLineSegment>> allLines,
        string baseFamily,
        int baseSize,
        bool inheritedBold,
        bool inheritedItalic,
        bool inheritedUnderline,
        bool inheritedStrike,
        string? inheritedFamily,
        int? inheritedSize,
        string? inheritedColorHex)
    {
        foreach (var inline in inlines)
        {
            if (inline is LineBreak)
            {
                allLines.Add(currentLine.ToList());
                currentLine.Clear();
                continue;
            }

            if (inline is InlineUIContainer container && container.Tag is RichImageSegment imgSeg)
            {
                currentLine.Add(imgSeg);
                continue;
            }

            var bold = inheritedBold || inline.FontWeight >= FontWeights.Bold;
            var italic = inheritedItalic || inline.FontStyle == FontStyles.Italic;
            var (hasU, hasS) = InspectUserDecorations(inline.TextDecorations);
            var underline = inheritedUnderline || hasU;
            var strike = inheritedStrike || hasS;

            var family = inline.ReadLocalValue(TextElement.FontFamilyProperty) != DependencyProperty.UnsetValue
                ? inline.FontFamily?.Source
                : inheritedFamily;

            var size = inline.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue
                ? (int)Math.Round(inline.FontSize)
                : inheritedSize;

            var colorHex = inheritedColorHex;
            var localFg = inline.ReadLocalValue(TextElement.ForegroundProperty);
            if (localFg != DependencyProperty.UnsetValue &&
                localFg is SolidColorBrush scb &&
                !ReferenceEquals(scb, ClearForegroundSentinelBrush) &&
                !_activeSyntaxBrushes.Contains(scb))
            {
                colorHex = $"#{scb.Color.R:X2}{scb.Color.G:X2}{scb.Color.B:X2}";
            }

            if (inline is Run run)
            {
                if (!string.IsNullOrEmpty(run.Text))
                {
                    var effFam = !string.IsNullOrWhiteSpace(family) &&
                                 !string.Equals(family, baseFamily, StringComparison.OrdinalIgnoreCase)
                        ? family
                        : null;
                    var effSz = size.HasValue && size.Value != baseSize ? size.Value : (int?)null;

                    currentLine.Add(new RichTextRunSegment(run.Text, bold, italic, underline, strike, effFam, effSz, colorHex));
                }
            }
            else if (inline is Span span)
            {
                CollectInlines(span.Inlines, currentLine, allLines, baseFamily, baseSize,
                    bold, italic, underline, strike, family, size, colorHex);
            }
        }
    }

    /// <summary>
    /// Ignora sublinhados transitórios de erro ortográfico (pen vermelho) ao extrair formatação persistida do usuário.
    /// </summary>
    private static (bool Underline, bool Strike) InspectUserDecorations(TextDecorationCollection? decs)
    {
        if (decs is null || decs.Count == 0) return (false, false);
        var u = false;
        var s = false;
        foreach (var d in decs)
        {
            if (d.Location == TextDecorationLocation.Underline)
            {
                // Sublinhado de ortografia usa Pen vermelho dedicado; não deve ser persistido como Underline do usuário
                if (d.Pen is { Brush: SolidColorBrush scb } && scb.Color == Color.FromRgb(239, 68, 68))
                {
                    continue;
                }
                u = true;
            }
            else if (d.Location == TextDecorationLocation.Strikethrough)
            {
                s = true;
            }
        }
        return (u, s);
    }

    private static void AppendInlinePlainText(InlineCollection inlines, StringBuilder sb)
    {
        foreach (var inline in inlines)
        {
            if (inline is Run run) sb.Append(run.Text);
            else if (inline is LineBreak) sb.Append('\n');
            else if (inline is Span span) AppendInlinePlainText(span.Inlines, sb);
        }
    }

    // =========================================================================
    // Eventos de Teclado, Clipboard Multi-Formato, SQL Enter, Listas e Ctrl+Space
    // =========================================================================

    private void EditorBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;

        if (mods == ModifierKeys.Control && e.Key == Key.F)
        {
            OpenFindBar();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F3)
        {
            if (FindBarBorder.Visibility == Visibility.Visible || _findMatches.Count > 0)
            {
                NavigateFindMatch(mods.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (LineSpacingPopup.IsOpen)
            {
                BtnLineSpacing.IsChecked = false;
                e.Handled = true;
                return;
            }
            if (AssistPopup.IsOpen)
            {
                AssistPopup.IsOpen = false;
                e.Handled = true;
                return;
            }
            if (FindBarBorder.Visibility == Visibility.Visible)
            {
                CloseFindBar();
                e.Handled = true;
                return;
            }
        }

        // Cópia multi-formato (RTF + HTML Base64 + DIB + PNG + UnicodeText) para Word/Web/Notas
        if (mods == ModifierKeys.Control && e.Key == Key.C && !EditorBox.Selection.IsEmpty && _clipboardService is not null)
        {
            CopySelectionToRichClipboard();
            e.Handled = true;
            return;
        }

        if (IsReadOnly) return;

        if (mods == ModifierKeys.Control && e.Key == Key.X && !EditorBox.Selection.IsEmpty && _clipboardService is not null)
        {
            RecordCurrentSnapshot();
            CopySelectionToRichClipboard();
            EditorBox.Selection.Text = string.Empty;
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && e.Key == Key.S)
        {
            SaveRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && e.Key == Key.Space)
        {
            _ = OpenAssistPopupAsync();
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && e.Key == Key.Z)
        {
            PerformUndo();
            e.Handled = true;
            return;
        }

        if ((mods == ModifierKeys.Control && e.Key == Key.Y) ||
            (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z))
        {
            PerformRedo();
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && e.Key == Key.B) { ToggleBold(); e.Handled = true; return; }
        if (mods == ModifierKeys.Control && e.Key == Key.I) { ToggleItalic(); e.Handled = true; return; }
        if (mods == ModifierKeys.Control && e.Key == Key.U) { ToggleUnderline(); e.Handled = true; return; }

        if (mods == ModifierKeys.None && e.Key == Key.F5)
        {
            InsertCurrentDateTime();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Tab && (mods == ModifierKeys.None || mods == ModifierKeys.Shift))
        {
            if (HandleTabKey(isShift: mods == ModifierKeys.Shift))
            {
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Enter && (mods == ModifierKeys.None || mods == ModifierKeys.Shift))
        {
            if (HandleListEnterKey(isShift: mods == ModifierKeys.Shift))
            {
                e.Handled = true;
                return;
            }

            if (mods == ModifierKeys.None && HandleSqlAutoIndentEnter())
            {
                e.Handled = true;
                return;
            }

            // Preserva o espaçamento entre linhas e o recuo do parágrafo atual no novo parágrafo criado pelo Enter nativo
            var sourcePara = EditorBox.Selection.Start.Paragraph ?? EditorBox.CaretPosition.Paragraph;
            var sourceSpacing = GetParagraphLineSpacing(sourcePara);
            var sourceIndent = GetParagraphIndentLevel(sourcePara);
            _pendingEnterLineSpacing = !RichLineSpacingDefaults.IsDefault(sourceSpacing) ? sourceSpacing : null;
            _pendingEnterIndentLevel = sourceIndent > RichIndentDefaults.DefaultLevel ? sourceIndent : null;
            _pendingEnterSourceParagraph = (_pendingEnterLineSpacing.HasValue || _pendingEnterIndentLevel.HasValue) ? sourcePara : null;
        }

        if (e.Key == Key.Back && mods == ModifierKeys.None && EditorBox.Selection.IsEmpty)
        {
            if (HandleListBackspaceKey())
            {
                e.Handled = true;
                return;
            }
        }

        if (e.Key is Key.Space or Key.Enter or Key.Tab or Key.OemPeriod or Key.OemComma)
        {
            _historyDebounceTimer.Stop();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, RecordCurrentSnapshot);
        }
    }

    private void EditorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressChangeTracking) return;

        if (_pendingEnterLineSpacing.HasValue || _pendingEnterIndentLevel.HasValue)
        {
            var inheritedSpacing = _pendingEnterLineSpacing;
            var inheritedIndent = _pendingEnterIndentLevel;
            var sourcePara = _pendingEnterSourceParagraph;
            _pendingEnterLineSpacing = null;
            _pendingEnterIndentLevel = null;
            _pendingEnterSourceParagraph = null;

            var newPara = EditorBox.CaretPosition.Paragraph;
            if (ReferenceEquals(newPara, sourcePara) && sourcePara?.NextBlock is Paragraph nextSibling)
            {
                newPara = nextSibling;
            }

            if (newPara is not null)
            {
                _suppressChangeTracking = true;
                try
                {
                    if (inheritedSpacing.HasValue && !RichLineSpacingDefaults.AreEqual(GetParagraphLineSpacing(newPara), inheritedSpacing.Value))
                    {
                        ApplyLineSpacingToParagraph(newPara, inheritedSpacing.Value);
                    }

                    if (inheritedIndent.HasValue && GetParagraphIndentLevel(newPara) != inheritedIndent.Value)
                    {
                        ApplyParagraphIndent(newPara, inheritedIndent.Value);
                    }
                }
                finally
                {
                    _suppressChangeTracking = false;
                }
            }
            SyncLineSpacingToolbarState();
        }

        if (_activeHighlightRanges.Count > 0) ClearFindHighlights();

        _historyDebounceTimer.Stop();
        _historyDebounceTimer.Start();
        ContentModified?.Invoke(this, EventArgs.Empty);

        if (_spellCheckEnabled && !IsReadOnly)
        {
            ScheduleSpellCheck();
        }
    }

    private void EditorBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressChangeTracking) return;
        SyncToolbarToSelection();
    }

    // =========================================================================
    // Clipboard Rico: Copiar (Word/Web/Notas) e Colar (Print/Arquivo/HTML/Interno)
    // =========================================================================

    private void CopySelectionToRichClipboard()
    {
        if (_clipboardService is null || EditorBox.Selection.IsEmpty) return;

        var selectedLines = ExtractSelectionLineSegments();
        if (selectedLines.Count == 0) return;

        var singleImageOnly = selectedLines.Count == 1 &&
                              selectedLines[0].Count == 1 &&
                              selectedLines[0][0] is RichImageSegment;

        _clipboardService.CopyRichContent(selectedLines, _baseFontFamily, _baseFontSize, singleImageOnly);
    }

    private List<IReadOnlyList<RichLineSegment>> ExtractSelectionLineSegments()
    {
        var selStart = EditorBox.Selection.Start;
        var selEnd = EditorBox.Selection.End;
        var result = new List<IReadOnlyList<RichLineSegment>>();
        var currentLine = new List<RichLineSegment>();
        Paragraph? lastPara = null;

        var nav = selStart;
        while (nav is not null && nav.CompareTo(selEnd) < 0)
        {
            var curPara = nav.Paragraph;
            if (lastPara is not null && curPara is not null && !ReferenceEquals(lastPara, curPara))
            {
                result.Add(currentLine.ToList());
                currentLine.Clear();
            }
            if (curPara is not null) lastPara = curPara;

            var ctx = nav.GetPointerContext(LogicalDirection.Forward);
            if (ctx == TextPointerContext.Text && nav.Parent is Run run)
            {
                var segStart = Math.Max(0, run.ContentStart.GetOffsetToPosition(nav));
                var segEndPtr = selEnd.CompareTo(run.ContentEnd) < 0 ? selEnd : run.ContentEnd;
                var segEnd = Math.Clamp(run.ContentStart.GetOffsetToPosition(segEndPtr), segStart, run.Text.Length);

                if (segEnd > segStart)
                {
                    var slice = run.Text.Substring(segStart, segEnd - segStart);
                    var bold = run.FontWeight >= FontWeights.Bold;
                    var italic = run.FontStyle == FontStyles.Italic;
                    var (hasU, hasS) = InspectUserDecorations(run.TextDecorations);
                    var fam = run.ReadLocalValue(TextElement.FontFamilyProperty) != DependencyProperty.UnsetValue ? run.FontFamily?.Source : null;
                    var sz = run.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue ? (int)Math.Round(run.FontSize) : (int?)null;
                    string? colorHex = null;
                    var localFg = run.ReadLocalValue(TextElement.ForegroundProperty);
                    if (localFg != DependencyProperty.UnsetValue &&
                        localFg is SolidColorBrush scb &&
                        !ReferenceEquals(scb, ClearForegroundSentinelBrush) &&
                        !_activeSyntaxBrushes.Contains(scb))
                    {
                        colorHex = $"#{scb.Color.R:X2}{scb.Color.G:X2}{scb.Color.B:X2}";
                    }

                    currentLine.Add(new RichTextRunSegment(slice, bold, italic, hasU, hasS, fam, sz, colorHex));
                }

                nav = run.ContentEnd.GetNextContextPosition(LogicalDirection.Forward);
                continue;
            }

            if (ctx == TextPointerContext.EmbeddedElement &&
                nav.GetAdjacentElement(LogicalDirection.Forward) is UIElement &&
                nav.Parent is InlineUIContainer container &&
                container.Tag is RichImageSegment imgSeg)
            {
                currentLine.Add(imgSeg);
            }

            nav = nav.GetNextContextPosition(LogicalDirection.Forward);
        }

        if (currentLine.Count > 0 || result.Count == 0)
        {
            result.Add(currentLine);
        }

        return result;
    }

    // =========================================================================
    // Drag & Drop Interno Seguro (nunca lê o Clipboard do Windows durante arraste)
    // =========================================================================

    private void EditorBox_OnCopying(object sender, DataObjectCopyingEventArgs e)
    {
        if (!e.IsDragDrop || EditorBox.Selection.IsEmpty) return;

        var lines = ExtractSelectionLineSegments();
        var hasImages = lines.Any(line => line.Any(seg => seg is RichImageSegment));

        _activeDragSelStart = EditorBox.Selection.Start;
        _activeDragSelEnd = EditorBox.Selection.End;

        e.DataObject.SetData(InternalDragSelectionFormat, new InternalSelectionDragPayload(this, lines, hasImages));
    }

    private void EditorBox_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (IsReadOnly)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(InternalDragImageFormat))
        {
            if (!EditorBox.IsKeyboardFocusWithin) EditorBox.Focus();
            var pos = EditorBox.GetPositionFromPoint(e.GetPosition(EditorBox), snapToText: true);
            if (pos is not null) EditorBox.CaretPosition = pos;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(InternalDragSelectionFormat) &&
            e.Data.GetData(InternalDragSelectionFormat) is InternalSelectionDragPayload selPayload &&
            selPayload.ContainsImages)
        {
            if (!EditorBox.IsKeyboardFocusWithin) EditorBox.Focus();
            var pos = EditorBox.GetPositionFromPoint(e.GetPosition(EditorBox), snapToText: true);
            if (pos is not null) EditorBox.CaretPosition = pos;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        if (ExtractImageFilesFromDataObject(e.Data).Count > 0)
        {
            var pos = EditorBox.GetPositionFromPoint(e.GetPosition(EditorBox), snapToText: true);
            if (pos is not null) EditorBox.CaretPosition = pos;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private async void EditorBox_PreviewDrop(object sender, DragEventArgs e)
    {
        if (IsReadOnly)
        {
            e.Handled = true;
            return;
        }

        // 1. Arraste direto de um card de imagem inline
        if (e.Data.GetDataPresent(InternalDragImageFormat) &&
            e.Data.GetData(InternalDragImageFormat) is InternalImageDragPayload imgPayload)
        {
            e.Handled = true;
            var dropPos = EditorBox.GetPositionFromPoint(e.GetPosition(EditorBox), snapToText: true)
                          ?? EditorBox.Document.ContentEnd;

            if (ReferenceEquals(imgPayload.SourceEditor, this))
            {
                MoveInlineImageContainer(imgPayload.SourceContainer, imgPayload.ImageSegment, dropPos);
            }
            else
            {
                RecordCurrentSnapshot();
                EditorBox.CaretPosition = dropPos;
                InsertInlineImageAtCaret(imgPayload.ImageSegment);
                RecordCurrentSnapshot();
                ContentModified?.Invoke(this, EventArgs.Empty);
            }
            return;
        }

        // 2. Arraste de uma seleção do RichTextBox contendo imagem(ns) inline
        if (e.Data.GetDataPresent(InternalDragSelectionFormat) &&
            e.Data.GetData(InternalDragSelectionFormat) is InternalSelectionDragPayload selPayload &&
            selPayload.ContainsImages)
        {
            e.Handled = true;
            var dropPos = EditorBox.GetPositionFromPoint(e.GetPosition(EditorBox), snapToText: true)
                          ?? EditorBox.Document.ContentEnd;

            if (ReferenceEquals(selPayload.SourceEditor, this))
            {
                MoveSelectionWithImages(selPayload.Lines, dropPos);
            }
            else
            {
                RecordCurrentSnapshot();
                EditorBox.CaretPosition = dropPos;
                InsertRichLinesAtCaret(selPayload.Lines);
                RecordCurrentSnapshot();
                ContentModified?.Invoke(this, EventArgs.Empty);
            }

            _activeDragSelStart = null;
            _activeDragSelEnd = null;
            return;
        }

        // 3. Arraste de arquivo(s) de imagem externos do Windows Explorer (lê de e.Data, nunca do Clipboard!)
        var droppedImageFiles = ExtractImageFilesFromDataObject(e.Data);
        if (droppedImageFiles.Count > 0 && _imageService is not null)
        {
            e.Handled = true;
            var dropPos = EditorBox.GetPositionFromPoint(e.GetPosition(EditorBox), snapToText: true)
                          ?? EditorBox.Document.ContentEnd;

            RecordCurrentSnapshot();
            EditorBox.CaretPosition = dropPos;
            foreach (var file in droppedImageFiles)
            {
                var res = await _imageService.ImportImageFileAsync(file);
                if (res.Success && res.Value is not null)
                {
                    InsertInlineImageAtCaret(new RichImageSegment(res.Value.RelativePath, res.Value.OriginalName));
                }
            }
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
        }
    }

    internal bool MoveInlineImageContainer(InlineUIContainer sourceContainer, RichImageSegment imgSeg, TextPointer dropPosition)
    {
        if (IsReadOnly) return false;
        if (sourceContainer.Parent is not Paragraph sourcePara) return false;

        var targetPara = dropPosition.Paragraph ?? EditorBox.Document.Blocks.OfType<Paragraph>().LastOrDefault();
        if (targetPara is null) return false;

        // Soltou na mesma linha da própria imagem -> preserva intacta sem alterar nem duplicar
        if (ReferenceEquals(sourcePara, targetPara)) return false;

        RecordCurrentSnapshot();
        _suppressChangeTracking = true;
        Paragraph imagePara;
        try
        {
            var targetIsEmpty = string.IsNullOrEmpty(GetParagraphText(targetPara)) && targetPara.Inlines.Count == 0;
            if (targetIsEmpty)
            {
                imagePara = targetPara;
            }
            else
            {
                imagePara = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
                var insertBefore = dropPosition.CompareTo(targetPara.ContentStart) <= 0 ||
                                   (ReferenceEquals(targetPara.NextBlock, sourcePara) &&
                                    dropPosition.CompareTo(targetPara.ContentEnd) < 0);
                if (insertBefore)
                {
                    EditorBox.Document.Blocks.InsertBefore(targetPara, imagePara);
                }
                else
                {
                    EditorBox.Document.Blocks.InsertAfter(targetPara, imagePara);
                }
            }

            // Remove o container da posição original (e o parágrafo antigo se ficou vazio)
            sourcePara.Inlines.Remove(sourceContainer);
            if (sourcePara.Inlines.Count == 0 && !ReferenceEquals(sourcePara, imagePara) && EditorBox.Document.Blocks.Count > 1)
            {
                EditorBox.Document.Blocks.Remove(sourcePara);
            }

            // Recria o container limpo com a mesma imagem original (sem tocar no arquivo nem no Clipboard)
            imagePara.TextAlignment = ToTextAlignment(imgSeg.Alignment);
            imagePara.Inlines.Add(CreateInlineImageContainer(imgSeg));

            // Garante uma linha livre abaixo se a imagem ficou no último bloco da nota
            if (ReferenceEquals(imagePara, EditorBox.Document.Blocks.LastBlock))
            {
                var afterPara = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
                EditorBox.Document.Blocks.InsertAfter(imagePara, afterPara);
            }

            EditorBox.CaretPosition = (imagePara.NextBlock as Paragraph)?.ContentStart ?? imagePara.ContentEnd;
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        EditorBox.Focus();
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal bool MoveSelectionWithImages(IReadOnlyList<IReadOnlyList<RichLineSegment>> lines, TextPointer dropPosition)
    {
        if (IsReadOnly || lines.Count == 0) return false;

        var srcStart = _activeDragSelStart ?? EditorBox.Selection.Start;
        var srcEnd = _activeDragSelEnd ?? EditorBox.Selection.End;

        // Se a seleção contém exatamente uma única imagem inline, reutiliza o fluxo cirúrgico MoveInlineImageContainer
        if (lines.Count == 1 && lines[0].Count == 1 && lines[0][0] is RichImageSegment singleImg)
        {
            var singleContainer = FindFirstImageContainerInRange(srcStart, srcEnd);
            if (singleContainer is not null)
            {
                return MoveInlineImageContainer(singleContainer, singleImg, dropPosition);
            }
        }

        // Se soltou dentro da própria seleção sendo arrastada -> no-op seguro
        if (dropPosition.CompareTo(srcStart) >= 0 && dropPosition.CompareTo(srcEnd) <= 0)
        {
            return false;
        }

        // Captura âncora estável de destino (com gravidade Forward) antes de remover a origem
        var stableDropPos = dropPosition.GetPositionAtOffset(0, LogicalDirection.Forward) ?? dropPosition;

        RecordCurrentSnapshot();
        _suppressChangeTracking = true;
        try
        {
            var srcStartPara = srcStart.Paragraph;
            var srcRange = new TextRange(srcStart, srcEnd);
            srcRange.Text = string.Empty;

            // Limpa eventual parágrafo vazio deixado pela imagem removida (desde que não seja o destino)
            if (srcStartPara is not null &&
                srcStartPara.Parent is not null &&
                !ReferenceEquals(srcStartPara, stableDropPos.Paragraph) &&
                string.IsNullOrEmpty(GetParagraphText(srcStartPara)) &&
                srcStartPara.Inlines.Count == 0 &&
                EditorBox.Document.Blocks.Count > 1)
            {
                EditorBox.Document.Blocks.Remove(srcStartPara);
            }

            EditorBox.Selection.Select(stableDropPos, stableDropPos);
            EditorBox.CaretPosition = stableDropPos;
            InsertRichLinesAtCaret(lines);
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        EditorBox.Focus();
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static InlineUIContainer? FindFirstImageContainerInRange(TextPointer start, TextPointer end)
    {
        var nav = start;
        while (nav is not null && nav.CompareTo(end) < 0)
        {
            if (nav.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.EmbeddedElement &&
                nav.Parent is InlineUIContainer container &&
                container.Tag is RichImageSegment)
            {
                return container;
            }
            nav = nav.GetNextContextPosition(LogicalDirection.Forward);
        }
        return null;
    }

    internal void ProcessPastingForTest(DataObjectPastingEventArgs e) => EditorBox_OnPasting(EditorBox, e);

    private static IReadOnlyList<string> ExtractImageFilesFromDataObject(IDataObject? dataObject)
    {
        if (dataObject is null) return [];
        try
        {
            if (!dataObject.GetDataPresent(DataFormats.FileDrop)) return [];
            if (dataObject.GetData(DataFormats.FileDrop) is not string[] files) return [];

            return files
                .Where(f => !string.IsNullOrWhiteSpace(f) &&
                            File.Exists(f) &&
                            SupportedDropImageExtensions.Contains(Path.GetExtension(f)))
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private async void HandleDragDropPasting(DataObjectPastingEventArgs e)
    {
        // 1. Arraste interno já tratado ou cancelado no PreviewDrop — nunca recorrer ao Clipboard!
        if (e.DataObject.GetDataPresent(InternalDragImageFormat))
        {
            e.CancelCommand();
            return;
        }

        if (e.DataObject.GetDataPresent(InternalDragSelectionFormat) &&
            e.DataObject.GetData(InternalDragSelectionFormat) is InternalSelectionDragPayload selPayload &&
            selPayload.ContainsImages)
        {
            e.CancelCommand();
            return;
        }

        // 2. Arquivos de imagem vindos do próprio DataObject do arraste (nunca do Clipboard)
        var droppedImages = ExtractImageFilesFromDataObject(e.DataObject);
        if (droppedImages.Count > 0 && _imageService is not null)
        {
            e.CancelCommand();
            RecordCurrentSnapshot();
            foreach (var file in droppedImages)
            {
                var res = await _imageService.ImportImageFileAsync(file);
                if (res.Success && res.Value is not null)
                {
                    InsertInlineImageAtCaret(new RichImageSegment(res.Value.RelativePath, res.Value.OriginalName));
                }
            }
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
            return;
        }

        // 3. Arraste de texto puro (interno ou de outro aplicativo): usa exclusivamente e.DataObject
        if (e.DataObject.GetDataPresent(DataFormats.UnicodeText))
        {
            e.FormatToApply = DataFormats.UnicodeText;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, RecordCurrentSnapshot);
            return;
        }

        // Qualquer outro formato desconhecido durante drag: cancela em vez de ler Clipboard indevidamente
        e.CancelCommand();
    }

    private async void EditorBox_OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (IsReadOnly) return;

        // Isolamento rigoroso: durante Drag & Drop (e.IsDragDrop == true), NUNCA usar a área de transferência!
        if (e.IsDragDrop)
        {
            HandleDragDropPasting(e);
            return;
        }

        if (_clipboardService is null || _imageService is null) return;

        // 1. Payload interno rico (texto formatado + imagens entre notas do DailyNotes)
        var internalPayload = _clipboardService.TryGetInternalPayloadMatchingClipboard();
        if (internalPayload is not null)
        {
            e.CancelCommand();
            RecordCurrentSnapshot();
            InsertRichLinesAtCaret(internalPayload.Lines);
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
            return;
        }

        // 2. Arquivos de imagem copiados do Windows Explorer (CF_HDROP)
        var droppedImages = _clipboardService.TryReadClipboardImageFiles();
        if (droppedImages.Count > 0)
        {
            e.CancelCommand();
            RecordCurrentSnapshot();
            foreach (var file in droppedImages)
            {
                var res = await _imageService.ImportImageFileAsync(file);
                if (res.Success && res.Value is not null)
                {
                    InsertInlineImageAtCaret(new RichImageSegment(res.Value.RelativePath, res.Value.OriginalName));
                }
            }
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
            return;
        }

        // 3. PrintScreen / imagem pura na área de transferência (sem texto)
        if (!Clipboard.ContainsText())
        {
            var pngBytes = _clipboardService.TryReadClipboardImageAsPngBytes();
            if (pngBytes is not null && pngBytes.Length > 0)
            {
                e.CancelCommand();
                RecordCurrentSnapshot();
                var res = await _imageService.ImportImageBytesAsync(pngBytes);
                if (res.Success && res.Value is not null)
                {
                    InsertInlineImageAtCaret(new RichImageSegment(res.Value.RelativePath, res.Value.OriginalName));
                    RecordCurrentSnapshot();
                    ContentModified?.Invoke(this, EventArgs.Empty);
                }
                return;
            }
        }

        // 4. HTML externo contendo imagens Data URI Base64 (navegadores / editores web)
        var cfHtml = _clipboardService.TryReadCfHtml();
        var htmlItems = RichClipboardBuilder.ExtractItemsFromExternalCfHtml(cfHtml);
        if (htmlItems.Count > 0)
        {
            e.CancelCommand();
            RecordCurrentSnapshot();
            foreach (var item in htmlItems)
            {
                if (item.IsImage && item.ImageBytes is not null)
                {
                    var res = await _imageService.ImportImageBytesAsync(item.ImageBytes, $"colada{item.Extension ?? ".png"}");
                    if (res.Success && res.Value is not null)
                    {
                        InsertInlineImageAtCaret(new RichImageSegment(res.Value.RelativePath, res.Value.OriginalName));
                    }
                }
                else if (!string.IsNullOrEmpty(item.Text))
                {
                    EditorBox.Selection.Text = item.Text;
                    EditorBox.CaretPosition = EditorBox.Selection.End;
                }
            }
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
            return;
        }

        // 5. Texto puro: força colagem limpa em texto simples sem estilos estranhos de fora e rola até o fim
        if (e.DataObject.GetDataPresent(DataFormats.UnicodeText))
        {
            e.FormatToApply = DataFormats.UnicodeText;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                EditorBox.ScrollToEnd();
                RecordCurrentSnapshot();
            });
        }
    }

    private void InsertRichLinesAtCaret(IReadOnlyList<IReadOnlyList<RichLineSegment>> lines)
    {
        if (!EditorBox.Selection.IsEmpty)
        {
            EditorBox.Selection.Text = string.Empty;
        }

        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                var curPara = EditorBox.CaretPosition.Paragraph;
                var nextPara = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
                if (curPara is not null)
                {
                    ApplyLineSpacingToParagraph(nextPara, GetParagraphLineSpacing(curPara));
                    EditorBox.Document.Blocks.InsertAfter(curPara, nextPara);
                }
                else
                {
                    EditorBox.Document.Blocks.Add(nextPara);
                }
                EditorBox.CaretPosition = nextPara.ContentStart;
            }

            foreach (var seg in lines[i])
            {
                if (seg is RichImageSegment imgSeg)
                {
                    InsertInlineImageAtCaret(imgSeg);
                }
                else if (seg is RichTextRunSegment runSeg && !string.IsNullOrEmpty(runSeg.Text))
                {
                    var para = EditorBox.CaretPosition.Paragraph ?? EnsureCurrentParagraph();
                    var run = CreateRunFromSegment(runSeg);
                    para.Inlines.Add(run);
                    EditorBox.CaretPosition = run.ContentEnd;
                }
            }
        }
    }

    private Paragraph EnsureCurrentParagraph()
    {
        var para = EditorBox.CaretPosition.Paragraph ?? EditorBox.Document.Blocks.OfType<Paragraph>().LastOrDefault();
        if (para is null)
        {
            para = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
            EditorBox.Document.Blocks.Add(para);
        }
        return para;
    }

    private void InsertInlineImageAtCaret(RichImageSegment imgSeg)
    {
        var curPara = EnsureCurrentParagraph();
        var currentText = GetParagraphText(curPara);

        // Isola a imagem em linha própria (paridade exata com note_images.py)
        Paragraph imagePara;
        if (string.IsNullOrEmpty(currentText) && curPara.Inlines.Count == 0)
        {
            imagePara = curPara;
        }
        else
        {
            imagePara = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
            EditorBox.Document.Blocks.InsertAfter(curPara, imagePara);
        }

        imagePara.TextAlignment = ToTextAlignment(imgSeg.Alignment);
        imagePara.Inlines.Add(CreateInlineImageContainer(imgSeg));

        // Garante linha seguinte livre para continuar digitando abaixo da imagem
        var afterPara = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
        ApplyLineSpacingToParagraph(afterPara, GetParagraphLineSpacing(curPara));
        EditorBox.Document.Blocks.InsertAfter(imagePara, afterPara);
        EditorBox.CaretPosition = afterPara.ContentStart;
        EditorBox.Focus();
    }

    private async void BtnInsertImage_Click(object sender, RoutedEventArgs e)
    {
        if (IsReadOnly || _imageService is null) return;

        var dlg = new OpenFileDialog
        {
            Title = "Inserir Imagem na Anotação",
            Filter = "Imagens (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp",
            Multiselect = true
        };

        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

        RecordCurrentSnapshot();
        foreach (var file in dlg.FileNames)
        {
            var res = await _imageService.ImportImageFileAsync(file);
            if (res.Success && res.Value is not null)
            {
                InsertInlineImageAtCaret(new RichImageSegment(res.Value.RelativePath, res.Value.OriginalName));
            }
            else
            {
                MessageBox.Show(Window.GetWindow(this), res.Message, "Erro ao Inserir Imagem", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
    }

    // =========================================================================
    // Formatação XML, Oracle SQL (Consolas + Cores) e Auto-Indent SQL
    // =========================================================================

    private void BtnFormatXml_Click(object sender, RoutedEventArgs e)
    {
        if (IsReadOnly) return;
        RecordCurrentSnapshot();

        if (!EditorBox.Selection.IsEmpty)
        {
            var formatted = XmlSqlSyntaxHighlighter.FormatXml(EditorBox.Selection.Text);
            EditorBox.Selection.Text = formatted;
        }
        else
        {
            var (plain, json) = ExtractDocument();
            var formatted = XmlSqlSyntaxHighlighter.FormatXml(plain);
            LoadDocumentPreservingUndo(formatted, json);
        }

        ApplySyntaxHighlighting(GetPlainTextFast());
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    private void BtnFormatSql_Click(object sender, RoutedEventArgs e)
    {
        if (IsReadOnly) return;
        RecordCurrentSnapshot();

        if (!EditorBox.Selection.IsEmpty)
        {
            var formatted = OracleSqlFormatter.FormatSql(EditorBox.Selection.Text);
            EditorBox.Selection.Text = formatted;
            EditorBox.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, new FontFamily("Consolas"));
        }
        else
        {
            var (plain, json) = ExtractDocument();
            var parsed = RichFormattingCodec.Parse(plain, json, _defaultFontFamily, _defaultFontSize);
            var skipLines = parsed.Images.Select(i => i.Line).ToHashSet();

            var (formatted, blocks) = OracleSqlFormatter.FormatMixedDocument(plain, skipLines);
            if (blocks.Count == 0 && !string.IsNullOrWhiteSpace(plain))
            {
                formatted = OracleSqlFormatter.FormatSql(plain);
                var totalLines = formatted.Split('\n').Length;
                blocks = [(1, totalLines)];
            }

            // Aplica fonte Consolas persistida em formatting_json sobre os blocos SQL formatados
            var newSpans = parsed.Spans.ToList();
            var fmtLines = formatted.Split('\n');
            foreach (var (sLine, eLine) in blocks)
            {
                for (var ln = sLine; ln <= Math.Min(eLine, fmtLines.Length); ln++)
                {
                    if (fmtLines[ln - 1].Length > 0)
                    {
                        newSpans.Add(new RichTextSpan("family:Consolas", ln, 0, ln, fmtLines[ln - 1].Length));
                    }
                }
            }

            var updatedModel = parsed with { PlainText = formatted, Spans = newSpans };
            var updatedJson = RichFormattingCodec.Serialize(updatedModel, _defaultFontFamily, _defaultFontSize);
            LoadDocumentPreservingUndo(formatted, updatedJson);
        }

        ApplySyntaxHighlighting(GetPlainTextFast());
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    private void BtnClearSyntaxColors_Click(object sender, RoutedEventArgs e)
    {
        ClearSyntaxHighlights();
        EditorBox.Focus();
    }

    private bool HandleSqlAutoIndentEnter()
    {
        var para = EditorBox.CaretPosition.Paragraph;
        if (para is null) return false;

        var curText = GetParagraphText(para);
        // 2º Enter em linha contendo apenas espaços limpa indentação e volta à coluna 0
        if (curText.Length > 0 && string.IsNullOrWhiteSpace(curText))
        {
            para.Inlines.Clear();
            return true;
        }

        var paragraphs = GetAllParagraphs();
        var idx = paragraphs.IndexOf(para);
        if (idx < 0) return false;

        var linesUpToCurrent = paragraphs.Take(idx + 1).Select(GetParagraphText).ToList();
        var indent = OracleSqlFormatter.ComputeSqlEnterIndent(linesUpToCurrent);
        if (indent is null) return false;

        RecordCurrentSnapshot();
        var tailRange = new TextRange(EditorBox.CaretPosition, para.ContentEnd);
        var tailText = tailRange.Text;
        tailRange.Text = string.Empty;

        var nextRun = new Run(indent + tailText);
        if (para.Inlines.FirstInline is Run firstRun &&
            firstRun.ReadLocalValue(TextElement.FontFamilyProperty) != DependencyProperty.UnsetValue)
        {
            nextRun.FontFamily = firstRun.FontFamily;
        }

        var nextPara = new Paragraph(nextRun) { Margin = new Thickness(0, 0, 0, 2) };
        ApplyLineSpacingToParagraph(nextPara, GetParagraphLineSpacing(para));
        EditorBox.Document.Blocks.InsertAfter(para, nextPara);
        EditorBox.CaretPosition = GetPointerAtCharOffset(nextPara, indent.Length) ?? nextPara.ContentEnd;

        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void ApplySyntaxHighlighting(string plainText)
    {
        ClearSyntaxHighlights();
        var spans = XmlSqlSyntaxHighlighter.ComputeHighlights(plainText, _isDarkTheme);
        if (spans.Count == 0) return;

        var brushCache = new Dictionary<string, Brush>(StringComparer.OrdinalIgnoreCase);
        var maxPaint = Math.Min(spans.Count, 2500);

        _suppressChangeTracking = true;
        try
        {
            for (var i = 0; i < maxPaint; i++)
            {
                var sp = spans[i];
                var range = GetTextRangeFromPlainOffset(sp.StartOffset, sp.Length);
                if (range is null) continue;

                if (!brushCache.TryGetValue(sp.ColorHex, out var brush))
                {
                    brush = CreateFrozenBrush(sp.ColorHex);
                    brushCache[sp.ColorHex] = brush;
                    _activeSyntaxBrushes.Add(brush);
                }

                range.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
                _activeSyntaxRanges.Add(range);
            }
        }
        finally
        {
            _suppressChangeTracking = false;
        }
    }

    internal void ApplySyntaxHighlightingForTest(string plainText) => ApplySyntaxHighlighting(plainText);
    internal void ClearSyntaxHighlightsForTest() => ClearSyntaxHighlights();
    internal void ApplySpellUnderlinesForTest(IReadOnlyList<SpellingErrorSpan> errors) => ApplySpellUnderlines(errors);
    internal void ClearSpellUnderlinesForTest() => ClearSpellUnderlines();

    private void ClearSyntaxHighlights()
    {
        if (_activeSyntaxRanges.Count == 0 && _activeSyntaxBrushes.Count == 0) return;

        _suppressChangeTracking = true;
        try
        {
            foreach (var r in _activeSyntaxRanges)
            {
                var fg = r.GetPropertyValue(TextElement.ForegroundProperty);
                if (fg is Brush b && _activeSyntaxBrushes.Contains(b))
                {
                    ClearPropertyOnTextRange(r, TextElement.ForegroundProperty);
                }
            }
            _activeSyntaxRanges.Clear();
            _activeSyntaxBrushes.Clear();
        }
        finally
        {
            _suppressChangeTracking = false;
        }
    }

    private void LoadDocumentPreservingUndo(string plainText, string formattingJson)
    {
        var model = RichFormattingCodec.Parse(plainText, formattingJson, _defaultFontFamily, _defaultFontSize);
        _baseFontFamily = model.BaseFontFamily;
        _baseFontSize = model.BaseFontSize;

        var doc = BuildFlowDocumentOffTree(model);
        _suppressChangeTracking = true;
        try
        {
            EditorBox.Document = doc;
            ApplyDocumentBaseForeground(doc);
            EditorBox.CaretPosition = doc.ContentEnd;
        }
        finally
        {
            _suppressChangeTracking = false;
        }
    }

    // =========================================================================
    // Corretor Ortográfico Windows (Assíncrono), Menu Direito e Popup Ctrl+Space
    // =========================================================================

    private void ScheduleSpellCheck(bool initialLoad = false)
    {
        if (_spellService is null || !_spellCheckEnabled || IsReadOnly) return;

        _spellDebounceTimer.Stop();
        _spellDebounceTimer.Interval = TimeSpan.FromMilliseconds(initialLoad ? 350 : 550);
        _spellDebounceTimer.Start();
    }

    private async Task RunSpellCheckAsync()
    {
        if (_spellService is null || !_spellCheckEnabled || IsReadOnly) return;

        _spellCheckCts?.Cancel();
        _spellCheckCts = new CancellationTokenSource();
        var ct = _spellCheckCts.Token;

        var text = GetPlainTextFast();
        if (string.IsNullOrWhiteSpace(text))
        {
            ClearSpellUnderlines();
            _currentSpellingErrors = [];
            SpellStatusChanged?.Invoke(_spellService.IsAvailable
                ? $"🔤 Ortografia: {_spellService.ActiveLanguage} (OK)"
                : "🔤 Ortografia: indisponível");
            return;
        }

        try
        {
            var errors = await _spellService.CheckTextAsync(text, ct);
            if (ct.IsCancellationRequested) return;

            _currentSpellingErrors = errors;
            ApplySpellUnderlines(errors);

            if (!_spellService.IsAvailable)
            {
                SpellStatusChanged?.Invoke("🔤 Ortografia: indisponível");
            }
            else if (errors.Count == 0)
            {
                SpellStatusChanged?.Invoke($"🔤 Ortografia: {_spellService.ActiveLanguage} (OK)");
            }
            else
            {
                SpellStatusChanged?.Invoke($"🔤 Ortografia ({_spellService.ActiveLanguage}): {errors.Count} erro(s)");
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ApplySpellUnderlines(IReadOnlyList<SpellingErrorSpan> errors)
    {
        ClearSpellUnderlines();
        if (errors.Count == 0) return;

        var max = Math.Min(errors.Count, 200);
        _suppressChangeTracking = true;
        try
        {
            for (var i = 0; i < max; i++)
            {
                var err = errors[i];
                var range = GetTextRangeFromPlainOffset(err.StartOffset, err.Length);
                if (range is null) continue;

                // Preserva eventuais sublinhados/riscados do usuário
                var existing = range.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
                var combined = existing is not null ? new TextDecorationCollection(existing) : new TextDecorationCollection();
                foreach (var d in SpellErrorDecoration) combined.Add(d);

                range.ApplyPropertyValue(Inline.TextDecorationsProperty, combined);
                _activeSpellRanges.Add(range);
            }
        }
        finally
        {
            _suppressChangeTracking = false;
        }
    }

    private void ClearSpellUnderlines()
    {
        if (_activeSpellRanges.Count == 0) return;

        _suppressChangeTracking = true;
        try
        {
            foreach (var r in _activeSpellRanges)
            {
                var current = r.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
                var (hasU, hasS) = InspectUserDecorations(current);
                if (!hasU && !hasS)
                {
                    ClearPropertyOnTextRange(r, Inline.TextDecorationsProperty);
                }
                else
                {
                    var cleaned = new TextDecorationCollection();
                    if (hasU) cleaned.Add(TextDecorations.Underline);
                    if (hasS) cleaned.Add(TextDecorations.Strikethrough);
                    r.ApplyPropertyValue(Inline.TextDecorationsProperty, cleaned);
                }
            }
            _activeSpellRanges.Clear();
        }
        finally
        {
            _suppressChangeTracking = false;
        }
    }

    private void EditorBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindImageCardFromSource(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        var clickPtr = EditorBox.GetPositionFromPoint(e.GetPosition(EditorBox), snapToText: true);
        if (clickPtr is null) return;

        // Só reposiciona o cursor se não houver seleção ou se o clique foi fora do trecho selecionado
        var insideSelection = !EditorBox.Selection.IsEmpty &&
                              clickPtr.CompareTo(EditorBox.Selection.Start) >= 0 &&
                              clickPtr.CompareTo(EditorBox.Selection.End) <= 0;
        if (!insideSelection)
        {
            EditorBox.CaretPosition = clickPtr;
        }
    }

    private void EditorBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // Preserva o menu de contexto dedicado de imagens inline
        if (FindImageCardFromSource(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        var menu = EditorBox.ContextMenu ?? new ContextMenu();
        EditorBox.ContextMenu = menu;
        PopulateEditorContextMenu(menu);
    }

    internal ContextMenu BuildContextMenuForTest()
    {
        var menu = EditorBox.ContextMenu ?? new ContextMenu();
        EditorBox.ContextMenu = menu;
        PopulateEditorContextMenu(menu);
        return menu;
    }

    private void PopulateEditorContextMenu(ContextMenu menu)
    {
        menu.Items.Clear();

        var caretOffset = GetCaretPlainOffset();
        var hasSelection = !EditorBox.Selection.IsEmpty;

        // 1. Bloco de Correção Ortográfica (carregamento reativo das sugestões sem atrasar a abertura do menu)
        var hitError = !IsReadOnly
            ? _currentSpellingErrors.FirstOrDefault(err =>
                caretOffset >= err.StartOffset && caretOffset <= err.StartOffset + err.Length)
            : null;

        if (hitError is not null && _spellService is not null)
        {
            var loadingItem = new MenuItem { Header = "⏳ Buscando sugestões...", IsEnabled = false };
            menu.Items.Add(loadingItem);

            var sepAfterSuggestions = new Separator();
            menu.Items.Add(sepAfterSuggestions);

            var miAddDict = new MenuItem { Header = $"➕ Adicionar '{hitError.Word}' ao Dicionário" };
            miAddDict.Click += async (_, _) =>
            {
                await _spellService.AddToDictionaryAsync(hitError.Word);
                ScheduleSpellCheck();
            };
            menu.Items.Add(miAddDict);

            var miIgnore = new MenuItem { Header = $"👁️ Ignorar '{hitError.Word}' nesta sessão" };
            miIgnore.Click += (_, _) =>
            {
                _spellService.IgnoreWordInSession(hitError.Word);
                ScheduleSpellCheck();
            };
            menu.Items.Add(miIgnore);

            menu.Items.Add(new Separator());

            _ = PopulateSpellingSuggestionsAsync(menu, loadingItem, hitError);
        }

        // 2. Comandos principais de edição (ou modo leitura)
        if (!IsReadOnly)
        {
            var miUndo = new MenuItem
            {
                Header = "↩️ Desfazer (Ctrl+Z)",
                IsEnabled = _history.CanUndo
            };
            miUndo.Click += (_, _) => PerformUndo();
            menu.Items.Add(miUndo);

            var miRedo = new MenuItem
            {
                Header = "↪️ Refazer (Ctrl+Y)",
                IsEnabled = _history.CanRedo
            };
            miRedo.Click += (_, _) => PerformRedo();
            menu.Items.Add(miRedo);

            menu.Items.Add(new Separator());

            var miCut = new MenuItem
            {
                Header = "✂️ Recortar (Ctrl+X)",
                IsEnabled = hasSelection
            };
            miCut.Click += (_, _) => PerformCutSelection();
            menu.Items.Add(miCut);

            var miCopy = new MenuItem
            {
                Header = "📋 Copiar (Ctrl+C)",
                IsEnabled = hasSelection
            };
            miCopy.Click += (_, _) => CopySelectionOrAllToClipboard();
            menu.Items.Add(miCopy);

            var miPaste = new MenuItem { Header = "📄 Colar (Ctrl+V)" };
            miPaste.Click += (_, _) => EditorBox.Paste();
            menu.Items.Add(miPaste);

            var miInsertImg = new MenuItem
            {
                Header = "🖼️ Inserir Imagem...",
                IsEnabled = _imageService is not null
            };
            miInsertImg.Click += BtnInsertImage_Click;
            menu.Items.Add(miInsertImg);

            menu.Items.Add(new Separator());

            var miUpper = new MenuItem
            {
                Header = "🔠 Converter Seleção para MAIÚSCULO",
                IsEnabled = hasSelection
            };
            miUpper.Click += (_, _) => ConvertSelectionCase(uppercase: true);
            menu.Items.Add(miUpper);

            var miLower = new MenuItem
            {
                Header = "🔡 Converter Seleção para minúsculo",
                IsEnabled = hasSelection
            };
            miLower.Click += (_, _) => ConvertSelectionCase(uppercase: false);
            menu.Items.Add(miLower);

            menu.Items.Add(new Separator());

            var miXml = new MenuItem { Header = "</> Formatar / Colorir como XML" };
            miXml.Click += BtnFormatXml_Click;
            menu.Items.Add(miXml);

            var miSql = new MenuItem { Header = "🗄️ Formatar e Identar SQL" };
            miSql.Click += BtnFormatSql_Click;
            menu.Items.Add(miSql);

            var miClearSyntax = new MenuItem { Header = "🎨 Limpar Cores de Sintaxe" };
            miClearSyntax.Click += BtnClearSyntaxColors_Click;
            menu.Items.Add(miClearSyntax);

            menu.Items.Add(new Separator());
        }
        else
        {
            var miCopy = new MenuItem
            {
                Header = "📋 Copiar Seleção (Ctrl+C)",
                IsEnabled = hasSelection
            };
            miCopy.Click += (_, _) => CopySelectionToRichClipboard();
            menu.Items.Add(miCopy);

            var miCopyAll = new MenuItem { Header = "📄 Copiar Tudo" };
            miCopyAll.Click += (_, _) =>
            {
                EditorBox.Selection.Select(EditorBox.Document.ContentStart, EditorBox.Document.ContentStart);
                CopySelectionOrAllToClipboard();
            };
            menu.Items.Add(miCopyAll);

            menu.Items.Add(new Separator());
        }

        var miFind = new MenuItem { Header = "🔍 Localizar na Nota (Ctrl+F)" };
        miFind.Click += (_, _) => OpenFindBar();
        menu.Items.Add(miFind);

        var miSelectAll = new MenuItem { Header = "☑️ Selecionar Tudo (Ctrl+A)" };
        miSelectAll.Click += (_, _) =>
        {
            EditorBox.Focus();
            EditorBox.SelectAll();
        };
        menu.Items.Add(miSelectAll);

        if (!IsReadOnly && _spellService is { IsAvailable: true })
        {
            menu.Items.Add(new Separator());
            var miToggleSpell = new MenuItem
            {
                Header = _spellCheckEnabled
                    ? "🔲 Desativar Corretor Ortográfico"
                    : "☑️ Ativar Corretor Ortográfico"
            };
            miToggleSpell.Click += (_, _) => SpellCheckEnabled = !SpellCheckEnabled;
            menu.Items.Add(miToggleSpell);
        }
    }

    private async Task PopulateSpellingSuggestionsAsync(ContextMenu menu, MenuItem placeholder, SpellingErrorSpan hitError)
    {
        if (_spellService is null) return;

        try
        {
            var suggestions = await _spellService.GetSuggestionsAsync(hitError.Word, limit: 5);
            await Dispatcher.InvokeAsync(() =>
            {
                var idx = menu.Items.IndexOf(placeholder);
                if (idx < 0) return;
                menu.Items.RemoveAt(idx);

                if (suggestions.Count > 0)
                {
                    foreach (var sug in suggestions)
                    {
                        var mi = new MenuItem { Header = $"✓ {sug}", FontWeight = FontWeights.Bold };
                        mi.Click += (_, _) => ReplacePlainSpan(hitError.StartOffset, hitError.Length, sug);
                        menu.Items.Insert(idx++, mi);
                    }
                }
                else
                {
                    menu.Items.Insert(idx, new MenuItem { Header = "(Sem sugestões ortográficas)", IsEnabled = false });
                }
            });
        }
        catch
        {
            // Mantém o menu estável mesmo em caso de cancelamento ou erro no corretor
        }
    }

    private void PerformCutSelection()
    {
        if (IsReadOnly || EditorBox.Selection.IsEmpty) return;
        RecordCurrentSnapshot();
        CopySelectionToRichClipboard();
        EditorBox.Selection.Text = string.Empty;
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
    }

    private async Task OpenAssistPopupAsync()
    {
        if (IsReadOnly) return;

        var text = GetPlainTextFast();
        var caretOffset = GetCaretPlainOffset();
        var (_, _, currentWord) = DocumentAssistEngine.ExtractWordAtCaret(text, caretOffset);

        IReadOnlyList<string> spellSugs = [];
        IReadOnlyCollection<string> customWords = [];
        if (_spellService is not null)
        {
            customWords = _spellService.GetCachedCustomWords();
            if (!string.IsNullOrWhiteSpace(currentWord))
            {
                spellSugs = await _spellService.GetSuggestionsAsync(currentWord, limit: 6);
            }
        }

        var suggestions = DocumentAssistEngine.BuildSuggestions(text, caretOffset, spellSugs, customWords);
        if (suggestions.Count == 0)
        {
            AssistPopup.IsOpen = false;
            return;
        }

        LstAssistSuggestions.ItemsSource = suggestions;
        LstAssistSuggestions.SelectedIndex = 0;

        var rect = EditorBox.CaretPosition.GetCharacterRect(LogicalDirection.Forward);
        AssistPopup.HorizontalOffset = Math.Max(10, rect.Left);
        AssistPopup.VerticalOffset = Math.Max(10, rect.Bottom + 6);
        AssistPopup.IsOpen = true;
        LstAssistSuggestions.Focus();
    }

    private void LstAssistSuggestions_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Tab)
        {
            ApplySelectedAssistSuggestion();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            AssistPopup.IsOpen = false;
            EditorBox.Focus();
            e.Handled = true;
        }
    }

    private void LstAssistSuggestions_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ApplySelectedAssistSuggestion();

    private void ApplySelectedAssistSuggestion()
    {
        if (LstAssistSuggestions.SelectedItem is AssistSuggestion sug)
        {
            AssistPopup.IsOpen = false;
            ReplacePlainSpan(sug.ReplaceStartOffset, sug.ReplaceLength, sug.ReplacementText);
            EditorBox.Focus();
        }
    }

    private void ReplacePlainSpan(int startOffset, int length, string replacement)
    {
        if (IsReadOnly) return;
        var range = GetTextRangeFromPlainOffset(startOffset, length);
        if (range is null) return;

        RecordCurrentSnapshot();
        range.Text = replacement;
        EditorBox.CaretPosition = range.End;
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        ScheduleSpellCheck();
    }

    private int GetCaretPlainOffset()
    {
        var caretPara = EditorBox.CaretPosition.Paragraph;
        if (caretPara is null) return 0;

        var offset = 0;
        foreach (var para in EditorBox.Document.Blocks.OfType<Paragraph>())
        {
            if (ReferenceEquals(para, caretPara))
            {
                return offset + new TextRange(para.ContentStart, EditorBox.CaretPosition).Text.Length;
            }
            offset += GetParagraphText(para).Length + 1;
        }
        return offset;
    }

    // =========================================================================
    // Comandos da Barra de Formatação
    // =========================================================================

    private void BtnUndo_Click(object sender, RoutedEventArgs e) => PerformUndo();
    private void BtnRedo_Click(object sender, RoutedEventArgs e) => PerformRedo();
    private void BtnCut_Click(object sender, RoutedEventArgs e) => PerformCutSelection();
    private void BtnBold_Click(object sender, RoutedEventArgs e) => ToggleBold();
    private void BtnItalic_Click(object sender, RoutedEventArgs e) => ToggleItalic();
    private void BtnUnderline_Click(object sender, RoutedEventArgs e) => ToggleUnderline();
    private void BtnStrike_Click(object sender, RoutedEventArgs e) => ToggleStrikethrough();
    private void BtnNumberedList_Click(object sender, RoutedEventArgs e) => ToggleListOnSelection(ListKind.Numbered);
    private void BtnBulletList_Click(object sender, RoutedEventArgs e) => ToggleListOnSelection(ListKind.Bullet);
    private void BtnIndentList_Click(object sender, RoutedEventArgs e) => ChangeListIndentOnSelection(+1);
    private void BtnOutdentList_Click(object sender, RoutedEventArgs e) => ChangeListIndentOnSelection(-1);
    private void BtnUpper_Click(object sender, RoutedEventArgs e) => ConvertSelectionCase(uppercase: true);
    private void BtnLower_Click(object sender, RoutedEventArgs e) => ConvertSelectionCase(uppercase: false);
    private void BtnInsertDateTime_Click(object sender, RoutedEventArgs e) => InsertCurrentDateTime();
    private void BtnToggleFind_Click(object sender, RoutedEventArgs e)
    {
        if (FindBarBorder.Visibility == Visibility.Visible) CloseFindBar();
        else OpenFindBar();
    }

    private void CboFontFamily_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingToolbar || IsReadOnly || CboFontFamily.SelectedItem is not string fontName) return;

        RecordCurrentSnapshot();
        var ff = new FontFamily(fontName);
        if (EditorBox.Selection.IsEmpty)
        {
            _baseFontFamily = fontName;
            EditorBox.Document.FontFamily = ff;
            RefreshAllParagraphLineHeights();
        }
        else
        {
            EditorBox.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, ff);
            RefreshSelectedParagraphLineHeights();
        }

        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    private void CboFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingToolbar || IsReadOnly || CboFontSize.SelectedItem is not int fontSize) return;

        RecordCurrentSnapshot();
        if (EditorBox.Selection.IsEmpty)
        {
            _baseFontSize = fontSize;
            EditorBox.Document.FontSize = fontSize;
            RefreshAllParagraphLineHeights();
        }
        else
        {
            EditorBox.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, (double)fontSize);
            RefreshSelectedParagraphLineHeights();
        }

        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    // =========================================================================
    // Espaçamento entre linhas (Simples, 1,15, 1,5, Duplo, 2,5, Triplo e Personalizado)
    // =========================================================================

    private void LineSpacingPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            BtnLineSpacing.IsChecked = false;
            EditorBox.Focus();
            e.Handled = true;
        }
    }

    private void BtnLineSpacingOption_Click(object sender, RoutedEventArgs e)
    {
        BtnLineSpacing.IsChecked = false;
        if (IsReadOnly) return;

        if (sender is Button { CommandParameter: string raw } &&
            double.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var spacing))
        {
            ApplyLineSpacing(spacing);
        }
    }

    private void BtnLineSpacingCustom_Click(object sender, RoutedEventArgs e)
    {
        BtnLineSpacing.IsChecked = false;
        if (IsReadOnly) return;

        var current = GetCurrentLineSpacing() ?? RichLineSpacingDefaults.DefaultSpacing;
        double? chosen;

        if (CustomLineSpacingHandlerOverride is not null)
        {
            chosen = CustomLineSpacingHandlerOverride(current);
        }
        else
        {
            var dlg = new LineSpacingDialog(current)
            {
                Owner = Window.GetWindow(this)
            };
            chosen = dlg.ShowDialog() == true ? dlg.SelectedSpacing : null;
        }

        if (chosen.HasValue)
        {
            ApplyLineSpacing(chosen.Value);
        }
        else
        {
            EditorBox.Focus();
        }
    }

    public void ApplyLineSpacing(double spacing)
    {
        if (IsReadOnly) return;

        var normalized = RichLineSpacingDefaults.Normalize(spacing);
        RecordCurrentSnapshot();

        var paragraphs = GetAllParagraphs();
        if (paragraphs.Count == 0)
        {
            paragraphs.Add(EnsureCurrentParagraph());
        }

        var (s, e) = GetEffectiveLineSpacingParagraphRange(paragraphs);

        _suppressChangeTracking = true;
        try
        {
            for (var i = s; i <= e; i++)
            {
                ApplyLineSpacingToParagraph(paragraphs[i], normalized);
            }
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        SyncLineSpacingToolbarState();
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    /// <summary>
    /// Retorna o fator de espaçamento entre linhas comum aos parágrafos selecionados,
    /// ou <c>null</c> quando a seleção abrange parágrafos com espaçamentos diferentes.
    /// </summary>
    public double? GetCurrentLineSpacing()
    {
        var paragraphs = GetAllParagraphs();
        if (paragraphs.Count == 0) return RichLineSpacingDefaults.DefaultSpacing;

        var (s, e) = GetEffectiveLineSpacingParagraphRange(paragraphs);
        var first = GetParagraphLineSpacing(paragraphs[s]);
        for (var i = s + 1; i <= e; i++)
        {
            if (!RichLineSpacingDefaults.AreEqual(first, GetParagraphLineSpacing(paragraphs[i])))
            {
                return null;
            }
        }
        return first;
    }

    private (int StartIdx, int EndIdx) GetEffectiveLineSpacingParagraphRange(List<Paragraph> paragraphs)
    {
        var (s, e) = GetSelectedParagraphRange(paragraphs);

        if (!EditorBox.Selection.IsEmpty && e > s)
        {
            var selectsEntireDoc = EditorBox.Selection.End.CompareTo(EditorBox.Document.ContentEnd) == 0;
            if (!selectsEntireDoc)
            {
                var endPara = paragraphs[e];
                if (new TextRange(endPara.ContentStart, EditorBox.Selection.End).IsEmpty)
                {
                    e--;
                }
            }
        }

        return (s, e);
    }

    private void ApplyLineSpacingToParagraph(Paragraph para, double spacing)
    {
        var norm = RichLineSpacingDefaults.Normalize(spacing);
        SetParagraphLineSpacing(para, norm);
        RefreshParagraphLineHeight(para);
    }

    private void RefreshParagraphLineHeight(Paragraph para)
    {
        var spacing = GetParagraphLineSpacing(para);
        if (RichLineSpacingDefaults.IsDefault(spacing))
        {
            para.ClearValue(Block.LineHeightProperty);
            para.ClearValue(Block.LineStackingStrategyProperty);
            return;
        }

        var (effFamily, effSize) = ResolveEffectiveParagraphTypography(para);
        var naturalLineHeight = Math.Max(effSize * 1.15, effSize * effFamily.LineSpacing);
        para.LineHeight = Math.Round(naturalLineHeight * spacing, 2);

        var hasInlineUi = ParagraphContainsInlineUi(para);
        para.LineStackingStrategy = spacing < RichLineSpacingDefaults.DefaultSpacing && !hasInlineUi
            ? LineStackingStrategy.BlockLineHeight
            : LineStackingStrategy.MaxHeight;
    }

    private void RefreshAllParagraphLineHeights()
    {
        foreach (var para in GetAllParagraphs())
        {
            if (!RichLineSpacingDefaults.IsDefault(GetParagraphLineSpacing(para)))
            {
                RefreshParagraphLineHeight(para);
            }
        }
    }

    private void RefreshSelectedParagraphLineHeights()
    {
        var paragraphs = GetAllParagraphs();
        if (paragraphs.Count == 0) return;

        var (s, e) = GetEffectiveLineSpacingParagraphRange(paragraphs);
        for (var i = s; i <= e; i++)
        {
            if (!RichLineSpacingDefaults.IsDefault(GetParagraphLineSpacing(paragraphs[i])))
            {
                RefreshParagraphLineHeight(paragraphs[i]);
            }
        }
    }

    private (FontFamily Family, double Size) ResolveEffectiveParagraphTypography(Paragraph para)
    {
        var maxSize = (double)_baseFontSize;
        var effectiveFamily = new FontFamily(_baseFontFamily);

        void InspectInlines(InlineCollection inlines)
        {
            foreach (var inline in inlines)
            {
                if (inline is Run run && !string.IsNullOrEmpty(run.Text))
                {
                    var runSize = run.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue
                        ? run.FontSize
                        : maxSize;
                    if (runSize >= maxSize)
                    {
                        maxSize = runSize;
                        if (run.ReadLocalValue(TextElement.FontFamilyProperty) != DependencyProperty.UnsetValue &&
                            run.FontFamily is not null)
                        {
                            effectiveFamily = run.FontFamily;
                        }
                    }
                }
                else if (inline is Span span)
                {
                    InspectInlines(span.Inlines);
                }
            }
        }

        InspectInlines(para.Inlines);
        return (effectiveFamily, Math.Clamp(maxSize, 8, 96));
    }

    private static bool ParagraphContainsInlineUi(Paragraph para)
    {
        static bool Scan(InlineCollection inlines)
        {
            foreach (var inline in inlines)
            {
                if (inline is InlineUIContainer) return true;
                if (inline is Span span && Scan(span.Inlines)) return true;
            }
            return false;
        }
        return Scan(para.Inlines);
    }

    private void SyncLineSpacingToolbarState()
    {
        var current = GetCurrentLineSpacing();

        if (current.HasValue)
        {
            var formatted = LineSpacingDialog.FormatSpacingBr(current.Value);
            TxtLineSpacingValue.Text = formatted;
            BtnLineSpacing.ToolTip = $"Espaçamento entre linhas ({formatted})";
        }
        else
        {
            TxtLineSpacingValue.Text = "—";
            BtnLineSpacing.ToolTip = "Espaçamento entre linhas (misto na seleção)";
        }

        var presetButtons = new (Button Button, double Value)[]
        {
            (BtnSpacing10, 1.0),
            (BtnSpacing115, 1.15),
            (BtnSpacing15, 1.5),
            (BtnSpacing20, 2.0),
            (BtnSpacing25, 2.5),
            (BtnSpacing30, 3.0)
        };

        var matchedPreset = false;
        foreach (var (btn, val) in presetButtons)
        {
            var isMatch = current.HasValue && RichLineSpacingDefaults.AreEqual(current.Value, val);
            btn.Tag = isMatch ? "Active" : null;
            if (isMatch) matchedPreset = true;
        }

        if (current.HasValue && !matchedPreset)
        {
            BtnSpacingCustom.Content = $"Personalizado ({LineSpacingDialog.FormatSpacingBr(current.Value)})...";
            BtnSpacingCustom.Tag = "Active";
        }
        else
        {
            BtnSpacingCustom.Content = "Personalizado...";
            BtnSpacingCustom.Tag = null;
        }
    }

    private void ToggleBold()
    {
        RecordCurrentSnapshot();
        var current = EditorBox.Selection.GetPropertyValue(TextElement.FontWeightProperty);
        var isBold = current != DependencyProperty.UnsetValue && current is FontWeight fw && fw >= FontWeights.Bold;
        EditorBox.Selection.ApplyPropertyValue(TextElement.FontWeightProperty, isBold ? FontWeights.Normal : FontWeights.Bold);
        RecordCurrentSnapshot();
        SyncToolbarToSelection();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    private void TextColorPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            BtnTextColor.IsChecked = false;
            EditorBox.Focus();
            e.Handled = true;
        }
    }

    private void BtnTextColorPreset_Click(object sender, RoutedEventArgs e)
    {
        BtnTextColor.IsChecked = false;
        if (sender is Button { CommandParameter: string hex })
        {
            ApplyTextColor(hex);
        }
    }

    private void BtnTextColorAuto_Click(object sender, RoutedEventArgs e)
    {
        BtnTextColor.IsChecked = false;
        ApplyTextColor(null);
    }

    private void BtnTextColorCustom_Click(object sender, RoutedEventArgs e)
    {
        BtnTextColor.IsChecked = false;
        if (IsReadOnly) return;

        string? chosen;
        if (CustomTextColorHandlerOverride is not null)
        {
            chosen = CustomTextColorHandlerOverride(_lastSelectedTextColorHex);
        }
        else
        {
            var dlg = new ColorPickerDialog(_lastSelectedTextColorHex, "Cor do Texto")
            {
                Owner = Window.GetWindow(this)
            };
            chosen = dlg.ShowDialog() == true ? dlg.SelectedHex : null;
        }

        if (!string.IsNullOrWhiteSpace(chosen))
        {
            ApplyTextColor(chosen);
        }
        else
        {
            EditorBox.Focus();
        }
    }

    public void ApplyTextColor(string? hexColor)
    {
        if (IsReadOnly) return;

        var normHex = RichFormattingCodec.NormalizeHexColor(hexColor);
        RecordCurrentSnapshot();

        if (normHex is null)
        {
            if (EditorBox.Selection.IsEmpty)
            {
                ResetCaretForegroundToThemeDefault();
            }
            else
            {
                ClearPropertyOnTextRange(EditorBox.Selection, TextElement.ForegroundProperty);
            }

            if (System.Windows.Application.Current?.TryFindResource("TextPrimaryBrush") is Brush themeBrush)
            {
                TextColorIndicatorBar.Background = themeBrush;
            }
            else if (_defaultTextColorHex is not null)
            {
                TextColorIndicatorBar.Background = CreateFrozenBrush(_defaultTextColorHex);
            }
        }
        else
        {
            _lastSelectedTextColorHex = normHex;
            var brush = CreateFrozenBrush(normHex);
            EditorBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
            TextColorIndicatorBar.Background = brush;
        }

        RecordCurrentSnapshot();
        SyncToolbarToSelection();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    private void ResetCaretForegroundToThemeDefault()
    {
        var caret = EditorBox.CaretPosition;
        if (caret.Parent is not Run run) return;
        if (run.ReadLocalValue(TextElement.ForegroundProperty) == DependencyProperty.UnsetValue) return;

        if (caret.CompareTo(run.ContentEnd) >= 0 && run.Parent is Paragraph para)
        {
            var freshRun = new Run();
            para.Inlines.InsertAfter(run, freshRun);
            EditorBox.CaretPosition = freshRun.ContentStart;
        }
        else if (string.IsNullOrEmpty(run.Text))
        {
            run.ClearValue(TextElement.ForegroundProperty);
        }
    }

    private static void ApplyParagraphIndent(Paragraph para, int level)
    {
        var norm = RichIndentDefaults.Normalize(level);
        SetParagraphIndentLevel(para, norm);
        para.Margin = new Thickness(norm * RichIndentDefaults.PixelsPerLevel, 0, 0, 2);
        para.TextIndent = 0;
    }

    public void ChangeIndentOnSelection(int delta) => ChangeListIndentOnSelection(delta);

    private void ToggleItalic()
    {
        RecordCurrentSnapshot();
        var current = EditorBox.Selection.GetPropertyValue(TextElement.FontStyleProperty);
        var isItalic = current != DependencyProperty.UnsetValue && current is FontStyle fs && fs == FontStyles.Italic;
        EditorBox.Selection.ApplyPropertyValue(TextElement.FontStyleProperty, isItalic ? FontStyles.Normal : FontStyles.Italic);
        RecordCurrentSnapshot();
        SyncToolbarToSelection();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    private void ToggleUnderline() => ToggleDecoration(TextDecorationLocation.Underline);
    private void ToggleStrikethrough() => ToggleDecoration(TextDecorationLocation.Strikethrough);

    private void ToggleDecoration(TextDecorationLocation location)
    {
        RecordCurrentSnapshot();
        var current = EditorBox.Selection.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
        var (hasU, hasS) = InspectUserDecorations(current);

        if (location == TextDecorationLocation.Underline) hasU = !hasU;
        else hasS = !hasS;

        var next = new TextDecorationCollection();
        if (hasU) next.Add(TextDecorations.Underline);
        if (hasS) next.Add(TextDecorations.Strikethrough);

        EditorBox.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, next);
        RecordCurrentSnapshot();
        SyncToolbarToSelection();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    private void ConvertSelectionCase(bool uppercase)
    {
        if (IsReadOnly) return;
        RecordCurrentSnapshot();

        var selStart = EditorBox.Selection.IsEmpty ? EditorBox.Document.ContentStart : EditorBox.Selection.Start;
        var selEnd = EditorBox.Selection.IsEmpty ? EditorBox.Document.ContentEnd : EditorBox.Selection.End;

        var targetRange = new TextRange(selStart, selEnd);
        if (string.IsNullOrEmpty(targetRange.Text)) return;

        var runs = CollectRunsInRange(selStart, selEnd);
        _suppressChangeTracking = true;
        try
        {
            foreach (var (run, startOffset, length) in runs)
            {
                var before = run.Text[..startOffset];
                var middle = run.Text.Substring(startOffset, length);
                var after = run.Text[(startOffset + length)..];
                run.Text = before + (uppercase ? middle.ToUpper() : middle.ToLower()) + after;
            }
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    private static List<(Run Run, int Start, int Length)> CollectRunsInRange(TextPointer start, TextPointer end)
    {
        var list = new List<(Run, int, int)>();
        var navigator = start;
        while (navigator is not null && navigator.CompareTo(end) < 0)
        {
            if (navigator.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text &&
                navigator.Parent is Run run)
            {
                var runText = run.Text;
                var runStart = run.ContentStart;
                var segStart = Math.Max(0, runStart.GetOffsetToPosition(navigator));
                var segEndPtr = end.CompareTo(run.ContentEnd) < 0 ? end : run.ContentEnd;
                var segEnd = Math.Clamp(runStart.GetOffsetToPosition(segEndPtr), segStart, runText.Length);

                if (segEnd > segStart)
                {
                    list.Add((run, segStart, segEnd - segStart));
                }

                navigator = run.ContentEnd.GetNextContextPosition(LogicalDirection.Forward);
                continue;
            }

            navigator = navigator.GetNextContextPosition(LogicalDirection.Forward);
        }

        return list;
    }

    private void InsertCurrentDateTime()
    {
        if (IsReadOnly) return;
        RecordCurrentSnapshot();

        var stamp = DateTime.Now.ToString("dd/MM/yyyy HH:mm");
        EditorBox.Selection.Text = stamp;
        EditorBox.CaretPosition = EditorBox.Selection.End;

        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    // =========================================================================
    // Listas Multiníveis no FlowDocument
    // =========================================================================

    private List<Paragraph> GetAllParagraphs() => EditorBox.Document.Blocks.OfType<Paragraph>().ToList();

    private (int StartIdx, int EndIdx) GetSelectedParagraphRange(List<Paragraph> paragraphs)
    {
        var startPara = EditorBox.Selection.Start.Paragraph;
        var endPara = EditorBox.Selection.End.Paragraph;
        var s = startPara is not null ? paragraphs.IndexOf(startPara) : -1;
        var e = endPara is not null ? paragraphs.IndexOf(endPara) : s;
        if (s < 0) s = Math.Max(0, paragraphs.Count - 1);
        if (e < s) e = s;
        return (s, e);
    }

    private static string GetParagraphText(Paragraph para)
    {
        var sb = new StringBuilder();
        AppendInlinePlainText(para.Inlines, sb);
        return sb.ToString();
    }

    private static void ReplaceParagraphPrefix(Paragraph para, int oldPrefixLen, string newPrefix)
    {
        var remaining = oldPrefixLen;
        while (remaining > 0 && para.Inlines.FirstInline is not null)
        {
            if (para.Inlines.FirstInline is Run run)
            {
                if (run.Text.Length <= remaining)
                {
                    remaining -= run.Text.Length;
                    para.Inlines.Remove(run);
                }
                else
                {
                    run.Text = run.Text[remaining..];
                    remaining = 0;
                }
            }
            else
            {
                break;
            }
        }

        if (!string.IsNullOrEmpty(newPrefix))
        {
            if (para.Inlines.FirstInline is Run firstRun)
            {
                firstRun.Text = newPrefix + firstRun.Text;
            }
            else
            {
                para.Inlines.Add(new Run(newPrefix));
            }
        }
    }

    private void RenumberAllListsAndMargins()
    {
        var paragraphs = GetAllParagraphs();
        var texts = paragraphs.Select(GetParagraphText).ToList();
        var changes = MultilevelListEngine.ComputeRenumberedPrefixes(texts);

        _suppressChangeTracking = true;
        try
        {
            for (var i = 0; i < paragraphs.Count; i++)
            {
                if (changes[i] is { } ch)
                {
                    ReplaceParagraphPrefix(paragraphs[i], ch.OldPrefixLength, ch.NewPrefix);
                    texts[i] = ch.NewPrefix + texts[i][ch.OldPrefixLength..];
                }

                var info = MultilevelListEngine.ParseLine(texts[i]);
                if (info.Kind != ListKind.None)
                {
                    var (marginLeft, textIndent) = MultilevelListEngine.GetVisualMargins(info);
                    paragraphs[i].Margin = new Thickness(marginLeft, 0, 0, 2);
                    paragraphs[i].TextIndent = textIndent;
                }
                else
                {
                    ApplyParagraphIndent(paragraphs[i], GetParagraphIndentLevel(paragraphs[i]));
                }
            }
        }
        finally
        {
            _suppressChangeTracking = false;
        }
    }

    private void ToggleListOnSelection(ListKind targetKind)
    {
        if (IsReadOnly) return;
        RecordCurrentSnapshot();

        var paragraphs = GetAllParagraphs();
        if (paragraphs.Count == 0) return;

        var (s, e) = GetSelectedParagraphRange(paragraphs);
        var allSameKind = true;
        for (var i = s; i <= e; i++)
        {
            if (MultilevelListEngine.ParseLine(GetParagraphText(paragraphs[i])).Kind != targetKind)
            {
                allSameKind = false;
                break;
            }
        }

        _suppressChangeTracking = true;
        try
        {
            for (var i = s; i <= e; i++)
            {
                var info = MultilevelListEngine.ParseLine(GetParagraphText(paragraphs[i]));
                if (allSameKind)
                {
                    ReplaceParagraphPrefix(paragraphs[i], info.PrefixLength, string.Empty);
                }
                else
                {
                    var prefix = targetKind == ListKind.Numbered ? "1. " : MultilevelListEngine.BuildBulletPrefix(0);
                    ReplaceParagraphPrefix(paragraphs[i], info.PrefixLength, prefix);
                }
            }
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        RenumberAllListsAndMargins();
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    internal bool HandleTabKey(bool isShift)
    {
        if (IsReadOnly) return false;

        // 1. Prioridade absoluta: preserva integralmente o comportamento das listas multiníveis
        if (HandleListTabKey(isShift))
        {
            return true;
        }

        // 2. Parágrafos comuns (não-lista): persiste o espaçamento/recuo em vez de deixar o RichTextBox
        //    aplicar IncreaseIndentation transitório que desaparece ao reabrir a nota.
        return HandleNonListTabKey(isShift);
    }

    private bool HandleNonListTabKey(bool isShift)
    {
        var paragraphs = GetAllParagraphs();
        if (paragraphs.Count == 0) return false;

        var (s, e) = GetSelectedParagraphRange(paragraphs);

        // Seleção abrangendo múltiplos parágrafos -> recuo persistido em formatting_json.indents
        if (e > s)
        {
            ChangeListIndentOnSelection(isShift ? -1 : +1);
            return true;
        }

        var para = paragraphs[s];
        if (!isShift)
        {
            RecordCurrentSnapshot();
            EditorBox.Selection.Text = "\t";
            EditorBox.CaretPosition = EditorBox.Selection.End;
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
            return true;
        }

        // Shift+Tab em parágrafo comum: reduz recuo de parágrafo ou remove tabulação/espaços iniciais
        if (GetParagraphIndentLevel(para) > RichIndentDefaults.DefaultLevel)
        {
            ChangeListIndentOnSelection(-1);
            return true;
        }

        var paraText = GetParagraphText(para);
        var caretCol = new TextRange(para.ContentStart, EditorBox.Selection.Start).Text.Length;

        if (caretCol > 0 && caretCol <= paraText.Length && paraText[caretCol - 1] == '\t')
        {
            var tabStart = GetPointerAtCharOffset(para, caretCol - 1);
            var tabEnd = GetPointerAtCharOffset(para, caretCol);
            if (tabStart is not null && tabEnd is not null)
            {
                RecordCurrentSnapshot();
                new TextRange(tabStart, tabEnd).Text = string.Empty;
                EditorBox.CaretPosition = tabStart;
                RecordCurrentSnapshot();
                ContentModified?.Invoke(this, EventArgs.Empty);
                return true;
            }
        }

        if (paraText.StartsWith('\t'))
        {
            RecordCurrentSnapshot();
            ReplaceParagraphPrefix(para, 1, string.Empty);
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
            return true;
        }

        var leadingSpaces = 0;
        while (leadingSpaces < 4 && leadingSpaces < paraText.Length && paraText[leadingSpaces] == ' ')
        {
            leadingSpaces++;
        }

        if (leadingSpaces > 0)
        {
            RecordCurrentSnapshot();
            ReplaceParagraphPrefix(para, leadingSpaces, string.Empty);
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    private bool HandleListTabKey(bool isShift)
    {
        var paragraphs = GetAllParagraphs();
        if (paragraphs.Count == 0) return false;

        var (s, e) = GetSelectedParagraphRange(paragraphs);
        var anyList = false;
        for (var i = s; i <= e; i++)
        {
            if (MultilevelListEngine.ParseLine(GetParagraphText(paragraphs[i])).Kind != ListKind.None)
            {
                anyList = true;
                break;
            }
        }

        if (!anyList) return false;

        ChangeListIndentOnSelection(isShift ? -1 : +1);
        return true;
    }

    private void ChangeListIndentOnSelection(int delta)
    {
        if (IsReadOnly) return;
        RecordCurrentSnapshot();

        var paragraphs = GetAllParagraphs();
        if (paragraphs.Count == 0) return;

        var (s, e) = GetSelectedParagraphRange(paragraphs);
        var allTexts = paragraphs.Select(GetParagraphText).ToList();

        _suppressChangeTracking = true;
        try
        {
            for (var i = s; i <= e; i++)
            {
                var info = MultilevelListEngine.ParseLine(allTexts[i]);
                if (info.Kind == ListKind.None)
                {
                    var nextIndent = RichIndentDefaults.Normalize(GetParagraphIndentLevel(paragraphs[i]) + delta);
                    ApplyParagraphIndent(paragraphs[i], nextIndent);
                    continue;
                }

                var targetLevel = Math.Clamp(info.Level + delta, 0, MultilevelListEngine.MaxListLevel);
                if (info.Kind == ListKind.Numbered && delta > 0)
                {
                    var maxAllowed = MultilevelListEngine.ComputeMaxAllowedNumberedLevel(allTexts, i);
                    targetLevel = Math.Min(targetLevel, maxAllowed);
                }

                if (targetLevel == info.Level) continue;

                var newPrefix = info.Kind == ListKind.Numbered
                    ? new string(' ', targetLevel * MultilevelListEngine.IndentSpacesPerLevel) +
                      string.Join('.', Enumerable.Repeat("1", targetLevel + 1)) + ". "
                    : MultilevelListEngine.BuildBulletPrefix(targetLevel);

                ReplaceParagraphPrefix(paragraphs[i], info.PrefixLength, newPrefix);
                allTexts[i] = newPrefix + allTexts[i][info.PrefixLength..];
            }
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        RenumberAllListsAndMargins();
        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
    }

    private bool HandleListEnterKey(bool isShift)
    {
        var para = EditorBox.CaretPosition.Paragraph;
        if (para is null) return false;

        var text = GetParagraphText(para);
        var info = MultilevelListEngine.ParseLine(text);
        if (info.Kind == ListKind.None) return false;

        RecordCurrentSnapshot();

        if (isShift)
        {
            var plainPara = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
            ApplyLineSpacingToParagraph(plainPara, GetParagraphLineSpacing(para));
            EditorBox.Document.Blocks.InsertAfter(para, plainPara);
            EditorBox.CaretPosition = plainPara.ContentStart;
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
            return true;
        }

        if (string.IsNullOrWhiteSpace(info.BodyText))
        {
            if (info.Level > 0)
            {
                ChangeListIndentOnSelection(-1);
            }
            else
            {
                _suppressChangeTracking = true;
                try
                {
                    ReplaceParagraphPrefix(para, info.PrefixLength, string.Empty);
                }
                finally
                {
                    _suppressChangeTracking = false;
                }
                RenumberAllListsAndMargins();
                RecordCurrentSnapshot();
                ContentModified?.Invoke(this, EventArgs.Empty);
            }

            return true;
        }

        var tailRange = new TextRange(EditorBox.CaretPosition, para.ContentEnd);
        var tailText = tailRange.Text;
        tailRange.Text = string.Empty;

        var nextPrefix = info.Kind == ListKind.Numbered
            ? new string(' ', info.Level * MultilevelListEngine.IndentSpacesPerLevel) +
              string.Join('.', Enumerable.Repeat("1", info.Level + 1)) + ". "
            : MultilevelListEngine.BuildBulletPrefix(info.Level);

        var nextPara = new Paragraph(new Run(nextPrefix + tailText)) { Margin = new Thickness(0, 0, 0, 2) };
        ApplyLineSpacingToParagraph(nextPara, GetParagraphLineSpacing(para));
        EditorBox.Document.Blocks.InsertAfter(para, nextPara);

        RenumberAllListsAndMargins();

        var updatedInfo = MultilevelListEngine.ParseLine(GetParagraphText(nextPara));
        var targetPtr = GetPointerAtCharOffset(nextPara, updatedInfo.PrefixLength);
        EditorBox.CaretPosition = targetPtr ?? nextPara.ContentEnd;

        RecordCurrentSnapshot();
        ContentModified?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool HandleListBackspaceKey()
    {
        var para = EditorBox.CaretPosition.Paragraph;
        if (para is null) return false;

        var text = GetParagraphText(para);
        var info = MultilevelListEngine.ParseLine(text);
        if (info.Kind == ListKind.None) return false;

        var caretCol = new TextRange(para.ContentStart, EditorBox.CaretPosition).Text.Length;
        if (caretCol != info.PrefixLength) return false;

        if (info.Level > 0)
        {
            ChangeListIndentOnSelection(-1);
        }
        else
        {
            RecordCurrentSnapshot();
            _suppressChangeTracking = true;
            try
            {
                ReplaceParagraphPrefix(para, info.PrefixLength, string.Empty);
            }
            finally
            {
                _suppressChangeTracking = false;
            }
            RenumberAllListsAndMargins();
            RecordCurrentSnapshot();
            ContentModified?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    // =========================================================================
    // Pesquisa Interna Ctrl+F (InNoteFindBar)
    // =========================================================================

    private void TxtFindQuery_TextChanged(object sender, TextChangedEventArgs e)
    {
        _findDebounceTimer.Stop();
        _findDebounceTimer.Start();
    }

    private void TxtFindQuery_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseFindBar();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter || e.Key == Key.F3)
        {
            NavigateFindMatch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            e.Handled = true;
        }
    }

    private void BtnFindNext_Click(object sender, RoutedEventArgs e) => NavigateFindMatch(1);
    private void BtnFindPrev_Click(object sender, RoutedEventArgs e) => NavigateFindMatch(-1);
    private void BtnFindClose_Click(object sender, RoutedEventArgs e) => CloseFindBar();

    private void ExecuteFindInNote()
    {
        ClearFindHighlights();
        var query = TxtFindQuery.Text;
        if (string.IsNullOrWhiteSpace(query))
        {
            _findMatches = [];
            _currentFindIndex = -1;
            TxtFindCounter.Text = "0 de 0";
            FindStateChanged?.Invoke(0, 0);
            return;
        }

        var plain = GetPlainTextFast();
        _findMatches = _searchEngine.FindLiteralMatches(plain, query);

        if (_findMatches.Count == 0)
        {
            _currentFindIndex = -1;
            TxtFindCounter.Text = "0 de 0";
            FindStateChanged?.Invoke(0, 0);
            return;
        }

        _currentFindIndex = 0;
        ApplyFindHighlightsOnly();
        FocusCurrentFindMatch();
    }

    private void NavigateFindMatch(int delta)
    {
        if (_findMatches.Count == 0)
        {
            ExecuteFindInNote();
            return;
        }

        _currentFindIndex = (_currentFindIndex + delta + _findMatches.Count) % _findMatches.Count;
        ApplyFindHighlightsOnly();
        FocusCurrentFindMatch();
    }

    private void ApplyFindHighlightsOnly()
    {
        ClearFindHighlights();
        if (_findMatches.Count == 0) return;

        TxtFindCounter.Text = $"{_currentFindIndex + 1} de {_findMatches.Count}";
        FindStateChanged?.Invoke(_currentFindIndex + 1, _findMatches.Count);

        var maxToPaint = Math.Min(_findMatches.Count, 300);
        _suppressChangeTracking = true;
        try
        {
            for (var i = 0; i < maxToPaint; i++)
            {
                var range = GetTextRangeFromPlainOffset(_findMatches[i].StartOffset, _findMatches[i].Length);
                if (range is null) continue;

                var isCurrent = i == _currentFindIndex;
                var originalFg = CaptureUniformLocalUserForeground(range);
                range.ApplyPropertyValue(TextElement.BackgroundProperty, isCurrent ? CurrentMatchBgBrush : MatchHighlightBrush);
                range.ApplyPropertyValue(TextElement.ForegroundProperty, isCurrent ? CurrentMatchFgBrush : MatchHighlightFgBrush);

                _activeHighlightRanges.Add((range, originalFg));
            }

            if (_currentFindIndex >= maxToPaint && _currentFindIndex < _findMatches.Count)
            {
                var curRange = GetTextRangeFromPlainOffset(_findMatches[_currentFindIndex].StartOffset, _findMatches[_currentFindIndex].Length);
                if (curRange is not null)
                {
                    var originalFg = CaptureUniformLocalUserForeground(curRange);
                    curRange.ApplyPropertyValue(TextElement.BackgroundProperty, CurrentMatchBgBrush);
                    curRange.ApplyPropertyValue(TextElement.ForegroundProperty, CurrentMatchFgBrush);
                    _activeHighlightRanges.Add((curRange, originalFg));
                }
            }
        }
        finally
        {
            _suppressChangeTracking = false;
        }
    }

    private void FocusCurrentFindMatch()
    {
        if (_currentFindIndex < 0 || _currentFindIndex >= _findMatches.Count) return;

        var m = _findMatches[_currentFindIndex];
        var range = GetTextRangeFromPlainOffset(m.StartOffset, m.Length);
        if (range is null) return;

        var rect = range.Start.GetCharacterRect(LogicalDirection.Forward);
        if (rect.IsEmpty)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                var r2 = range.Start.GetCharacterRect(LogicalDirection.Forward);
                if (!r2.IsEmpty)
                {
                    EditorBox.ScrollToVerticalOffset(Math.Max(0, EditorBox.VerticalOffset + r2.Top - 80));
                }
            });
            return;
        }

        EditorBox.ScrollToVerticalOffset(Math.Max(0, EditorBox.VerticalOffset + rect.Top - 80));
    }

    private void ClearFindHighlights()
    {
        if (_activeHighlightRanges.Count == 0) return;

        _suppressChangeTracking = true;
        try
        {
            foreach (var (r, originalFg) in _activeHighlightRanges)
            {
                ClearPropertyOnTextRange(r, TextElement.BackgroundProperty);
                if (originalFg is not null)
                {
                    r.ApplyPropertyValue(TextElement.ForegroundProperty, originalFg);
                }
                else
                {
                    ClearPropertyOnTextRange(r, TextElement.ForegroundProperty);
                }
            }
            _activeHighlightRanges.Clear();
        }
        finally
        {
            _suppressChangeTracking = false;
        }
    }

    private Brush? CaptureUniformLocalUserForeground(TextRange range)
    {
        Brush? found = null;
        var nav = range.Start;
        while (nav is not null && nav.CompareTo(range.End) < 0)
        {
            if (nav.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text &&
                nav.Parent is Run run)
            {
                var localFg = run.ReadLocalValue(TextElement.ForegroundProperty);
                if (localFg == DependencyProperty.UnsetValue ||
                    localFg is not SolidColorBrush scb ||
                    ReferenceEquals(scb, ClearForegroundSentinelBrush) ||
                    ReferenceEquals(scb, MatchHighlightFgBrush) ||
                    ReferenceEquals(scb, CurrentMatchFgBrush) ||
                    _activeSyntaxBrushes.Contains(scb))
                {
                    return null;
                }

                if (found is null)
                {
                    found = scb;
                }
                else if (found is SolidColorBrush prev && prev.Color != scb.Color)
                {
                    return null;
                }

                nav = run.ContentEnd.GetNextContextPosition(LogicalDirection.Forward);
                continue;
            }

            nav = nav.GetNextContextPosition(LogicalDirection.Forward);
        }

        return found;
    }

    /// <summary>
    /// Limpa uma propriedade de formatação transitória (busca, sintaxe ou ortografia) de um <see cref="TextRange"/>
    /// sem passar <see cref="DependencyProperty.UnsetValue"/> para <see cref="TextRange.ApplyPropertyValue"/>
    /// (o que lança <see cref="ArgumentException"/> com <c>NamedObject</c> no WPF) e preservando herança dinâmica do tema.
    /// </summary>
    private void ClearPropertyOnTextRange(TextRange range, DependencyProperty property)
    {
        if (range.Start.CompareTo(range.End) >= 0) return;

        if (property == TextElement.BackgroundProperty)
        {
            range.ApplyPropertyValue(TextElement.BackgroundProperty, null);
            ClearLocalPropertyOnContainedInlines(range, TextElement.BackgroundProperty);
            return;
        }

        if (property == Inline.TextDecorationsProperty)
        {
            range.ApplyPropertyValue(Inline.TextDecorationsProperty, EmptyTextDecorations);
            ClearLocalPropertyOnContainedInlines(range, Inline.TextDecorationsProperty);
            return;
        }

        if (property == TextElement.ForegroundProperty)
        {
            // Primeiro limpa runs/spans inteiramente contidos; se houver corte parcial de Run,
            // aplica o brush sentinela para que o WPF divida o Run exatamente nas bordas da seleção
            // e em seguida remove o valor local (ClearValue), restaurando 100% da herança dinâmica de TextPrimaryBrush!
            var clearedAll = ClearLocalPropertyOnContainedInlines(range, TextElement.ForegroundProperty);
            if (!clearedAll)
            {
                range.ApplyPropertyValue(TextElement.ForegroundProperty, ClearForegroundSentinelBrush);
                ClearSentinelForegroundInDocument(EditorBox.Document);
            }
        }
    }

    private static void ClearSentinelForegroundInDocument(FlowDocument? doc)
    {
        if (doc is null) return;
        foreach (var para in doc.Blocks.OfType<Paragraph>())
        {
            ClearSentinelForegroundInInlines(para.Inlines);
        }
    }

    private static void ClearSentinelForegroundInInlines(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (ReferenceEquals(inline.ReadLocalValue(TextElement.ForegroundProperty), ClearForegroundSentinelBrush))
            {
                inline.ClearValue(TextElement.ForegroundProperty);
            }

            if (inline is Span span)
            {
                ClearSentinelForegroundInInlines(span.Inlines);
            }
        }
    }

    private static bool ClearLocalPropertyOnContainedInlines(TextRange range, DependencyProperty property)
    {
        var anyRunFound = false;
        var allFullyContained = true;
        var nav = range.Start;

        while (nav is not null && nav.CompareTo(range.End) < 0)
        {
            if (nav.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text &&
                nav.Parent is Run run)
            {
                anyRunFound = true;
                var startsInside = run.ContentStart.CompareTo(range.Start) >= 0;
                var endsInside = run.ContentEnd.CompareTo(range.End) <= 0;
                if (startsInside && endsInside)
                {
                    run.ClearValue(property);
                }
                else
                {
                    allFullyContained = false;
                }

                nav = run.ContentEnd.GetNextContextPosition(LogicalDirection.Forward);
                continue;
            }

            if (nav.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                nav.GetAdjacentElement(LogicalDirection.Forward) is Span span &&
                span.ContentStart.CompareTo(range.Start) >= 0 &&
                span.ContentEnd.CompareTo(range.End) <= 0)
            {
                span.ClearValue(property);
            }

            nav = nav.GetNextContextPosition(LogicalDirection.Forward);
        }

        return anyRunFound && allFullyContained;
    }

    private TextRange? GetTextRangeFromPlainOffset(int startOffset, int length)
    {
        var remainingStart = startOffset;
        foreach (var para in EditorBox.Document.Blocks.OfType<Paragraph>())
        {
            var paraLen = GetParagraphText(para).Length;
            if (remainingStart <= paraLen)
            {
                var startPtr = GetPointerAtCharOffset(para, remainingStart);
                var endPtr = GetPointerAtCharOffset(para, Math.Min(paraLen, remainingStart + length));
                if (startPtr is not null && endPtr is not null)
                {
                    return new TextRange(startPtr, endPtr);
                }
                return null;
            }
            remainingStart -= (paraLen + 1);
        }
        return null;
    }

    private static TextPointer? GetPointerAtCharOffset(Paragraph para, int offset)
    {
        var remaining = offset;
        var ptr = para.ContentStart;
        while (ptr is not null && ptr.CompareTo(para.ContentEnd) < 0)
        {
            if (ptr.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                var runLen = ptr.GetTextRunLength(LogicalDirection.Forward);
                if (remaining <= runLen)
                {
                    return ptr.GetPositionAtOffset(remaining, LogicalDirection.Forward);
                }
                remaining -= runLen;
            }
            ptr = ptr.GetNextContextPosition(LogicalDirection.Forward);
        }
        return para.ContentEnd;
    }

    // =========================================================================
    // Undo / Redo + Sincronização da Toolbar
    // =========================================================================

    private void RecordCurrentSnapshot()
    {
        if (_suppressChangeTracking || IsReadOnly) return;
        var (plain, json) = ExtractDocument();
        _history.Record(new EditorSnapshot(plain, json, plain.Length));
        UpdateUndoRedoButtons();
    }

    private void PerformUndo()
    {
        if (IsReadOnly) return;
        _historyDebounceTimer.Stop();
        RecordCurrentSnapshot();

        var snap = _history.Undo();
        if (snap is null) return;
        RestoreSnapshot(snap);
    }

    private void PerformRedo()
    {
        if (IsReadOnly) return;
        _historyDebounceTimer.Stop();

        var snap = _history.Redo();
        if (snap is null) return;
        RestoreSnapshot(snap);
    }

    private void RestoreSnapshot(EditorSnapshot snap)
    {
        ClearFindHighlights();
        _activeSyntaxRanges.Clear();
        _activeSpellRanges.Clear();

        var model = RichFormattingCodec.Parse(snap.PlainText, snap.FormattingJson, _defaultFontFamily, _defaultFontSize);
        _baseFontFamily = model.BaseFontFamily;
        _baseFontSize = model.BaseFontSize;

        var doc = BuildFlowDocumentOffTree(model);
        _suppressChangeTracking = true;
        try
        {
            EditorBox.Document = doc;
            ApplyDocumentBaseForeground(doc);
            EditorBox.CaretPosition = doc.ContentEnd;
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        SyncToolbarToBase();
        SyncLineSpacingToolbarState();
        UpdateUndoRedoButtons();
        ContentModified?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateUndoRedoButtons()
    {
        BtnUndo.IsEnabled = _history.CanUndo;
        BtnRedo.IsEnabled = _history.CanRedo;
    }

    private void SyncToolbarToBase()
    {
        _syncingToolbar = true;
        try
        {
            EnsureFontInCombo(_baseFontFamily);
            EnsureSizeInCombo(_baseFontSize);
            CboFontFamily.SelectedItem = _baseFontFamily;
            CboFontSize.SelectedItem = _baseFontSize;
            BtnBold.IsChecked = false;
            BtnItalic.IsChecked = false;
            BtnUnderline.IsChecked = false;
            BtnStrike.IsChecked = false;
        }
        finally
        {
            _syncingToolbar = false;
        }
    }

    private void SyncToolbarToSelection()
    {
        _syncingToolbar = true;
        try
        {
            var fw = EditorBox.Selection.GetPropertyValue(TextElement.FontWeightProperty);
            BtnBold.IsChecked = fw != DependencyProperty.UnsetValue && fw is FontWeight w && w >= FontWeights.Bold;

            var fs = EditorBox.Selection.GetPropertyValue(TextElement.FontStyleProperty);
            BtnItalic.IsChecked = fs != DependencyProperty.UnsetValue && fs is FontStyle s && s == FontStyles.Italic;

            var decs = EditorBox.Selection.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
            var (hasU, hasS) = InspectUserDecorations(decs);
            BtnUnderline.IsChecked = hasU;
            BtnStrike.IsChecked = hasS;

            var ff = EditorBox.Selection.GetPropertyValue(TextElement.FontFamilyProperty);
            if (ff != DependencyProperty.UnsetValue && ff is FontFamily family && !string.IsNullOrWhiteSpace(family.Source))
            {
                EnsureFontInCombo(family.Source);
                CboFontFamily.SelectedItem = family.Source;
            }

            var fsz = EditorBox.Selection.GetPropertyValue(TextElement.FontSizeProperty);
            if (fsz != DependencyProperty.UnsetValue && fsz is double d)
            {
                var rounded = (int)Math.Round(d);
                EnsureSizeInCombo(rounded);
                CboFontSize.SelectedItem = rounded;
            }

            var fg = EditorBox.Selection.GetPropertyValue(TextElement.ForegroundProperty);
            if (fg != DependencyProperty.UnsetValue && fg is SolidColorBrush scb && !_activeSyntaxBrushes.Contains(scb))
            {
                var hex = $"#{scb.Color.R:X2}{scb.Color.G:X2}{scb.Color.B:X2}";
                _lastSelectedTextColorHex = hex;
                TextColorIndicatorBar.Background = scb;
            }

            SyncLineSpacingToolbarState();
        }
        finally
        {
            _syncingToolbar = false;
        }
    }

    private void EnsureFontInCombo(string fontName)
    {
        if (CboFontFamily.ItemsSource is List<string> list &&
            !list.Contains(fontName, StringComparer.OrdinalIgnoreCase))
        {
            list.Insert(0, fontName);
            CboFontFamily.Items.Refresh();
        }
    }

    private void EnsureSizeInCombo(int size)
    {
        if (CboFontSize.ItemsSource is List<int> list && !list.Contains(size))
        {
            list.Add(size);
            list.Sort();
            CboFontSize.Items.Refresh();
        }
    }

    private static Brush CreateFrozenBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static TextDecorationCollection BuildEmptyTextDecorations()
    {
        var col = new TextDecorationCollection();
        col.Freeze();
        return col;
    }

    private static TextDecorationCollection BuildSpellErrorDecoration()
    {
        var redBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
        redBrush.Freeze();
        var pen = new Pen(redBrush, 1.5) { DashStyle = DashStyles.Dot };
        pen.Freeze();
        var dec = new TextDecoration(TextDecorationLocation.Underline, pen, 0, TextDecorationUnit.FontRecommended, TextDecorationUnit.FontRecommended);
        var col = new TextDecorationCollection { dec };
        col.Freeze();
        return col;
    }
}
