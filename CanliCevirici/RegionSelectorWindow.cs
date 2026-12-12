using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CanliCevirici;

/// <summary>Tüm ekranı karartır; kullanıcı fareyle altyazı alanını çizer.</summary>
internal sealed class RegionSelectorWindow : Window
{
    private readonly Canvas _canvas = new();
    private readonly Rectangle _rect;
    private Native.POINT _start;
    private bool _dragging;
    private IntPtr _hwnd;

    public RegionRect? Result { get; private set; }

    public RegionSelectorWindow(RegionRect? current, string? customHint = null)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0));
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Cursor = Cursors.Cross;
        Title = customHint ?? "Altyazı alanı seç";
        Left = -10000; Top = -10000; Width = 10; Height = 10;

        _rect = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(40, 220, 170)),
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(40, 40, 220, 170)),
            Visibility = Visibility.Collapsed,
        };
        _canvas.Children.Add(_rect);

        var hint = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(230, 15, 20, 25)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 10, 18, 10),
            Child = new TextBlock
            {
                Foreground = Brushes.White,
                FontSize = 16,
                FontFamily = new FontFamily("Segoe UI"),
                TextAlignment = TextAlignment.Center,
                Text = customHint ?? ("Altyazıların çıktığı alanı fareyle çiz\n" +
                       "İpucu: iki satırlık altyazıyı da kapsayacak kadar yüksek çiz · ESC = iptal"),
            },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 60, 0, 0),
            IsHitTestVisible = false,
        };

        var grid = new Grid();
        grid.Children.Add(_canvas);
        grid.Children.Add(hint);
        Content = grid;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
            int vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
            int vw = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN);
            int vh = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, vx, vy, vw, vh, Native.SWP_SHOWWINDOW);
        };
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            if (current != null && !current.IsEmpty) Draw(current);
        };

        MouseLeftButtonDown += (_, _) =>
        {
            Native.GetCursorPos(out _start);
            _dragging = true;
            CaptureMouse();
        };
        MouseMove += (_, _) =>
        {
            if (!_dragging) return;
            Native.GetCursorPos(out var p);
            Draw(Normalize(_start, p));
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
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) DialogResult = false;
        };
    }

    private static RegionRect Normalize(Native.POINT a, Native.POINT b) => new()
    {
        X = Math.Min(a.X, b.X),
        Y = Math.Min(a.Y, b.Y),
        Width = Math.Abs(a.X - b.X),
        Height = Math.Abs(a.Y - b.Y),
    };

    /// <summary>Fiziksel piksel dikdörtgenini bu pencerenin koordinatlarına çevirip çiz.</summary>
    private void Draw(RegionRect r)
    {
        var tl = PointFromScreen(new Point(r.X, r.Y));
        var br = PointFromScreen(new Point(r.X + r.Width, r.Y + r.Height));
        Canvas.SetLeft(_rect, tl.X);
        Canvas.SetTop(_rect, tl.Y);
        _rect.Width = Math.Max(0, br.X - tl.X);
        _rect.Height = Math.Max(0, br.Y - tl.Y);
        _rect.Visibility = Visibility.Visible;
    }
}
