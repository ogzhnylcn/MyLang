using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MyLang;

/// <summary>
/// Sabitlenmiş bir ekran kutusunun tıklamaları oyuna geçiren çeviri katmanı.
/// </summary>
internal sealed class PinnedOverlayWindow : Window
{
    private readonly AppSettings _s;
    private readonly RegionRect _region;
    private readonly Border _card;
    private readonly TextBlock _text;
    private readonly DispatcherTimer _topmostTimer;
    private IntPtr _hwnd;
    private bool _hasContent = true;

    public bool ExcludedFromCapture { get; private set; }
    public bool UserHidden { get; set; }

    public PinnedOverlayWindow(AppSettings settings, RegionRect region, string initialTranslation)
    {
        _s = settings;
        _region = region;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "MyLang Sabit Kutu";

        _text = new TextBlock
        {
            Text = initialTranslation,
            Foreground = System.Windows.Media.Brushes.White,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Left,
        };

        _card = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 12, 6),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 220, 170)),
            BorderThickness = new Thickness(3, 0, 0, 0),
            Child = _text,
        };
        Content = _card;

        _topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _topmostTimer.Tick += (_, _) => KeepOnTop();

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => Reposition();
        ApplyStyle();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));

        ExcludedFromCapture = Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        _topmostTimer.Start();
    }

    public void ApplyStyle()
    {
        double fontSize = Math.Clamp(_s.FontSize - 7, 14, 20);
        _text.FontSize = fontSize;
        _text.LineHeight = fontSize * 1.32;
        byte a = (byte)Math.Clamp(Math.Max(_s.BackgroundOpacity, 0.85) * 255, 0, 255);
        _card.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, 12, 15, 22));
        if (IsLoaded) Reposition();
    }

    public void ShowText(string translation)
    {
        _text.Text = translation;
        _hasContent = !string.IsNullOrEmpty(translation);
        RefreshVisibility();
        if (_hasContent && IsLoaded)
        {
            UpdateLayout();
            Reposition();
        }
    }

    public void SetContentVisible(bool visible)
    {
        _hasContent = visible;
        RefreshVisibility();
    }

    public void RefreshVisibility()
    {
        _card.Visibility = _hasContent && !UserHidden ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Reposition()
    {
        var src = PresentationSource.FromVisual(this);
        double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        double rw = _region.Width / dpiX;
        double rh = _region.Height / dpiY;
        _card.MinWidth = Math.Clamp(rw, 120, 620);
        _card.MaxWidth = Math.Clamp(Math.Max(rw + 80, 320), 320, 660);
        _card.MinHeight = Math.Clamp(rh, 28, 300);

        UpdateLayout();

        var screen = System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point(_region.X + _region.Width / 2, _region.Y + _region.Height / 2));
        var wa = screen.WorkingArea;
        double waLeft = wa.Left / dpiX;
        double waTop = wa.Top / dpiY;
        double waRight = wa.Right / dpiX;
        double waBottom = wa.Bottom / dpiY;

        double rx = _region.X / dpiX;
        double ry = _region.Y / dpiY;
        double pw = ActualWidth > 10 ? ActualWidth : _card.MinWidth;
        double ph = ActualHeight > 10 ? ActualHeight : _card.MinHeight;

        double left = rx;
        double top = ExcludedFromCapture ? ry : ry + rh + 4;
        if (!ExcludedFromCapture && top + ph > waBottom - 8) top = ry - ph - 4;

        Left = Math.Clamp(left, waLeft + 4, Math.Max(waLeft + 4, waRight - pw - 4));
        Top = Math.Clamp(top, waTop + 4, Math.Max(waTop + 4, waBottom - ph - 4));
    }

    private void KeepOnTop()
    {
        if (_hwnd != IntPtr.Zero && IsVisible)
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    protected override void OnClosed(EventArgs e)
    {
        _topmostTimer.Stop();
        base.OnClosed(e);
    }
}

/// <summary>
/// Sabitlenmiş bir bölgeyi saniyede 1 kez izleyip yazı gidince gizleyen, yeni görev/metin gelince otomatik çeviren takipçi.
/// </summary>
internal sealed class PinnedRegion : IDisposable
{
    private readonly RegionRect _region;
    private readonly Pipeline _pipeline;
    private readonly TranslationService _translator;
    private readonly Dispatcher _dispatcher;
    private readonly PinnedOverlayWindow _window;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    private Bitmap? _raw;
    private byte[]? _lastSig;
    private string _lastSource;
    private string? _candidate;
    private int _emptyCount;
    private bool _shown = true;
    private DateTime _errorBackoffUntil = DateTime.MinValue;

    public volatile bool Paused;
    public RegionRect Region => _region;

    public PinnedRegion(
        RegionRect region,
        string initialSource,
        string initialTranslation,
        AppSettings settings,
        Pipeline pipeline,
        TranslationService translator,
        Dispatcher dispatcher)
    {
        _region = region;
        _lastSource = initialSource;
        _shown = !string.IsNullOrEmpty(initialTranslation);
        _pipeline = pipeline;
        _translator = translator;
        _dispatcher = dispatcher;

        _window = new PinnedOverlayWindow(settings, region, initialTranslation);
        if (!_shown) _window.SetContentVisible(false);
        _window.Show();

        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void SetUserHidden(bool hidden)
    {
        _window.UserHidden = hidden;
        _window.RefreshVisibility();
    }

    public void ApplyStyle() => _window.ApplyStyle();

    public void SetPaused(bool paused)
    {
        Paused = paused;
        if (paused)
        {
            _candidate = null;
            _window.SetContentVisible(false);
        }
        else
        {
            _lastSig = null;
            if (_shown) _window.SetContentVisible(true);
        }
    }

    /// <summary>Bu kutu verilen diğer kutuyla büyük ölçüde üst üste biniyor mu?</summary>
    public bool Overlaps(RegionRect other)
    {
        int x1 = Math.Max(_region.X, other.X);
        int y1 = Math.Max(_region.Y, other.Y);
        int x2 = Math.Min(_region.X + _region.Width, other.X + other.Width);
        int y2 = Math.Min(_region.Y + _region.Height, other.Y + other.Height);
        if (x2 <= x1 || y2 <= y1) return false;
        long inter = (long)(x2 - x1) * (y2 - y1);
        long minArea = Math.Min((long)_region.Width * _region.Height, (long)other.Width * other.Height);
        return minArea > 0 && inter * 100 >= minArea * 45;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        try { await Task.Delay(_shown ? 1500 : 300, ct); } catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!Paused && _pipeline.Ocr != null && DateTime.UtcNow >= _errorBackoffUntil)
                    await TickAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Logger.Write("Sabit kutu izleme hatası: " + ex.Message);
                _errorBackoffUntil = DateTime.UtcNow.AddSeconds(6);
            }

            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        if (_raw == null || _raw.Width != _region.Width || _raw.Height != _region.Height)
        {
            _raw?.Dispose();
            _raw = new Bitmap(_region.Width, _region.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }

        using (var g = Graphics.FromImage(_raw))
            g.CopyFromScreen(_region.X, _region.Y, 0, 0, new System.Drawing.Size(_region.Width, _region.Height), CopyPixelOperation.SourceCopy);

        var frame = ScreenCapturer.PrepareCrop(_raw, new System.Drawing.Rectangle(0, 0, _region.Width, _region.Height), OcrService.MaxDimension);

        if (!ScreenCapturer.HasChanged(_lastSig, frame.Signature))
        {
            if (_candidate != null)
            {
                var confirmed = _candidate;
                _candidate = null;
                await TranslateAndShowAsync(confirmed, ct);
            }
            return;
        }
        _lastSig = frame.Signature;

        string raw = await _pipeline.Ocr!.RecognizeParagraphsAsync(frame);
        string text = AppController.CleanParagraphs(raw);

        if (!Pipeline.LooksLikeText(text))
        {
            _candidate = null;
            if (++_emptyCount >= 2 && _shown)
            {
                _shown = false;
                _ = _dispatcher.BeginInvoke(() => _window.SetContentVisible(false));
            }
            return;
        }
        _emptyCount = 0;

        if (_shown && SameText(text, _lastSource))
        {
            _candidate = null;
            return;
        }

        // Önbellekte varsa (ör. menüden oyuna dönünce aynı görev geri geldiğinde) beklemeden 0 ms'de göster.
        if (_pipeline.TryGetCached(text, out var cached))
        {
            _candidate = null;
            _lastSource = text;
            _shown = true;
            _ = _dispatcher.BeginInvoke(() => _window.ShowText(cached));
            return;
        }

        // Yeni metin: anlık menü geçişlerinde boşuna çeviri atmamak için 2 ardışık kontrolde doğrula.
        if (_candidate != null && SameText(text, _candidate))
        {
            _candidate = null;
            await TranslateAndShowAsync(text, ct);
        }
        else
        {
            _candidate = text;
        }
    }

    private async Task TranslateAndShowAsync(string text, CancellationToken ct)
    {
        if (_pipeline.TryGetCached(text, out var cached))
        {
            _lastSource = text;
            _shown = true;
            _ = _dispatcher.BeginInvoke(() => _window.ShowText(cached));
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(6));
        var (tr, _) = await _translator.TranslateAsync(text, linked.Token);
        _pipeline.PutCached(text, tr);
        _lastSource = text;
        _shown = true;
        _ = _dispatcher.BeginInvoke(() => _window.ShowText(tr));
    }

    public static bool SameText(string a, string b)
    {
        if (ExtractDigits(a) != ExtractDigits(b)) return false;
        return Pipeline.Similarity(NormalizeKey(a), NormalizeKey(b)) >= 0.82;
    }

    private static string NormalizeKey(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.ToLowerInvariant())
            if (char.IsLetterOrDigit(c) || c == ' ') sb.Append(c);
            else if (c is '\n' or '\r' or '\t') sb.Append(' ');
        return sb.ToString().Trim();
    }

    private static string ExtractDigits(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
            if (char.IsDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop.Wait(500); } catch { }
        _raw?.Dispose();
        _cts.Dispose();
        _dispatcher.BeginInvoke(() =>
        {
            try { _window.Close(); } catch { }
        });
    }
}
