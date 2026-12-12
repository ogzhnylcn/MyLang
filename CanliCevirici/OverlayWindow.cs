using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CanliCevirici;

/// <summary>Her zaman üstte, odak çalmayan, tıklamaları oyuna geçiren altyazı penceresi.</summary>
internal sealed class OverlayWindow : Window
{
    private readonly AppSettings _s;
    private readonly Border _bubble;
    private readonly TextBlock _text;
    private readonly TextBlock _stats;
    private readonly Border _toast;
    private readonly TextBlock _toastText;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _topmostTimer;
    private IntPtr _hwnd;

    public bool ExcludedFromCapture { get; private set; }
    public bool UserHidden { get; set; }

    public OverlayWindow(AppSettings settings)
    {
        _s = settings;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "CanliCevirici Overlay";
        Left = -10000; Top = -10000; Width = 10; Height = 10;

        _text = new TextBlock
        {
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            FontFamily = new FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold,
        };
        _stats = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(150, 160, 170)),
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0),
        };
        var stack = new StackPanel();
        stack.Children.Add(_text);
        stack.Children.Add(_stats);

        _bubble = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = stack,
            Visibility = Visibility.Collapsed,
        };

        _toastText = new TextBlock { Foreground = Brushes.White, FontSize = 14, FontFamily = new FontFamily("Segoe UI") };
        _toast = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 5, 12, 5),
            Background = new SolidColorBrush(Color.FromArgb(220, 20, 110, 90)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = _toastText,
            Visibility = Visibility.Collapsed,
        };

        var grid = new Grid();
        grid.Children.Add(_bubble);
        grid.Children.Add(_toast);
        Content = grid;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _toastTimer.Tick += (_, _) => { _toast.Visibility = Visibility.Collapsed; _toastTimer.Stop(); };

        // Bazı oyunlar "en üstte" sırasını çalar; düzenli olarak geri al.
        _topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _topmostTimer.Tick += (_, _) => KeepOnTop();

        SourceInitialized += OnSourceInitialized;
        ApplyStyle();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));

        // Kendi çevirimizi tekrar OCR'lamayalım: pencereyi ekran yakalamadan hariç tut.
        ExcludedFromCapture = Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        Logger.Write("Overlay ekran yakalamadan hariç: " + ExcludedFromCapture);
        _topmostTimer.Start();
    }

    public void ApplyStyle()
    {
        _text.FontSize = _s.FontSize;
        byte a = (byte)Math.Clamp(_s.BackgroundOpacity * 255, 0, 255);
        _bubble.Background = new SolidColorBrush(Color.FromArgb(a, 10, 12, 16));
        _stats.Visibility = _s.ShowStats ? Visibility.Visible : Visibility.Collapsed;
        Reposition();
    }

    /// <summary>Overlay'i altyazı alanına göre yerleştir (fiziksel piksel).</summary>
    public void Reposition()
    {
        if (_hwnd == IntPtr.Zero) return;
        var r = _s.Region;
        if (r == null || r.IsEmpty) return;

        var placement = _s.Placement;
        if (placement == OverlayPlacement.Cover && !ExcludedFromCapture) placement = OverlayPlacement.Above;

        int w = Math.Max(r.Width, 500);
        int x = r.X + r.Width / 2 - w / 2;
        int extra = Math.Max(160, r.Height);
        int y, h;
        switch (placement)
        {
            case OverlayPlacement.Below:
                y = r.Bottom; h = extra + 40;
                _bubble.VerticalAlignment = VerticalAlignment.Top;
                _toast.VerticalAlignment = VerticalAlignment.Bottom;
                break;
            case OverlayPlacement.Above:
                h = extra + 40; y = r.Y - h;
                _bubble.VerticalAlignment = VerticalAlignment.Bottom;
                _toast.VerticalAlignment = VerticalAlignment.Top;
                break;
            default: // Cover: altyazının üstüne biner, metin uzunsa yukarı doğru büyür
                h = r.Height + extra; y = r.Bottom - h;
                _bubble.VerticalAlignment = VerticalAlignment.Bottom;
                _toast.VerticalAlignment = VerticalAlignment.Top;
                break;
        }

        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, w, h,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | Native.SWP_NOOWNERZORDER);
    }

    private void KeepOnTop()
    {
        if (_hwnd != IntPtr.Zero && IsVisible)
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    public void ShowTranslation(string? translation, string stats)
    {
        if (string.IsNullOrEmpty(translation) || UserHidden)
        {
            _bubble.Visibility = Visibility.Collapsed;
            return;
        }
        _text.Text = translation;
        _stats.Text = stats;
        _bubble.Visibility = Visibility.Visible;
    }

    public void Toast(string message)
    {
        _toastText.Text = message;
        _toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }
}
