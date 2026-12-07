using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using MiniOCR.App.Services;

namespace MiniOCR.App;

/// <summary>
/// Main window for MiniOCR: handles .cache asset checks, zoomable on-demand JPG/PDF preview,
/// page selection, throttled streaming OCR execution, UI localization, collapsible mini log, and clipboard copy.
/// </summary>
public partial class MainWindow : Window
{
    private const double MinZoom = 1.0;
    private const double MaxZoom = 8.0;
    private const int MaxLogLines = 300;
    private const int MaxPreviewBitmapCache = 3;

    private readonly CacheAssetManager _cacheManager = new();
    private readonly LlamaServerService _llamaService = new();
    private readonly LocalizationService _loc;
    private readonly Queue<string> _logLines = new();
    private readonly object _pendingLogSync = new();
    private readonly List<string> _pendingLogEntries = new();
    private readonly DispatcherTimer _logFlushTimer;

    private readonly Dictionary<int, BitmapSource> _previewBitmapCache = new();
    private readonly LinkedList<int> _previewBitmapLru = new();

    private LoadedDocument? _document;
    private int _currentPageIndex;
    private int _previewRequestVersion;
    private double _zoomFactor = 1.0;
    private Point? _panOrigin;
    private double _panStartHOffset;
    private double _panStartVOffset;
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private bool _isLightTheme = true;
    private bool _logTextDirty;

    public MainWindow()
    {
        InitializeComponent();
        _loc = new LocalizationService(_cacheManager.CacheDirectory);
        LanguageCombo.ItemsSource = LocalizationService.SupportedLanguages;
        LanguageCombo.SelectedValue = _loc.CurrentLanguage;
        ApplyLocalization();
        StatusText.Text = _loc.Get("Initializing");

        _logFlushTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _logFlushTimer.Tick += (_, _) => FlushPendingLogsToUi();

        _llamaService.LogReceived += EnqueueBackgroundLogLine;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        SetTheme(IsWindowsLightTheme());
        await EnsureRuntimeReadyAsync();

    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _logFlushTimer.Stop();
        _llamaService.LogReceived -= EnqueueBackgroundLogLine;
        _cts?.Cancel();
        _document?.Dispose();
        _document = null;
        _llamaService.Dispose();
        _cacheManager.Dispose();
    }

    private void ApplyLanguageButton_Click(object sender, RoutedEventArgs e)
    {
        if (LanguageCombo.SelectedValue is string code)
        {
            _loc.SetLanguage(code);
            ApplyLocalization();
            if (!_isBusy)
            {
                StatusText.Text = _llamaService.IsRunning ? _loc.Get("Ready") : _loc.Get("ReadyShort");
            }
        }
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        SetTheme(!_isLightTheme);
    }

    private void SetTheme(bool isLight)
    {
        _isLightTheme = isLight;
        ApplyTheme(isLight);
        ApplyTitleBarTheme(isLight);
        UpdateThemeToggleLabel();
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // Colors the window title bar to match the theme. Attributes 20/19 (dark mode) work on
    // Windows 10 1809+ and 11; 35/36 (caption/text color) are Windows 11 only and ignored elsewhere.
    private void ApplyTitleBarTheme(bool isLight)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            int useDark = isLight ? 0 : 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, 19, ref useDark, sizeof(int));
            }

            // COLORREF is 0x00BBGGRR.
            int captionColor = isLight ? 0x00FFFFFF : 0x00271811; // #FFFFFF / #111827
            int textColor = isLight ? 0x00271811 : 0x00FBFAF9;    // #111827 / #F9FAFB
            DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
            DwmSetWindowAttribute(hwnd, 36, ref textColor, sizeof(int));
        }
        catch (Exception)
        {
            // Title bar styling is cosmetic; ignore failures on unsupported systems.
        }
    }

    private void UpdateThemeToggleLabel()
    {
        // The button offers the mode it switches to.
        ThemeToggleButton.Content = _isLightTheme ? _loc.Get("DarkTheme") : _loc.Get("LightTheme");
    }

    private static bool IsWindowsLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
            {
                return value != 0;
            }
        }
        catch
        {
            // Default to light theme if registry is inaccessible.
        }

        return true;
    }

    private static void ApplyTheme(bool isLight)
    {
        var resources = Application.Current.Resources;
        if (isLight)
        {
            resources["AppBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F6F7F9"));
            resources["CardBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFFFF"));
            resources["CardBorderBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E1E4E8"));
            resources["SurfaceBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F9FAFB"));
            resources["SurfaceBorderBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E5E7EB"));
            resources["OutputBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCFCFD"));
            resources["PrimaryTextBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#111827"));
            resources["SecondaryTextBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B5563"));
            resources["StatusTextBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#374151"));
            resources["ButtonBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFFFF"));
            resources["ButtonForegroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#111827"));
            resources["ButtonBorderBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D1D5DB"));
        }
        else
        {
            resources["AppBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#111827"));
            resources["CardBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1F2937"));
            resources["CardBorderBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#374151"));
            resources["SurfaceBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#18212F"));
            resources["SurfaceBorderBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#374151"));
            resources["OutputBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#111827"));
            resources["PrimaryTextBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F9FAFB"));
            resources["SecondaryTextBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D1D5DB"));
            resources["StatusTextBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E5E7EB"));
            resources["ButtonBackgroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#374151"));
            resources["ButtonForegroundBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F9FAFB"));
            resources["ButtonBorderBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B5563"));
        }
    }

    private void ApplyLocalization()
    {
        Title = _loc.Get("WindowTitle");
        OpenFileButton.Content = _loc.Get("OpenFile");
        RunOcrButton.Content = _loc.Get("RunOcr");
        CancelButton.Content = _loc.Get("Cancel");
        PagesLabelText.Text = _loc.Get("PagesLabel");
        ScopeAllItem.Content = _loc.Get("ScopeAll");
        ScopeCurrentItem.Content = _loc.Get("ScopeCurrent");
        ScopeRangeItem.Content = _loc.Get("ScopeCustom");
        PageRangeTextBox.ToolTip = _loc.Get("PageRangeTooltip");
        LanguageLabelText.Text = _loc.Get("LanguageLabel");
        ApplyLanguageButton.Content = _loc.Get("ApplyLanguage");
        UpdateThemeToggleLabel();
        CopyButton.Content = _loc.Get("CopyText");
        ClearButton.Content = _loc.Get("Clear");
        FitZoomButton.ToolTip = _loc.Get("FitZoomTooltip");
        PrevPageButton.Content = _loc.Get("PrevPage");
        NextPageButton.Content = _loc.Get("NextPage");
        RecognizedTextHeader.Text = _loc.Get("RecognizedTextHeader");
        MiniLogExpander.Header = _loc.Get("MiniLogHeader");

        if (_document is null)
        {
            FileNameText.Text = _loc.Get("NoFileLoaded");
        }
        else
        {
            FileNameText.Text = $"{_document.FileName} ({_document.PageCount})";
        }

        UpdatePageIndicatorAndZoomLabel();
    }

    private async Task<bool> EnsureRuntimeReadyAsync()
    {
        if (_llamaService.IsRunning)
        {
            return true;
        }

        SetBusy(true, _loc.Get("CheckingCache"));
        AppendLog("Checking .cache assets...");
        using var cts = new CancellationTokenSource();
        _cts = cts;

        var statusProgress = new Progress<string>(msg => StatusText.Text = msg);
        var pctProgress = new Progress<double?>(pct =>
        {
            StatusProgressBar.Visibility = Visibility.Visible;
            if (pct is null)
            {
                StatusProgressBar.IsIndeterminate = true;
            }
            else
            {
                StatusProgressBar.IsIndeterminate = false;
                StatusProgressBar.Value = pct.Value;
            }
        });

        try
        {
            if (!_cacheManager.AreAllAssetsPresent())
            {
                AppendLog("Missing assets in .cache — starting automatic download...");
                await _cacheManager.EnsureAssetsAsync(_loc, statusProgress, pctProgress, cts.Token);
                AppendLog("All .cache assets verified.");
            }

            StatusProgressBar.Visibility = Visibility.Visible;
            StatusProgressBar.IsIndeterminate = true;

            await _llamaService.StartAsync(
                _cacheManager.LlamaServerExePath,
                _cacheManager.ModelPath,
                _cacheManager.MmprojPath,
                _loc,
                statusProgress,
                cts.Token);

            SetBusy(false, _loc.Get("Ready"));
            return true;
        }
        catch (OperationCanceledException)
        {
            AppendLog("Initialization cancelled by user.");
            SetBusy(false, _loc.Get("InitCancelled"));
            return false;
        }
        catch (Exception ex)
        {
            AppendLog($"Setup error: {ex.Message}");
            SetBusy(false, ex.Message);
            MessageBox.Show(this, ex.Message, _loc.Get("SetupErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
            }
        }
    }

    private async void OpenFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = _loc.Get("OpenFileDialogTitle"),
            Filter = _loc.Get("OpenFileDialogFilter")
        };

        if (dialog.ShowDialog(this) == true)
        {
            await LoadFileAsync(dialog.FileName);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!_isBusy && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files is { Length: > 0 } && DocumentLoader.IsSupportedFile(files[0]))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
                return;
            }
        }
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files is { Length: > 0 } && DocumentLoader.IsSupportedFile(files[0]))
            {
                await LoadFileAsync(files[0]);
            }
        }
    }

    private async Task LoadFileAsync(string filePath)
    {
        if (_isBusy)
        {
            return;
        }

        var fileName = Path.GetFileName(filePath);
        SetBusy(true, _loc.Format("LoadingFileFormat", fileName));
        AppendLog($"Loading file: {filePath}");

        using var cts = new CancellationTokenSource();
        _cts = cts;

        LoadedDocument? newDoc = null;
        try
        {
            newDoc = await DocumentLoader.OpenDocumentAsync(filePath, cts.Token);
            var firstPage = await newDoc.GetPageAsync(0, cts.Token);
            var firstBitmap = DecodePreviewBitmap(firstPage.ImageBytes);

            // Commit new document state atomically only after first page decoded cleanly.
            var oldDoc = _document;
            _document = newDoc;
            newDoc = null;
            oldDoc?.Dispose();

            ClearPreviewBitmapCache();
            CachePreviewBitmap(0, firstBitmap);

            _currentPageIndex = 0;
            _zoomFactor = 1.0;
            OutputTextBox.Clear();
            CopyButton.IsEnabled = false;
            FileNameText.Text = $"{_document.FileName} ({_document.PageCount})";
            DisplayPreviewBitmap(firstBitmap);

            AppendLog($"Loaded {_document.PageCount} page(s) from {fileName}.");
            SetBusy(false, _document.PageCount == 1
                ? _loc.Get("LoadedSinglePage")
                : _loc.Format("LoadedMultiPageFormat", _document.PageCount));
        }
        catch (OperationCanceledException)
        {
            newDoc?.Dispose();
            AppendLog("File loading cancelled by user.");
            SetBusy(false, _loc.Get("LoadCancelled"));
            return;
        }
        catch (Exception ex)
        {
            newDoc?.Dispose();
            AppendLog($"Load error: {ex.Message}");
            SetBusy(false, ex.Message);
            MessageBox.Show(this, ex.Message, _loc.Get("LoadErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
            }
        }
    }

    private async void RunOcrButton_Click(object sender, RoutedEventArgs e)
    {
        await RunOcrOnSelectedPagesAsync();
    }

    private async Task RunOcrOnSelectedPagesAsync()
    {
        var doc = _document;
        if (_isBusy || doc is null || doc.PageCount == 0)
        {
            return;
        }

        if (!TryResolveSelectedPages(doc.PageCount, out var selectedIndices, out var validationError))
        {
            MessageBox.Show(this, validationError, _loc.Get("InvalidPageSelectionTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!_llamaService.IsRunning)
        {
            var ready = await EnsureRuntimeReadyAsync();
            if (!ready || _document is null || !ReferenceEquals(_document, doc))
            {
                return;
            }
        }

        SetBusy(true, _loc.Get("PreparingOcr"));
        using var cts = new CancellationTokenSource();
        _cts = cts;

        OutputTextBox.Clear();
        CopyButton.IsEnabled = false;

        var totalSw = Stopwatch.StartNew();
        try
        {
            for (int step = 0; step < selectedIndices.Count; step++)
            {
                cts.Token.ThrowIfCancellationRequested();
                int pageIndex = selectedIndices[step];
                var page = await doc.GetPageAsync(pageIndex, cts.Token);
                var pageSw = Stopwatch.StartNew();
                int charCount = 0;
                bool receivedFirstToken = false;

                if (selectedIndices.Count > 1)
                {
                    if (step > 0)
                    {
                        OutputTextBox.AppendText($"{Environment.NewLine}{Environment.NewLine}---{Environment.NewLine}{Environment.NewLine}");
                    }
                    OutputTextBox.AppendText($"{_loc.Format("MarkdownPageHeaderFormat", page.PageNumber)}{Environment.NewLine}{Environment.NewLine}");
                }

                StatusText.Text = _loc.Format("RecognizingVisionEvalFormat", page.PageNumber, step + 1, selectedIndices.Count);
                StatusProgressBar.Visibility = Visibility.Visible;
                StatusProgressBar.IsIndeterminate = true;
                AppendLog($"Starting OCR for page {page.PageNumber} ({page.ImageBytes.Length / 1024} KB)...");

                var deltaLock = new object();
                var pendingDelta = new StringBuilder();
                int stepCopy = step;
                int totalSteps = selectedIndices.Count;
                int pageNumber = page.PageNumber;
                bool pageFinished = false;

                void FlushStreamingDeltaToUi()
                {
                    if (pageFinished)
                    {
                        return;
                    }

                    string chunk;
                    lock (deltaLock)
                    {
                        if (pendingDelta.Length == 0)
                        {
                            return;
                        }
                        chunk = pendingDelta.ToString();
                        pendingDelta.Clear();
                    }

                    if (!receivedFirstToken)
                    {
                        receivedFirstToken = true;
                        StatusProgressBar.IsIndeterminate = false;
                        StatusProgressBar.Value = (double)stepCopy / totalSteps * 100.0;
                        CopyButton.IsEnabled = true;
                    }

                    charCount += chunk.Length;
                    OutputTextBox.AppendText(chunk);
                    OutputTextBox.ScrollToEnd();
                    StatusText.Text = _loc.Format(
                        "RecognizingStreamingFormat",
                        pageNumber,
                        stepCopy + 1,
                        totalSteps,
                        charCount,
                        pageSw.Elapsed.TotalSeconds);
                }

                await using (var uiFlushTimer = new Timer(
                    _ => Dispatcher.InvokeAsync(FlushStreamingDeltaToUi, DispatcherPriority.Background),
                    null,
                    dueTime: 75,
                    period: 75))
                {
                    try
                    {
                        await _llamaService.RecognizeImageStreamingAsync(
                            page.ImageBytes,
                            page.MimeType,
                            delta =>
                            {
                                lock (deltaLock)
                                {
                                    pendingDelta.Append(delta);
                                }
                            },
                            cancellationToken: cts.Token);

                        FlushStreamingDeltaToUi();
                    }
                    finally
                    {
                        pageFinished = true;
                    }
                }

                pageSw.Stop();
                StatusProgressBar.IsIndeterminate = false;
                StatusProgressBar.Value = (double)(step + 1) / selectedIndices.Count * 100.0;
                AppendLog($"Completed page {page.PageNumber}: {charCount} chars in {pageSw.Elapsed.TotalSeconds:F1}s.");
            }

            totalSw.Stop();
            CopyButton.IsEnabled = OutputTextBox.Text.Length > 0;
            SetBusy(false, _loc.Format("OcrCompletedFormat", selectedIndices.Count, totalSw.Elapsed.TotalSeconds));
        }
        catch (OperationCanceledException)
        {
            CopyButton.IsEnabled = OutputTextBox.Text.Length > 0;
            AppendLog("OCR cancelled by user.");
            SetBusy(false, _loc.Get("OcrCancelled"));
        }
        catch (Exception ex)
        {
            CopyButton.IsEnabled = OutputTextBox.Text.Length > 0;
            AppendLog($"OCR error: {ex.Message}");
            SetBusy(false, ex.Message);
            MessageBox.Show(this, ex.Message, _loc.Get("OcrErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
            }
        }
    }

    private bool TryResolveSelectedPages(int pageCount, out List<int> indices, out string error)
    {
        indices = [];
        error = string.Empty;

        var tag = (PageScopeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        if (tag == "all")
        {
            indices.Capacity = pageCount;
            for (int i = 0; i < pageCount; i++)
            {
                indices.Add(i);
            }
            return true;
        }

        if (tag == "current")
        {
            indices.Add(_currentPageIndex);
            return true;
        }

        var raw = PageRangeTextBox.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            error = _loc.Get("EnterPageRange");
            return false;
        }

        var seen = new SortedSet<int>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Contains('-'))
            {
                var bounds = part.Split('-', StringSplitOptions.TrimEntries);
                if (bounds.Length != 2
                    || !int.TryParse(bounds[0], out int start)
                    || !int.TryParse(bounds[1], out int end)
                    || start < 1 || end > pageCount || start > end)
                {
                    error = _loc.Format("InvalidPageRangeFormat", part, pageCount);
                    return false;
                }
                for (int p = start; p <= end; p++)
                {
                    seen.Add(p - 1);
                }
            }
            else
            {
                if (!int.TryParse(part, out int pageNum) || pageNum < 1 || pageNum > pageCount)
                {
                    error = _loc.Format("InvalidPageNumberFormat", part, pageCount);
                    return false;
                }
                seen.Add(pageNum - 1);
            }
        }

        if (seen.Count == 0)
        {
            error = _loc.Get("NoValidPages");
            return false;
        }

        indices.AddRange(seen);
        return true;
    }

    private void PageScopeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageRangeTextBox is null)
        {
            return;
        }
        var tag = (PageScopeCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        PageRangeTextBox.Visibility = tag == "range" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    private async void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        var text = OutputTextBox.Text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        // Retry briefly in case another process (clipboard manager, RDP) temporarily holds the Win32 clipboard lock.
        Exception? lastError = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                StatusText.Text = _loc.Get("CopiedToClipboard");
                return;
            }
            catch (COMException ex)
            {
                lastError = ex;
                await Task.Delay(40);
            }
            catch (Exception ex)
            {
                lastError = ex;
                break;
            }
        }

        if (lastError is not null)
        {
            var msg = _loc.Format("ClipboardErrorFormat", lastError.Message);
            AppendLog(msg);
            StatusText.Text = msg;
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        _previewRequestVersion++;
        _document?.Dispose();
        _document = null;
        ClearPreviewBitmapCache();

        _currentPageIndex = 0;
        _zoomFactor = 1.0;
        PreviewImage.Source = null;
        FileNameText.Text = _loc.Get("NoFileLoaded");
        OutputTextBox.Clear();
        CopyButton.IsEnabled = false;
        UpdateNavigationAndRunState();
        ApplyPreviewZoom();
        StatusText.Text = _llamaService.IsRunning ? _loc.Get("ReadyShort") : _loc.Get("Cleared");
    }

    private async void PrevPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_document is not null && _currentPageIndex > 0)
        {
            _currentPageIndex--;
            _zoomFactor = 1.0;
            await ShowCurrentPagePreviewAsync();
        }
    }

    private async void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_document is not null && _currentPageIndex < _document.PageCount - 1)
        {
            _currentPageIndex++;
            _zoomFactor = 1.0;
            await ShowCurrentPagePreviewAsync();
        }
    }

    private void FitZoomButton_Click(object sender, RoutedEventArgs e)
    {
        _zoomFactor = 1.0;
        ApplyPreviewZoom();
    }

    private void PreviewScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_document is null)
        {
            return;
        }

        e.Handled = true;
        var factor = e.Delta > 0 ? 1.15 : (1.0 / 1.15);
        var nextZoom = Math.Clamp(_zoomFactor * factor, MinZoom, MaxZoom);
        if (Math.Abs(nextZoom - 1.0) < 0.04)
        {
            nextZoom = 1.0;
        }

        var oldZoom = _zoomFactor;
        if (Math.Abs(nextZoom - oldZoom) < 1e-6)
        {
            return;
        }

        var vw = PreviewScrollViewer.ViewportWidth;
        var vh = PreviewScrollViewer.ViewportHeight;
        var centerX = PreviewScrollViewer.HorizontalOffset + vw / 2.0;
        var centerY = PreviewScrollViewer.VerticalOffset + vh / 2.0;

        _zoomFactor = nextZoom;
        ApplyPreviewZoom();

        PreviewScrollViewer.UpdateLayout();
        var scale = nextZoom / oldZoom;
        PreviewScrollViewer.ScrollToHorizontalOffset(centerX * scale - vw / 2.0);
        PreviewScrollViewer.ScrollToVerticalOffset(centerY * scale - vh / 2.0);
    }

    private void PreviewScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_zoomFactor > 1.0 && _document is not null)
        {
            _panOrigin = e.GetPosition(PreviewScrollViewer);
            _panStartHOffset = PreviewScrollViewer.HorizontalOffset;
            _panStartVOffset = PreviewScrollViewer.VerticalOffset;
            PreviewScrollViewer.CaptureMouse();
            PreviewScrollViewer.Cursor = Cursors.Hand;
        }
    }

    private void PreviewScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_panOrigin is { } origin && e.LeftButton == MouseButtonState.Pressed)
        {
            var current = e.GetPosition(PreviewScrollViewer);
            PreviewScrollViewer.ScrollToHorizontalOffset(_panStartHOffset - (current.X - origin.X));
            PreviewScrollViewer.ScrollToVerticalOffset(_panStartVOffset - (current.Y - origin.Y));
        }
    }

    private void PreviewScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndMousePan();
    }

    private void PreviewScrollViewer_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _panOrigin = null;
        PreviewScrollViewer.Cursor = null;
    }

    private void EndMousePan()
    {
        if (_panOrigin is not null)
        {
            _panOrigin = null;
            if (PreviewScrollViewer.IsMouseCaptured)
            {
                PreviewScrollViewer.ReleaseMouseCapture();
            }
            PreviewScrollViewer.Cursor = null;
        }
    }

    private void PreviewScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyPreviewZoom();
    }

    private void ApplyPreviewZoom()
    {
        if (PreviewScrollViewer.ViewportWidth > 0 && PreviewScrollViewer.ViewportHeight > 0)
        {
            PreviewContainer.Width = PreviewScrollViewer.ViewportWidth * _zoomFactor;
            PreviewContainer.Height = PreviewScrollViewer.ViewportHeight * _zoomFactor;
        }
        UpdatePageIndicatorAndZoomLabel();
    }

    private void UpdatePageIndicatorAndZoomLabel()
    {
        var pct = (int)Math.Round(_zoomFactor * 100);
        FitZoomButton.Content = pct == 100
            ? _loc.Get("FitButtonFit")
            : _loc.Format("FitButtonResetFormat", pct);

        PageIndicatorText.Text = _document is null
            ? _loc.Format("PageIndicatorFormat", 0, 0)
            : _loc.Format("PageIndicatorFormat", _currentPageIndex + 1, _document.PageCount);
    }

    private void OutputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isBusy)
        {
            CopyButton.IsEnabled = OutputTextBox.SelectionStart >= 0 && !string.IsNullOrEmpty(OutputTextBox.Text);
        }
    }

    private async Task ShowCurrentPagePreviewAsync()
    {
        var doc = _document;
        if (doc is null)
        {
            PreviewImage.Source = null;
            UpdateNavigationAndRunState();
            ApplyPreviewZoom();
            return;
        }

        int targetIndex = _currentPageIndex;
        int requestVersion = ++_previewRequestVersion;
        UpdateNavigationAndRunState();

        if (_previewBitmapCache.TryGetValue(targetIndex, out var cachedBitmap))
        {
            TouchPreviewBitmapLru(targetIndex);
            DisplayPreviewBitmap(cachedBitmap);
            return;
        }

        try
        {
            var page = await doc.GetPageAsync(targetIndex);
            var bitmap = await Task.Run(() => DecodePreviewBitmap(page.ImageBytes));

            if (requestVersion != _previewRequestVersion || !ReferenceEquals(_document, doc))
            {
                return;
            }

            CachePreviewBitmap(targetIndex, bitmap);
            DisplayPreviewBitmap(bitmap);
        }
        catch (Exception ex)
        {
            AppendLog($"Preview render error (page {targetIndex + 1}): {ex.Message}");
        }
    }

    private void DisplayPreviewBitmap(BitmapSource bitmap)
    {
        PreviewImage.Source = bitmap;
        UpdateNavigationAndRunState();
        ApplyPreviewZoom();
    }

    private static BitmapSource DecodePreviewBitmap(byte[] imageBytes)
    {
        using var ms = new MemoryStream(imageBytes, writable: false);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = ms;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void CachePreviewBitmap(int pageIndex, BitmapSource bitmap)
    {
        if (_previewBitmapCache.ContainsKey(pageIndex))
        {
            _previewBitmapCache[pageIndex] = bitmap;
            TouchPreviewBitmapLru(pageIndex);
            return;
        }

        if (_previewBitmapCache.Count >= MaxPreviewBitmapCache && _previewBitmapLru.First is { } oldest)
        {
            _previewBitmapCache.Remove(oldest.Value);
            _previewBitmapLru.RemoveFirst();
        }

        _previewBitmapCache[pageIndex] = bitmap;
        _previewBitmapLru.AddLast(pageIndex);
    }

    private void TouchPreviewBitmapLru(int pageIndex)
    {
        var node = _previewBitmapLru.Find(pageIndex);
        if (node is not null)
        {
            _previewBitmapLru.Remove(node);
            _previewBitmapLru.AddLast(pageIndex);
        }
    }

    private void ClearPreviewBitmapCache()
    {
        _previewBitmapCache.Clear();
        _previewBitmapLru.Clear();
    }

    private void UpdateNavigationAndRunState()
    {
        int count = _document?.PageCount ?? 0;
        PrevPageButton.IsEnabled = count > 0 && _currentPageIndex > 0;
        NextPageButton.IsEnabled = count > 0 && _currentPageIndex < count - 1;
        RunOcrButton.IsEnabled = !_isBusy && count > 0;
    }

    private void SetBusy(bool busy, string statusMessage)
    {
        _isBusy = busy;
        StatusText.Text = statusMessage;
        OpenFileButton.IsEnabled = !busy;
        ClearButton.IsEnabled = !busy;
        PageScopeCombo.IsEnabled = !busy;
        PageRangeTextBox.IsEnabled = !busy;
        RunOcrButton.IsEnabled = !busy && _document is { PageCount: > 0 };
        CancelButton.IsEnabled = busy;

        if (!busy)
        {
            StatusProgressBar.Visibility = Visibility.Collapsed;
            StatusProgressBar.IsIndeterminate = false;
            StatusProgressBar.Value = 0;
        }
    }

    private void EnqueueBackgroundLogLine(string line)
    {
        var formatted = $"[{DateTime.Now:HH:mm:ss}] [llama] {line}";
        bool shouldStartTimer = false;
        lock (_pendingLogSync)
        {
            shouldStartTimer = _pendingLogEntries.Count == 0;
            _pendingLogEntries.Add(formatted);
        }

        if (shouldStartTimer)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_logFlushTimer.IsEnabled)
                {
                    _logFlushTimer.Start();
                }
            }, DispatcherPriority.Background);
        }
    }

    private void AppendLog(string message)
    {
        var formatted = $"[{DateTime.Now:HH:mm:ss}] {message}";
        EnqueueLogOnUiThread(formatted);
        RefreshMiniLogTextBoxIfVisible();
    }

    private void FlushPendingLogsToUi()
    {
        List<string> snapshot;
        lock (_pendingLogSync)
        {
            if (_pendingLogEntries.Count == 0)
            {
                _logFlushTimer.Stop();
                return;
            }
            snapshot = [.. _pendingLogEntries];
            _pendingLogEntries.Clear();
            _logFlushTimer.Stop();
        }

        foreach (var entry in snapshot)
        {
            EnqueueLogOnUiThread(entry);
        }

        RefreshMiniLogTextBoxIfVisible();
    }

    private void EnqueueLogOnUiThread(string formattedLine)
    {
        _logLines.Enqueue(formattedLine);
        while (_logLines.Count > MaxLogLines)
        {
            _logLines.Dequeue();
        }
        _logTextDirty = true;
    }

    private void MiniLogExpander_Expanded(object sender, RoutedEventArgs e)
    {
        RefreshMiniLogTextBoxIfVisible();
    }

    private void RefreshMiniLogTextBoxIfVisible()
    {
        if (!_logTextDirty || MiniLogExpander.IsExpanded != true)
        {
            return;
        }

        _logTextDirty = false;
        MiniLogTextBox.Text = string.Join(Environment.NewLine, _logLines);
        MiniLogTextBox.ScrollToEnd();
    }
}
