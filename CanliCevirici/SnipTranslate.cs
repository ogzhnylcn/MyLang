using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace CanliCevirici;

/// <summary>Farenin atanmış yan tuşunu (Geri / İleri) oyun veya tarayıcıya geçirmeden yakalar.</summary>
internal sealed class MouseSideButtonHook : IDisposable
{
    private readonly Func<SnipMouseButton> _getButton;
    private readonly Action _onPressed;
    private readonly Native.LowLevelMouseProc _proc; // GC toplamasın diye alanda tutulur
    private IntPtr _hook;
    private long _lastPressTs;

    public bool IsActive => _hook != IntPtr.Zero;

    public MouseSideButtonHook(Func<SnipMouseButton> getButton, Action onPressed)
    {
        _getButton = getButton;
        _onPressed = onPressed;
        _proc = Callback;
        _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Logger.Write("Fare yan tuşu kancası kurulamadı: " + Marshal.GetLastWin32Error());
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg == Native.WM_XBUTTONDOWN || msg == Native.WM_XBUTTONUP)
            {
                int target = (int)_getButton();
                if (target != 0)
                {
                    var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                    int btn = (int)((info.mouseData >> 16) & 0xFFFF);
                    if (btn == target)
                    {
                        if (msg == Native.WM_XBUTTONDOWN)
                        {
                            long now = Stopwatch.GetTimestamp();
                            if (_lastPressTs == 0 || Stopwatch.GetElapsedTime(_lastPressTs, now).TotalMilliseconds >= 200)
                            {
                                _lastPressTs = now;
                                _onPressed();
                            }
                        }
                        return new IntPtr(1); // oyuna / tarayıcıya gitmesin
                    }
                }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}

/// <summary>
/// Ekranı dondurur (hover ipuçları kaybolmaz), dışarıyı karartır ve kullanıcının çizdiği kutuyu döndürür.
/// </summary>
internal sealed class SnipSelectorWindow : Window
{
    private readonly Canvas _canvas = new();
    private readonly Path _dimMask;
    private readonly System.Windows.Shapes.Rectangle _border;
    private readonly Border _hint;
    private Native.POINT _start;
    private bool _dragging;
    private IntPtr _hwnd;

    public RegionRect? Result { get; private set; }

    public SnipSelectorWindow(Bitmap snapshot, int vx, int vy, int vw, int vh)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Cursor = Cursors.Cross;
        Title = "Anlık çeviri alanı seç";
        Left = -10000; Top = -10000; Width = 10; Height = 10;

        var img = new System.Windows.Controls.Image
        {
            Source = ToBitmapSource(snapshot),
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true,
        };

        _dimMask = new Path
        {
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(125, 0, 0, 0)),
            IsHitTestVisible = false,
        };

        _border = new System.Windows.Shapes.Rectangle
        {
            Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 220, 170)),
            StrokeThickness = 2,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _canvas.Children.Add(_border);

        _hint = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(230, 15, 20, 28)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 220, 170)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 42, 0, 0),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 15,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                Text = "Çevirmek istediğin yazıyı fareyle kutu içine al · ESC veya sağ tık = iptal",
            },
        };

        var grid = new Grid();
        grid.Children.Add(img);
        grid.Children.Add(_dimMask);
        grid.Children.Add(_canvas);
        grid.Children.Add(_hint);
        Content = grid;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, vx, vy, vw, vh, Native.SWP_SHOWWINDOW);
        };
        Loaded += (_, _) =>
        {
            UpdateMask(Rect.Empty);
            Native.SetForegroundWindow(_hwnd);
            Activate();
            Focus();
        };

        MouseLeftButtonDown += (_, _) =>
        {
            Native.GetCursorPos(out _start);
            _dragging = true;
            _hint.Visibility = Visibility.Collapsed;
            CaptureMouse();
        };
        MouseMove += (_, _) =>
        {
            if (!_dragging) return;
            Native.GetCursorPos(out var p);
            DrawSelection(Normalize(_start, p));
        };
        MouseLeftButtonUp += (_, _) =>
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            Native.GetCursorPos(out var p);
            var r = Normalize(_start, p);
            if (!r.IsEmpty)
            {
                Result = r;
                DialogResult = true;
            }
            else
            {
                DialogResult = false;
            }
        };
        MouseRightButtonDown += (_, _) => Cancel();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Cancel();
        };
    }

    public void Cancel()
    {
        try
        {
            if (_dragging) { _dragging = false; ReleaseMouseCapture(); }
            if (IsLoaded && DialogResult == null) DialogResult = false;
        }
        catch { /* zaten kapanıyor */ }
    }

    private static RegionRect Normalize(Native.POINT a, Native.POINT b) => new()
    {
        X = Math.Min(a.X, b.X),
        Y = Math.Min(a.Y, b.Y),
        Width = Math.Abs(a.X - b.X),
        Height = Math.Abs(a.Y - b.Y),
    };

    private void DrawSelection(RegionRect r)
    {
        var tl = PointFromScreen(new System.Windows.Point(r.X, r.Y));
        var br = PointFromScreen(new System.Windows.Point(r.X + r.Width, r.Y + r.Height));
        var box = new Rect(tl, br);

        Canvas.SetLeft(_border, box.X);
        Canvas.SetTop(_border, box.Y);
        _border.Width = box.Width;
        _border.Height = box.Height;
        _border.Visibility = Visibility.Visible;

        UpdateMask(box);
    }

    private void UpdateMask(Rect cutout)
    {
        var full = new RectangleGeometry(new Rect(0, 0, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)));
        if (cutout.IsEmpty || cutout.Width < 1 || cutout.Height < 1)
            _dimMask.Data = full;
        else
            _dimMask.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(cutout));
    }

    private static BitmapSource ToBitmapSource(Bitmap bmp)
    {
        IntPtr h = bmp.GetHbitmap();
        try
        {
            var src = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally
        {
            Native.DeleteObject(h);
        }
    }
}

/// <summary>Anlık kutu çevirisinin sonucunu gösteren temiz, kaydırılabilir, tek hareketle kapanan kart.</summary>
internal sealed class SnipPopupWindow : Window
{
    private readonly RegionRect _anchor;
    private readonly Action<RegionRect, string, string>? _onPin;
    private readonly TextBlock _text;
    private readonly TextBlock _stats;
    private readonly Button _copyBtn;
    private readonly Button _pinBtn;
    private readonly long _openedAt = Stopwatch.GetTimestamp();
    private IntPtr _hwnd;
    private string _sourceText = "";
    private string _translation = "";

    public SnipPopupWindow(AppSettings settings, RegionRect anchor, Action<RegionRect, string, string>? onPin = null)
    {
        _anchor = anchor;
        _onPin = onPin;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Anlık Çeviri";

        double fontSize = Math.Clamp(settings.FontSize - 4, 17, 24);
        _text = new TextBlock
        {
            Text = "Okunuyor...",
            Foreground = System.Windows.Media.Brushes.White,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = fontSize,
            FontWeight = FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = fontSize * 1.38,
        };

        var scroll = new ScrollViewer
        {
            Content = _text,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 520,
        };

        _stats = new TextBlock
        {
            Text = "",
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(150, 165, 180)),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _copyBtn = new Button
        {
            Content = "Kopyala",
            FontSize = 11.5,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(10, 0, 0, 0),
            Foreground = System.Windows.Media.Brushes.White,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(32, 42, 54)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(65, 80, 95)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
        };
        _copyBtn.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_translation)) return;
            try
            {
                Clipboard.SetText(_translation);
                _copyBtn.Content = "Kopyalandı";
            }
            catch { }
        };

        _pinBtn = new Button
        {
            Content = "Sabitle",
            ToolTip = "Bu alanı sabitle: yeni görev/metin geldikçe otomatik güncellenir (P)",
            FontSize = 11.5,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(6, 0, 0, 0),
            Foreground = System.Windows.Media.Brushes.White,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(20, 95, 80)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 220, 170)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
        };
        _pinBtn.Click += (_, _) => PinAndClose();

        var hint = new TextBlock
        {
            Text = "ESC / Sağ tık / Yan tuş = Kapat · P = Sabitle",
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(120, 132, 145)),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(14, 0, 0, 0),
        };

        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(_stats, Dock.Left);
        DockPanel.SetDock(_copyBtn, Dock.Left);
        DockPanel.SetDock(_pinBtn, Dock.Left);
        footer.Children.Add(_stats);
        footer.Children.Add(_copyBtn);
        footer.Children.Add(_pinBtn);
        footer.Children.Add(hint);

        var stack = new StackPanel();
        stack.Children.Add(scroll);
        stack.Children.Add(footer);

        var card = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(242, 16, 20, 28)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 220, 170)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14, 18, 12),
            Margin = new Thickness(10),
            MinWidth = 320,
            MaxWidth = 680,
            Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 16, Opacity = 0.55, ShadowDepth = 3 },
        };
        Content = card;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        };
        Loaded += (_, _) =>
        {
            PositionNearAnchor();
            Native.SetForegroundWindow(_hwnd);
            Activate();
            Focus();
        };
        MouseLeftButtonDown += (_, _) =>
        {
            try { DragMove(); } catch { }
        };
        MouseRightButtonDown += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.P && _pinBtn.Visibility == Visibility.Visible) PinAndClose();
        };
        Deactivated += (_, _) =>
        {
            // Açılış anındaki kısa odak geçişinde hemen kapanmasın.
            if (Stopwatch.GetElapsedTime(_openedAt).TotalMilliseconds > 350)
                Close();
        };
    }

    private void PinAndClose()
    {
        if (string.IsNullOrEmpty(_translation) || _onPin == null) return;
        var cb = _onPin;
        var src = _sourceText;
        var tr = _translation;
        Close();
        cb(_anchor, src, tr);
    }

    public void SetResult(string text, string stats, bool canCopy, string sourceText = "")
    {
        _sourceText = canCopy ? sourceText : "";
        _translation = canCopy ? text : "";
        _text.Text = text;
        _stats.Text = stats;
        _copyBtn.Content = "Kopyala";
        _copyBtn.Visibility = canCopy ? Visibility.Visible : Visibility.Collapsed;
        _pinBtn.Visibility = canCopy && _onPin != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateLayout();
        PositionNearAnchor();
    }

    private void PositionNearAnchor()
    {
        var src = PresentationSource.FromVisual(this);
        double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        var screen = System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point(_anchor.X + _anchor.Width / 2, _anchor.Y + _anchor.Height / 2));
        var wa = screen.WorkingArea;

        double waLeft = wa.Left / dpiX;
        double waTop = wa.Top / dpiY;
        double waRight = wa.Right / dpiX;
        double waBottom = wa.Bottom / dpiY;

        double ax = _anchor.X / dpiX;
        double ay = _anchor.Y / dpiY;
        double aw = _anchor.Width / dpiX;
        double ah = _anchor.Height / dpiY;

        double pw = ActualWidth > 10 ? ActualWidth : 420;
        double ph = ActualHeight > 10 ? ActualHeight : 140;

        // Tercihen seçili kutunun tam altına, yer yoksa üstüne yerleştir; ekran sınırlarına kelepçele.
        double left = ax + aw / 2 - pw / 2;
        double top = ay + ah + 6;
        if (top + ph > waBottom - 8)
            top = ay - ph - 6;
        if (top < waTop + 8)
            top = ay + (ah - ph) / 2;

        Left = Math.Clamp(left, waLeft + 8, Math.Max(waLeft + 8, waRight - pw - 8));
        Top = Math.Clamp(top, waTop + 8, Math.Max(waTop + 8, waBottom - ph - 8));
    }
}
