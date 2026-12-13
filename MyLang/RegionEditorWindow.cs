using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MyLang;

/// <summary>
/// Ekrandaki altyazı alanını ve sabit kutuları aynı anda görsel olarak gösterir;
/// sürükleme, kenardan boyutlandırma, yeniden çizme ve silme imkânı verir.
/// </summary>
internal sealed class RegionEditorWindow : Window
{
    private enum Mode { Idle, Moving, Resizing, WaitingDraw, Drawing }

    [Flags]
    private enum Edge { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

    private static readonly Brush SubStroke = Frozen(40, 220, 170);
    private static readonly Brush SubFill = Frozen(40, 220, 170, 38);
    private static readonly Brush SubBadgeBg = Frozen(18, 92, 76, 238);

    private static readonly Brush PinStroke = Frozen(255, 209, 102);
    private static readonly Brush PinFill = Frozen(255, 209, 102, 36);
    private static readonly Brush PinBadgeBg = Frozen(120, 86, 22, 238);

    private static readonly Brush ToolbarBg = Frozen(15, 19, 28, 240);
    private static readonly Brush BtnBg = Frozen(36, 44, 60);
    private static readonly Brush BtnAccent = Frozen(22, 130, 108);
    private static readonly Brush BtnDanger = Frozen(145, 45, 52);
    private static readonly Brush BorderMuted = Frozen(65, 78, 100);

    private readonly string _profileName;
    private readonly RegionRect? _initialSubtitle;
    private readonly List<RegionRect> _initialPins;

    private RegionRect? _subtitle;
    private List<RegionRect> _pins;
    private bool _dirty;

    private readonly Canvas _boxesLayer = new();
    private readonly Canvas _drawLayer = new() { IsHitTestVisible = false };
    private readonly Canvas _uiLayer = new();
    private readonly Rectangle _drawPreview;
    private readonly Border _toolbar;
    private readonly StackPanel _normalBar = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _drawBar = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
    private readonly TextBlock _drawPrompt;
    private readonly Button _drawSubBtn;
    private readonly Button _addPinBtn;
    private readonly Button _revertBtn;

    private IntPtr _hwnd;
    private Mode _mode = Mode.Idle;
    private bool _targetIsSubtitle;
    private int _targetPinIndex = -1; // -1 = yeni sabit kutu
    private Edge _resizeEdge;
    private Native.POINT _dragStart;
    private RegionRect _origRect = new();

    public RegionRect? SubtitleResult => _subtitle?.Clone();
    public List<RegionRect> PinnedResults => _pins.Select(p => p.Clone()).ToList();
    public bool HasChanges => _dirty;

    public RegionEditorWindow(string profileName, RegionRect? subtitle, IEnumerable<RegionRect> pins)
    {
        _profileName = profileName;
        _initialSubtitle = subtitle != null && !subtitle.IsEmpty ? subtitle.Clone() : null;
        _initialPins = pins.Where(p => p != null && !p.IsEmpty).Select(p => p.Clone()).ToList();

        _subtitle = _initialSubtitle?.Clone();
        _pins = _initialPins.Select(p => p.Clone()).ToList();

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Frozen(0, 0, 0, 92);
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "İşaretli Alanlar";
        Left = -10000; Top = -10000; Width = 10; Height = 10;

        InstallButtonStyle();

        // Çizim önizleme dikdörtgeni
        _drawPreview = new Rectangle
        {
            Stroke = SubStroke,
            StrokeThickness = 2.5,
            Fill = SubFill,
            StrokeDashArray = new DoubleCollection { 5, 3 },
            Visibility = Visibility.Collapsed,
        };
        _drawLayer.Children.Add(_drawPreview);

        // Üst araç çubuğu (normal mod)
        var titleLbl = new TextBlock
        {
            Text = $"Profil: {_profileName}",
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 12, 0),
        };
        _drawSubBtn = MakeBtn("Altyazı Çiz", (_, _) => BeginDraw(isSubtitle: true, pinIndex: -1), bg: SubBadgeBg, border: SubStroke);
        _addPinBtn = MakeBtn("+ Sabit Kutu Çiz", (_, _) => BeginDraw(isSubtitle: false, pinIndex: -1), bg: PinBadgeBg, border: PinStroke);
        _addPinBtn.Margin = new Thickness(6, 0, 0, 0);

        _revertBtn = MakeBtn("Geri Al", (_, _) => RevertAll(), bg: BtnBg, border: BorderMuted);
        _revertBtn.Margin = new Thickness(10, 0, 0, 0);

        var doneBtn = MakeBtn("Tamam (ESC)", (_, _) => Finish(), bg: BtnAccent, border: SubStroke);
        doneBtn.Margin = new Thickness(6, 0, 0, 0);

        _normalBar.Children.Add(titleLbl);
        _normalBar.Children.Add(_drawSubBtn);
        _normalBar.Children.Add(_addPinBtn);
        _normalBar.Children.Add(_revertBtn);
        _normalBar.Children.Add(doneBtn);

        // Üst araç çubuğu (çizim modu)
        _drawPrompt = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 12, 0),
        };
        var cancelDrawBtn = MakeBtn("İptal (ESC)", (_, _) => CancelDraw(), bg: BtnDanger, border: Frozen(200, 90, 95));
        _drawBar.Children.Add(_drawPrompt);
        _drawBar.Children.Add(cancelDrawBtn);

        var barHost = new Grid();
        barHost.Children.Add(_normalBar);
        barHost.Children.Add(_drawBar);

        _toolbar = new Border
        {
            Background = ToolbarBg,
            BorderBrush = SubStroke,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8),
            Child = barHost,
        };
        _uiLayer.Children.Add(_toolbar);

        var root = new Grid();
        root.Children.Add(_boxesLayer);
        root.Children.Add(_drawLayer);
        root.Children.Add(_uiLayer);
        Content = root;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
            int vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
            int vw = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN);
            int vh = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, vx, vy, vw, vh, Native.SWP_SHOWWINDOW);
            Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        };
        Loaded += (_, _) =>
        {
            Native.SetForegroundWindow(_hwnd);
            Activate();
            Focus();
            RebuildBoxes();
            PositionToolbar();
        };

        MouseLeftButtonDown += OnWindowMouseDown;
        MouseMove += OnWindowMouseMove;
        MouseLeftButtonUp += OnWindowMouseUp;
        MouseRightButtonDown += (_, _) =>
        {
            if (_mode is Mode.WaitingDraw or Mode.Drawing) CancelDraw();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (_mode is Mode.WaitingDraw or Mode.Drawing) CancelDraw();
                else Finish();
            }
            else if (e.Key == Key.Enter && _mode == Mode.Idle)
            {
                Finish();
            }
        };
    }

    public void Finish()
    {
        try
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (IsLoaded && DialogResult == null) DialogResult = true;
        }
        catch { }
    }

    private void RevertAll()
    {
        _subtitle = _initialSubtitle?.Clone();
        _pins = _initialPins.Select(p => p.Clone()).ToList();
        _dirty = false;
        RebuildBoxes();
        PositionToolbar();
    }

    // ------------------------------------------------------------ kutuları çizme

    private void RebuildBoxes()
    {
        _boxesLayer.Children.Clear();

        if (_subtitle != null && !_subtitle.IsEmpty)
            AddBoxVisual(_subtitle, isSubtitle: true, pinIndex: -1, $"Altyazı ({_subtitle.Width}×{_subtitle.Height})", SubStroke, SubFill, SubBadgeBg);

        for (int i = 0; i < _pins.Count; i++)
        {
            var r = _pins[i];
            AddBoxVisual(r, isSubtitle: false, pinIndex: i, $"Sabit #{i + 1} ({r.Width}×{r.Height})", PinStroke, PinFill, PinBadgeBg);
        }

        _drawSubBtn.Content = _subtitle != null ? "Altyazıyı Yeniden Çiz" : "+ Altyazı Çiz";
        _addPinBtn.IsEnabled = _pins.Count < 4;
        _revertBtn.Visibility = _dirty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddBoxVisual(RegionRect r, bool isSubtitle, int pinIndex, string label, Brush stroke, Brush fill, Brush badgeBg)
    {
        var box = ToCanvasRect(r);
        double w = Math.Max(20, box.Width);
        double h = Math.Max(16, box.Height);

        // Gövde (tut-sürükle ile taşıma)
        var body = new Border
        {
            Width = w,
            Height = h,
            Background = fill,
            BorderBrush = stroke,
            BorderThickness = new Thickness(2.5),
            Cursor = Cursors.SizeAll,
            ToolTip = "Taşımak için sürükle · boyutlandırmak için kenarlardan/köşelerden tut",
        };
        body.MouseLeftButtonDown += (_, e) =>
        {
            if (_mode != Mode.Idle) return;
            e.Handled = true;
            StartMoveOrResize(Mode.Moving, isSubtitle, pinIndex, Edge.None, r);
        };
        Canvas.SetLeft(body, box.X);
        Canvas.SetTop(body, box.Y);
        _boxesLayer.Children.Add(body);

        // 8 boyutlandırma tutamacı (4 köşe + 4 kenar ortası)
        const double g = 10;
        (double cx, double cy, Edge edge, Cursor cur)[] handles =
        [
            (box.X,         box.Y,         Edge.Left | Edge.Top,     Cursors.SizeNWSE),
            (box.X + w / 2, box.Y,         Edge.Top,                 Cursors.SizeNS),
            (box.X + w,     box.Y,         Edge.Right | Edge.Top,    Cursors.SizeNESW),
            (box.X + w,     box.Y + h / 2, Edge.Right,               Cursors.SizeWE),
            (box.X + w,     box.Y + h,     Edge.Right | Edge.Bottom, Cursors.SizeNWSE),
            (box.X + w / 2, box.Y + h,     Edge.Bottom,              Cursors.SizeNS),
            (box.X,         box.Y + h,     Edge.Left | Edge.Bottom,  Cursors.SizeNESW),
            (box.X,         box.Y + h / 2, Edge.Left,                Cursors.SizeWE),
        ];
        foreach (var (cx, cy, edge, cur) in handles)
        {
            var grip = new Border
            {
                Width = g,
                Height = g,
                Background = stroke,
                BorderBrush = Brushes.Black,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Cursor = cur,
            };
            var edgeCopy = edge;
            grip.MouseLeftButtonDown += (_, e) =>
            {
                if (_mode != Mode.Idle) return;
                e.Handled = true;
                StartMoveOrResize(Mode.Resizing, isSubtitle, pinIndex, edgeCopy, r);
            };
            Canvas.SetLeft(grip, cx - g / 2);
            Canvas.SetTop(grip, cy - g / 2);
            _boxesLayer.Children.Add(grip);
        }

        // Üst etiket + Yeniden Çiz + Sil düğmeleri
        var hdrStack = new StackPanel { Orientation = Orientation.Horizontal };
        hdrStack.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = Brushes.White,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 8, 0),
        });

        var redrawBtn = MakeBtn("Yeniden Çiz", (_, _) => BeginDraw(isSubtitle, pinIndex), bg: BtnBg, border: stroke, padX: 7, padY: 2, fontSize: 11);
        var delBtn = MakeBtn("Sil", (_, _) => DeleteTarget(isSubtitle, pinIndex), bg: BtnDanger, border: Frozen(210, 95, 100), padX: 7, padY: 2, fontSize: 11);
        delBtn.Margin = new Thickness(4, 0, 0, 0);
        hdrStack.Children.Add(redrawBtn);
        hdrStack.Children.Add(delBtn);

        var header = new Border
        {
            Background = badgeBg,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 3, 5, 3),
            Child = hdrStack,
        };
        Canvas.SetLeft(header, box.X);
        // Ekranın en tepesindeyse üstten taşmaması için kutunun içine koy.
        double hdrTop = box.Y >= 36 ? box.Y - 30 : box.Y + 6;
        Canvas.SetTop(header, hdrTop);
        _boxesLayer.Children.Add(header);
    }

    private void DeleteTarget(bool isSubtitle, int pinIndex)
    {
        if (isSubtitle)
            _subtitle = null;
        else if (pinIndex >= 0 && pinIndex < _pins.Count)
            _pins.RemoveAt(pinIndex);

        _dirty = true;
        RebuildBoxes();
        PositionToolbar();
    }

    // ------------------------------------------------------------ taşıma / boyutlandırma / çizim

    private void StartMoveOrResize(Mode mode, bool isSubtitle, int pinIndex, Edge edge, RegionRect rect)
    {
        _mode = mode;
        _targetIsSubtitle = isSubtitle;
        _targetPinIndex = pinIndex;
        _resizeEdge = edge;
        _origRect = rect.Clone();
        Native.GetCursorPos(out _dragStart);
        CaptureMouse();
    }

    private void BeginDraw(bool isSubtitle, int pinIndex)
    {
        _mode = Mode.WaitingDraw;
        _targetIsSubtitle = isSubtitle;
        _targetPinIndex = pinIndex;
        Cursor = Cursors.Cross;

        _boxesLayer.Opacity = 0.28;
        _boxesLayer.IsHitTestVisible = false;
        _normalBar.Visibility = Visibility.Collapsed;
        _drawBar.Visibility = Visibility.Visible;

        _drawPrompt.Text = isSubtitle
            ? "Yeni Altyazı alanını fareyle çiz · ESC veya sağ tık = iptal"
            : pinIndex >= 0
                ? $"Sabit #{pinIndex + 1} için yeni alanı fareyle çiz · ESC veya sağ tık = iptal"
                : "Yeni sabit kutuyu fareyle çiz (ör. görev kutusu) · ESC veya sağ tık = iptal";

        _drawPreview.Stroke = isSubtitle ? SubStroke : PinStroke;
        _drawPreview.Fill = isSubtitle ? SubFill : PinFill;
        _drawPreview.Visibility = Visibility.Collapsed;
        PositionToolbar();
    }

    private void CancelDraw()
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        _mode = Mode.Idle;
        Cursor = Cursors.Arrow;
        _boxesLayer.Opacity = 1.0;
        _boxesLayer.IsHitTestVisible = true;
        _drawPreview.Visibility = Visibility.Collapsed;
        _drawBar.Visibility = Visibility.Collapsed;
        _normalBar.Visibility = Visibility.Visible;
        PositionToolbar();
    }

    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_mode != Mode.WaitingDraw) return;
        Native.GetCursorPos(out _dragStart);
        _mode = Mode.Drawing;
        CaptureMouse();
    }

    private void OnWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (_mode == Mode.Idle || _mode == Mode.WaitingDraw) return;

        Native.GetCursorPos(out var cur);
        if (_mode == Mode.Drawing)
        {
            var r = Normalize(_dragStart, cur);
            var box = ToCanvasRect(r);
            Canvas.SetLeft(_drawPreview, box.X);
            Canvas.SetTop(_drawPreview, box.Y);
            _drawPreview.Width = box.Width;
            _drawPreview.Height = box.Height;
            _drawPreview.Visibility = Visibility.Visible;
            return;
        }

        int dx = cur.X - _dragStart.X;
        int dy = cur.Y - _dragStart.Y;
        var target = _targetIsSubtitle
            ? _subtitle
            : (_targetPinIndex >= 0 && _targetPinIndex < _pins.Count ? _pins[_targetPinIndex] : null);
        if (target == null) return;

        if (_mode == Mode.Moving)
        {
            target.X = _origRect.X + dx;
            target.Y = _origRect.Y + dy;
        }
        else if (_mode == Mode.Resizing)
        {
            const int minW = 30, minH = 20;
            int left = _origRect.X;
            int top = _origRect.Y;
            int right = _origRect.X + _origRect.Width;
            int bottom = _origRect.Y + _origRect.Height;

            if (_resizeEdge.HasFlag(Edge.Left)) left = Math.Min(right - minW, left + dx);
            if (_resizeEdge.HasFlag(Edge.Right)) right = Math.Max(left + minW, right + dx);
            if (_resizeEdge.HasFlag(Edge.Top)) top = Math.Min(bottom - minH, top + dy);
            if (_resizeEdge.HasFlag(Edge.Bottom)) bottom = Math.Max(top + minH, bottom + dy);

            target.X = left;
            target.Y = top;
            target.Width = right - left;
            target.Height = bottom - top;
        }

        _dirty = true;
        RebuildBoxes();
    }

    private void OnWindowMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_mode == Mode.Moving || _mode == Mode.Resizing)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            _mode = Mode.Idle;
            PositionToolbar();
            return;
        }

        if (_mode == Mode.Drawing)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            Native.GetCursorPos(out var cur);
            var r = Normalize(_dragStart, cur);
            if (!r.IsEmpty)
            {
                if (_targetIsSubtitle)
                {
                    _subtitle = r;
                }
                else if (_targetPinIndex >= 0 && _targetPinIndex < _pins.Count)
                {
                    _pins[_targetPinIndex] = r;
                }
                else if (_pins.Count < 4)
                {
                    _pins.Add(r);
                }
                _dirty = true;
            }
            CancelDraw();
            RebuildBoxes();
            PositionToolbar();
        }
    }

    // ------------------------------------------------------------ yardımcılar

    private void PositionToolbar()
    {
        _toolbar.UpdateLayout();
        var primary = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                      ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var center = PointFromScreen(new Point(primary.Left + primary.Width / 2.0, primary.Top + 18));
        double w = _toolbar.ActualWidth > 10 ? _toolbar.ActualWidth : 480;
        Canvas.SetLeft(_toolbar, center.X - w / 2.0);
        Canvas.SetTop(_toolbar, center.Y);
    }

    private Rect ToCanvasRect(RegionRect r)
    {
        var tl = PointFromScreen(new Point(r.X, r.Y));
        var br = PointFromScreen(new Point(r.X + r.Width, r.Y + r.Height));
        return new Rect(tl, br);
    }

    private static RegionRect Normalize(Native.POINT a, Native.POINT b) => new()
    {
        X = Math.Min(a.X, b.X),
        Y = Math.Min(a.Y, b.Y),
        Width = Math.Abs(a.X - b.X),
        Height = Math.Abs(a.Y - b.Y),
    };

    private void InstallButtonStyle()
    {
        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border)) { Name = "bd" };
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
        bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.85, "bd"));
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.40, "bd"));
        tpl.Triggers.Add(hover);
        tpl.Triggers.Add(disabled);

        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
        Resources[typeof(Button)] = style;
    }

    private static Button MakeBtn(string text, RoutedEventHandler onClick, Brush bg, Brush border, double padX = 10, double padY = 4, double fontSize = 12)
    {
        var b = new Button
        {
            Content = text,
            Foreground = Brushes.White,
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(padX, padY, padX, padY),
            FontSize = fontSize,
            FontFamily = new FontFamily("Segoe UI"),
            Cursor = Cursors.Hand,
        };
        b.Click += onClick;
        return b;
    }

    private static Brush Frozen(byte r, byte g, byte b, byte a = 255)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}
