using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Ocr;

namespace MyLang;

/// <summary>Koyu temalı ayarlar ve oyun profilleri arayüzü.</summary>
internal sealed class SettingsWindow : Window
{
    private static readonly Brush BgWindow = Frozen(18, 22, 31);
    private static readonly Brush BgHeader = Frozen(13, 16, 24);
    private static readonly Brush BgCard = Frozen(26, 32, 45);
    private static readonly Brush BgInput = Frozen(16, 20, 29);
    private static readonly Brush BgButton = Frozen(36, 44, 60);
    private static readonly Brush BgAccent = Frozen(22, 130, 108);
    private static readonly Brush BgDanger = Frozen(125, 42, 48);
    private static readonly Brush BorderSubtle = Frozen(48, 58, 78);
    private static readonly Brush BorderAccent = Frozen(40, 220, 170);
    private static readonly Brush TextPrimary = Frozen(242, 246, 252);
    private static readonly Brush TextMuted = Frozen(148, 160, 178);
    private static readonly Brush TextWarn = Frozen(255, 209, 102);

    private readonly AppController _ctrl;
    private readonly AppSettings _s;
    private readonly TranslationService _translator;
    private readonly Pipeline _pipeline;

    private bool _updating;
    private int _activeTab;

    public bool AllowClose { get; set; }

    // Üst bar
    private readonly TextBlock _activeBadge;
    private readonly Button _toggleRunBtn;
    private readonly Button[] _tabButtons = new Button[3];
    private readonly UIElement[] _tabPanels = new UIElement[3];

    // Sekme 1: Profiller
    private readonly ListBox _profileList;
    private readonly TextBox _profileNameBox;
    private readonly Button _renameBtn;
    private readonly Button _deleteBtn;
    private readonly TextBlock _regionInfo;
    private readonly Button _showRegionsBtn;
    private readonly StackPanel _pinnedListPanel;
    private readonly Button _clearPinsBtn;
    private readonly TextBox _processBox;
    private readonly Button[] _filterBtns = new Button[3];
    private readonly Slider _brightSlider;
    private readonly TextBlock _brightValue;
    private readonly Panel _brightRow;
    private readonly Button[] _placeBtns = new Button[3];
    private readonly Slider _fontSlider;
    private readonly TextBlock _fontValue;
    private readonly Slider _opacitySlider;
    private readonly TextBlock _opacityValue;
    private readonly CheckBox _statsCheck;

    // Sekme 2: Çeviri & Hız
    private readonly Button[] _engineBtns = new Button[4];
    private readonly Border _cooldownBanner;
    private readonly TextBlock _cooldownText;
    private readonly TextBox _deepLBox;
    private readonly WrapPanel _ocrLangPanel;
    private readonly WrapPanel _srcLangPanel;
    private readonly WrapPanel _tgtLangPanel;
    private readonly Slider _intervalSlider;
    private readonly TextBlock _intervalValue;
    private readonly Slider _debounceSlider;
    private readonly TextBlock _debounceValue;
    private readonly Slider _simSlider;
    private readonly TextBlock _simValue;
    private readonly Slider _cooldownSlider;
    private readonly TextBlock _cooldownValue;
    private readonly TextBlock _cacheInfo;

    // Sekme 3: Kısayollar & Fare
    private readonly Button[] _mouseBtns = new Button[3];
    private readonly Button[] _regionsHkBtns = new Button[4];

    // Alt güncelleme çubuğu
    private readonly TextBlock _updateStatus;
    private readonly Button _updateBtn;

    private static readonly (string code, string label)[] SourceLangs =
    [
        ("auto", "Otomatik"), ("en", "İngilizce"), ("de", "Almanca"),
        ("fr", "Fransızca"), ("es", "İspanyolca"), ("ja", "Japonca"), ("ru", "Rusça"),
    ];
    private static readonly (string code, string label)[] TargetLangs =
    [
        ("tr", "Türkçe"), ("en", "İngilizce"),
    ];

    public SettingsWindow(AppController ctrl, AppSettings settings, TranslationService translator, Pipeline pipeline)
    {
        _ctrl = ctrl;
        _s = settings;
        _translator = translator;
        _pipeline = pipeline;

        Title = "MyLang — Ayarlar";
        Width = 780;
        Height = 610;
        MinWidth = 700;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = BgWindow;
        Foreground = TextPrimary;
        FontFamily = new FontFamily("Segoe UI");

        ApplyDarkThemeResources();

        var appIcon = LoadAppIcon();
        if (appIcon != null) Icon = appIcon;

        // --- Üst başlık ve sekme çubuğu ---
        UIElement brandIcon;
        if (appIcon != null)
        {
            var img = new Image { Source = appIcon, Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            brandIcon = img;
        }
        else
        {
            brandIcon = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15),
                Background = BgAccent, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "TR", Foreground = Brushes.White, FontWeight = FontWeights.Bold,
                    FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }
        _activeBadge = new TextBlock { Foreground = BorderAccent, FontSize = 11.5 };
        var titleStack = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock { Text = "MyLang", Foreground = TextPrimary, FontSize = 15, FontWeight = FontWeights.SemiBold });
        titleStack.Children.Add(_activeBadge);

        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        brand.Children.Add(brandIcon);
        brand.Children.Add(titleStack);

        var tabBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _toggleRunBtn = MakeButton("▶ Başlat (F2)", (_, _) => _ctrl.TogglePauseFromUi(), accent: true, padX: 12, padY: 6);
        _toggleRunBtn.ToolTip = "Çeviriyi başlat veya duraklat (Ctrl+Shift+F2)";
        tabBar.Children.Add(_toggleRunBtn);

        string[] tabNames = ["Oyun Profilleri", "Çeviri & Hız", "Kısayollar & Fare"];
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            var b = MakeButton(tabNames[i], (_, _) => SelectTab(idx), padX: 12, padY: 6);
            b.Margin = new Thickness(6, 0, 0, 0);
            _tabButtons[i] = b;
            tabBar.Children.Add(b);
        }

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.Children.Add(brand);
        Grid.SetColumn(tabBar, 1);
        headerGrid.Children.Add(tabBar);

        var header = new Border
        {
            Background = BgHeader, BorderBrush = BorderSubtle, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 12, 18, 12), Child = headerGrid,
        };

        // ============================================================ SEKME 1: OYUN PROFİLLERİ
        _profileList = new ListBox
        {
            Background = BgInput, Foreground = TextPrimary, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
        };
        _profileList.SelectionChanged += (_, _) =>
        {
            if (_updating) return;
            if (_profileList.SelectedItem is ListBoxItem { Tag: string name })
            {
                _ctrl.SwitchProfile(name);
                RefreshView();
            }
        };

        _profileNameBox = MakeTextBox("Oyun adı (ör. Hogwarts Legacy)");
        var addBtn = MakeButton("+ Ekle", (_, _) => AddProfile(), accent: true, padX: 10);
        addBtn.Margin = new Thickness(6, 0, 0, 0);
        var addRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addRow.Children.Add(_profileNameBox);
        Grid.SetColumn(addBtn, 1);
        addRow.Children.Add(addBtn);

        _renameBtn = MakeButton("Adını Değiştir", (_, _) => RenameProfile(), padX: 8);
        _deleteBtn = MakeButton("Sil", (_, _) => DeleteProfile(), danger: true, padX: 12);
        _deleteBtn.Margin = new Thickness(6, 0, 0, 0);
        var profActionRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        profActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        profActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        profActionRow.Children.Add(_renameBtn);
        Grid.SetColumn(_deleteBtn, 1);
        profActionRow.Children.Add(_deleteBtn);

        var leftGrid = new Grid();
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var leftTitle = SectionLabel("OYUN PROFİLLERİ");
        leftTitle.Margin = new Thickness(0, 0, 0, 8);
        leftGrid.Children.Add(leftTitle);
        Grid.SetRow(_profileList, 1); leftGrid.Children.Add(_profileList);
        Grid.SetRow(addRow, 2); leftGrid.Children.Add(addRow);
        Grid.SetRow(profActionRow, 3); leftGrid.Children.Add(profActionRow);

        var leftCard = new Border
        {
            Background = BgCard, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 12, 0), Child = leftGrid,
        };

        // Sağ sütun: seçili profilin bölgeleri ve görünümü
        var rightStack = new StackPanel();

        // Kart 1: Altyazı & Sabit Kutular
        var regionsContent = new StackPanel();
        _showRegionsBtn = MakeButton("Tüm İşaretli Alanları Göster", (_, _) => OpenRegionEditorFromSettings(), accent: true, padX: 14, padY: 7);
        _showRegionsBtn.FontWeight = FontWeights.SemiBold;
        _showRegionsBtn.Margin = new Thickness(0, 0, 0, 12);
        regionsContent.Children.Add(_showRegionsBtn);

        _regionInfo = new TextBlock { Foreground = TextMuted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var selectRegionBtn = MakeButton("Alanı Seç (F1)", (_, _) => PickSubtitleRegion(), accent: true);
        var clearRegionBtn = MakeButton("Temizle", (_, _) =>
        {
            _s.Region = null;
            _s.Save();
            _ctrl.NotifySettingsChanged(resetPipeline: true);
            RefreshView();
        });
        clearRegionBtn.Margin = new Thickness(6, 0, 0, 0);

        var subRow = new DockPanel { Margin = new Thickness(0, 4, 0, 12) };
        DockPanel.SetDock(clearRegionBtn, Dock.Right);
        DockPanel.SetDock(selectRegionBtn, Dock.Right);
        subRow.Children.Add(clearRegionBtn);
        subRow.Children.Add(selectRegionBtn);
        subRow.Children.Add(_regionInfo);
        regionsContent.Children.Add(FieldTitle("Altyazı Alanı"));
        regionsContent.Children.Add(subRow);

        regionsContent.Children.Add(Divider());
        regionsContent.Children.Add(FieldTitle("Sabit Kutular (Görev, HUD vb.)"));
        regionsContent.Children.Add(MutedNote("Bu profile geçince bu kutular otomatik izlenir; oyun içinde 'Sabitle' dediklerin de buraya kaydolur."));

        _pinnedListPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 8) };
        regionsContent.Children.Add(_pinnedListPanel);

        var addPinBtn = MakeButton("+ Sabit Kutu Çiz", (_, _) => AddPinnedRegionFromSettings(), accent: true);
        _clearPinsBtn = MakeButton("Hepsini Kaldır", (_, _) =>
        {
            _ctrl.ClearPins();
            RefreshView();
        }, danger: true);
        _clearPinsBtn.Margin = new Thickness(8, 0, 0, 0);
        var pinBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 12) };
        pinBtnRow.Children.Add(addPinBtn);
        pinBtnRow.Children.Add(_clearPinsBtn);
        regionsContent.Children.Add(pinBtnRow);

        regionsContent.Children.Add(Divider());
        regionsContent.Children.Add(FieldTitle("Otomatik Profil Geçişi (İsteğe bağlı)"));
        regionsContent.Children.Add(MutedNote("Oyun penceresi öne gelince bu profile otomatik geçer. Boş bırakırsan profili kendin seçersin."));

        _processBox = MakeTextBox("örn. HogwartsLegacy");
        _processBox.LostFocus += (_, _) => SaveProcessName();
        _processBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) SaveProcessName(); };
        var pickProcBtn = MakeButton("Açık Oyundan Seç ▾", (s, _) => ShowRunningProcessesMenu((Button)s));
        pickProcBtn.Margin = new Thickness(6, 0, 0, 0);
        var clearProcBtn = MakeButton("Temizle", (_, _) =>
        {
            _processBox.Text = "";
            SaveProcessName();
        });
        clearProcBtn.Margin = new Thickness(6, 0, 0, 0);

        var procRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        procRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        procRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        procRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        procRow.Children.Add(_processBox);
        Grid.SetColumn(pickProcBtn, 1); procRow.Children.Add(pickProcBtn);
        Grid.SetColumn(clearProcBtn, 2); procRow.Children.Add(clearProcBtn);
        regionsContent.Children.Add(procRow);

        rightStack.Children.Add(Card("SEÇİLİ PROFİLİN BÖLGELERİ", regionsContent));

        // Kart 2: Görünüm & Filtre (profile özel)
        var styleContent = new StackPanel();
        styleContent.Children.Add(FieldTitle("Görüntü Filtresi"));
        var filterRow = new WrapPanel { Margin = new Thickness(0, 5, 0, 10) };
        (PreprocessMode mode, string label)[] filters =
        [
            (PreprocessMode.BrightText, "Parlak yazı ayıkla"),
            (PreprocessMode.Gray, "Gri tonlama"),
            (PreprocessMode.None, "Yok (renkli)"),
        ];
        for (int i = 0; i < 3; i++)
        {
            var m = filters[i].mode;
            var b = MakeButton(filters[i].label, (_, _) =>
            {
                _ctrl.SetFilterFromUi(m);
                RefreshView();
            });
            b.Margin = new Thickness(0, 0, 6, 4);
            _filterBtns[i] = b;
            filterRow.Children.Add(b);
        }
        styleContent.Children.Add(filterRow);

        (_brightRow, _brightSlider, _brightValue) = MakeSliderRow("Parlaklık Eşiği", 100, 230, 5, v =>
        {
            _s.BrightThreshold = (int)v;
            _brightValue!.Text = _s.BrightThreshold.ToString();
            _s.Save();
            _ctrl.NotifySettingsChanged(resetPipeline: true);
        });
        styleContent.Children.Add(_brightRow);

        styleContent.Children.Add(FieldTitle("Çeviri Konumu", topMargin: 8));
        var placeRow = new WrapPanel { Margin = new Thickness(0, 5, 0, 10) };
        (OverlayPlacement pl, string label)[] places =
        [
            (OverlayPlacement.Cover, "Altyazının üzerine"),
            (OverlayPlacement.Above, "Altyazının üstüne"),
            (OverlayPlacement.Below, "Altyazının altına"),
        ];
        for (int i = 0; i < 3; i++)
        {
            var pl = places[i].pl;
            var b = MakeButton(places[i].label, (_, _) =>
            {
                _s.Placement = pl;
                _s.Save();
                _ctrl.NotifySettingsChanged(reposition: true);
                RefreshView();
            });
            b.Margin = new Thickness(0, 0, 6, 4);
            _placeBtns[i] = b;
            placeRow.Children.Add(b);
        }
        styleContent.Children.Add(placeRow);

        (var fontRow, _fontSlider, _fontValue) = MakeSliderRow("Yazı Boyutu", 14, 48, 1, v =>
        {
            _s.FontSize = Math.Round(v);
            _fontValue!.Text = $"{_s.FontSize:0} px";
            _s.Save();
            _ctrl.NotifySettingsChanged(applyStyle: true);
        });
        styleContent.Children.Add(fontRow);

        (var opRow, _opacitySlider, _opacityValue) = MakeSliderRow("Arka Plan Saydamlığı", 0, 100, 5, v =>
        {
            _s.BackgroundOpacity = Math.Round(v) / 100.0;
            _opacityValue!.Text = $"%{v:0}";
            _s.Save();
            _ctrl.NotifySettingsChanged(applyStyle: true);
        });
        styleContent.Children.Add(opRow);

        _statsCheck = new CheckBox
        {
            Content = "Çeviri altında gecikme bilgisini göster (OCR / motor ms)",
            Foreground = TextPrimary, Margin = new Thickness(0, 8, 0, 0),
        };
        _statsCheck.Checked += (_, _) => OnStatsChanged(true);
        _statsCheck.Unchecked += (_, _) => OnStatsChanged(false);
        styleContent.Children.Add(_statsCheck);

        rightStack.Children.Add(Card("BU PROFİLE ÖZEL FİLTRE VE GÖRÜNÜM", styleContent, topMargin: 12));

        var rightScroll = new ScrollViewer { Content = rightStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var tab1Grid = new Grid { Margin = new Thickness(16, 14, 16, 14) };
        tab1Grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        tab1Grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tab1Grid.Children.Add(leftCard);
        Grid.SetColumn(rightScroll, 1);
        tab1Grid.Children.Add(rightScroll);
        _tabPanels[0] = tab1Grid;

        // ============================================================ SEKME 2: ÇEVİRİ & HIZ
        var tab2Stack = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };

        // Kart 1: Motor
        var engContent = new StackPanel();
        engContent.Children.Add(FieldTitle("Aktif Profilin Çeviri Motoru"));
        var engRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 8) };
        (string id, string label)[] engines =
        [
            ("Google", "Google (Ücretsiz, Hızlı)"),
            ("MyMemory", "MyMemory (Ücretsiz, Yedek)"),
            ("Bing", "Bing (Yedek)"),
            ("DeepL", "DeepL (API Anahtarı ile)"),
        ];
        for (int i = 0; i < 4; i++)
        {
            string id = engines[i].id;
            var b = MakeButton(engines[i].label, (_, _) =>
            {
                _ctrl.SetEngineFromUi(id);
                RefreshView();
            });
            b.Margin = new Thickness(0, 0, 8, 4);
            _engineBtns[i] = b;
            engRow.Children.Add(b);
        }
        engContent.Children.Add(engRow);

        _cooldownText = new TextBlock { Foreground = TextWarn, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var resetCoolBtn = MakeButton("Soğumayı Sıfırla", (_, _) =>
        {
            _translator.ClearCooldown("Google");
            _translator.ClearCooldown("MyMemory");
            _translator.ClearCooldown("Bing");
            _ctrl.NotifySettingsChanged(resetPipeline: true);
            RefreshView();
        });
        var coolDock = new DockPanel();
        DockPanel.SetDock(resetCoolBtn, Dock.Right);
        coolDock.Children.Add(resetCoolBtn);
        coolDock.Children.Add(_cooldownText);
        _cooldownBanner = new Border
        {
            Background = Frozen(50, 40, 18), BorderBrush = TextWarn, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 2, 0, 10), Child = coolDock, Visibility = Visibility.Collapsed,
        };
        engContent.Children.Add(_cooldownBanner);

        engContent.Children.Add(FieldTitle("DeepL API Anahtarı (İsteğe bağlı)", topMargin: 4));
        _deepLBox = MakeTextBox("xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx:fx");
        _deepLBox.Margin = new Thickness(0, 5, 0, 0);
        _deepLBox.LostFocus += (_, _) =>
        {
            _s.DeepLApiKey = _deepLBox.Text.Trim();
            _s.Save();
            RefreshView();
        };
        engContent.Children.Add(_deepLBox);
        tab2Stack.Children.Add(Card("ÇEVİRİ MOTORU", engContent));

        // Kart 2: Diller
        var langContent = new StackPanel();
        langContent.Children.Add(FieldTitle("OCR Okuma Dili (Windows'ta yüklü diller)"));
        _ocrLangPanel = new WrapPanel { Margin = new Thickness(0, 5, 0, 10) };
        langContent.Children.Add(_ocrLangPanel);

        langContent.Children.Add(FieldTitle("Kaynak Dil"));
        _srcLangPanel = new WrapPanel { Margin = new Thickness(0, 5, 0, 10) };
        langContent.Children.Add(_srcLangPanel);

        langContent.Children.Add(FieldTitle("Hedef Dil"));
        _tgtLangPanel = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        langContent.Children.Add(_tgtLangPanel);
        tab2Stack.Children.Add(Card("DİLLER (GENEL)", langContent, topMargin: 12));

        // Kart 3: Hız & Önbellek
        var perfContent = new StackPanel();
        (var intRow, _intervalSlider, _intervalValue) = MakeSliderRow("Ekran Tarama Aralığı", 100, 500, 25, v =>
        {
            _s.IntervalMs = (int)Math.Round(v);
            _intervalValue!.Text = $"{_s.IntervalMs} ms";
            _s.Save();
        });
        perfContent.Children.Add(intRow);

        (var debRow, _debounceSlider, _debounceValue) = MakeSliderRow("Sabitlenme Bekleme (429 koruma)", 0, 400, 50, v =>
        {
            _s.DebounceMs = (int)Math.Round(v);
            _debounceValue!.Text = _s.DebounceMs == 0 ? "Kapalı" : $"{_s.DebounceMs} ms";
            _s.Save();
        });
        perfContent.Children.Add(debRow);

        (var simRow, _simSlider, _simValue) = MakeSliderRow("Metin Benzerlik Eşiği", 75, 96, 1, v =>
        {
            _s.SimilarityThreshold = Math.Round(v) / 100.0;
            _simValue!.Text = $"%{v:0}";
            _s.Save();
        });
        perfContent.Children.Add(simRow);

        (var coolRow, _cooldownSlider, _cooldownValue) = MakeSliderRow("429 Soğuma Süresi", 1, 15, 1, v =>
        {
            _s.RateLimitCooldownSeconds = (int)Math.Round(v) * 60;
            _cooldownValue!.Text = $"{v:0} dk";
            _s.Save();
        });
        perfContent.Children.Add(coolRow);

        perfContent.Children.Add(Divider());
        _cacheInfo = new TextBlock { Foreground = TextMuted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var clearCacheBtn = MakeButton("Önbelleği Temizle", (_, _) =>
        {
            _pipeline.ClearCache();
            _pipeline.Reset();
            RefreshView();
        }, danger: true);
        var cacheRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(clearCacheBtn, Dock.Right);
        cacheRow.Children.Add(clearCacheBtn);
        cacheRow.Children.Add(_cacheInfo);
        perfContent.Children.Add(cacheRow);

        tab2Stack.Children.Add(Card("HIZ, KARARLILIK VE ÖNBELLEK", perfContent, topMargin: 12));
        _tabPanels[1] = new ScrollViewer { Content = tab2Stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };

        // ============================================================ SEKME 3: KISAYOLLAR & FARE
        var tab3Stack = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };

        var mouseContent = new StackPanel();
        mouseContent.Children.Add(MutedNote("Harita, dükkân veya mektuplarda tek tuşla ekranı dondurup kutu çiz-çevir başlatır."));
        var mouseRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        (SnipMouseButton mb, string label)[] mouseOpts =
        [
            (SnipMouseButton.Forward, "Ön yan tuş (İleri)"),
            (SnipMouseButton.Back, "Arka yan tuş (Geri)"),
            (SnipMouseButton.None, "Kapalı (sadece Ctrl+Shift+F6)"),
        ];
        for (int i = 0; i < 3; i++)
        {
            var mb = mouseOpts[i].mb;
            var b = MakeButton(mouseOpts[i].label, (_, _) =>
            {
                _s.SnipMouseButton = mb;
                _s.Save();
                RefreshView();
            });
            b.Margin = new Thickness(0, 0, 8, 4);
            _mouseBtns[i] = b;
            mouseRow.Children.Add(b);
        }
        mouseContent.Children.Add(mouseRow);
        tab3Stack.Children.Add(Card("ANLIK KUTU ÇEVİRİ FARE TUŞU", mouseContent));

        var regHkContent = new StackPanel();
        regHkContent.Children.Add(MutedNote("Oyun içindeyken tüm altyazı ve sabit kutuları ekranda gösterip sürükleyerek düzenlemek veya silmek için isteğe bağlı kısayol."));
        var regHkRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        (string code, string label)[] regHkOpts =
        [
            ("", "Kapalı (sadece arayüzden)"),
            ("F8", "Ctrl + Shift + F8"),
            ("F9", "Ctrl + Shift + F9"),
            ("F10", "Ctrl + Shift + F10"),
        ];
        for (int i = 0; i < 4; i++)
        {
            string code = regHkOpts[i].code;
            var b = MakeButton(regHkOpts[i].label, (_, _) =>
            {
                _s.RegionsOverlayHotkey = code;
                _s.Save();
                _ctrl.UpdateRegionsHotkey();
                RefreshView();
            });
            b.Margin = new Thickness(0, 0, 8, 4);
            _regionsHkBtns[i] = b;
            regHkRow.Children.Add(b);
        }
        regHkContent.Children.Add(regHkRow);
        tab3Stack.Children.Add(Card("TÜM İŞARETLİ ALANLARI GÖSTER KISAYOLU (İSTEĞE BAĞLI)", regHkContent, topMargin: 12));

        var keysContent = new StackPanel();
        (string key, string desc)[] shortcuts =
        [
            ("Ctrl + Shift + F1", "Aktif profilin altyazı alanını seç"),
            ("Ctrl + Shift + F2", "Çeviriyi başlat / duraklat (altyazı + sabit kutular)"),
            ("Ctrl + Shift + F3", "Tüm çevirileri gizle / göster"),
            ("Ctrl + Shift + F4", "Çeviri motorunu değiştir (Google → Bing → DeepL)"),
            ("Ctrl + Shift + F5", "Görüntü filtresini değiştir"),
            ("Fare yan tuşu / Ctrl + Shift + F6", "Anlık kutu çiz-çevir (ekran donar)"),
            ("P (anlık kart açıkken)", "Çevrilen kutuyu bu profile sabitle"),
            ("Ctrl + Shift + F7", "Aktif profildeki sabit kutuları kapat"),
        ];
        foreach (var (k, d) in shortcuts)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var keyPill = new Border
            {
                Background = BgInput, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = k, Foreground = BorderAccent, FontSize = 12, FontWeight = FontWeights.SemiBold },
            };
            var descTxt = new TextBlock { Text = d, Foreground = TextPrimary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(keyPill);
            Grid.SetColumn(descTxt, 1); row.Children.Add(descTxt);
            keysContent.Children.Add(row);
        }
        tab3Stack.Children.Add(Card("KLAVYE KISAYOLLARI", keysContent, topMargin: 12));

        var fileRow = new WrapPanel();
        var openDirBtn = MakeButton("Ayar Klasörünü Aç", (_, _) => OpenExplorer(AppSettings.Directory));
        var openJsonBtn = MakeButton("settings.json Aç", (_, _) => _ctrl.OpenSettingsJson());
        var openLogBtn = MakeButton("Günlüğü Aç (log.txt)", (_, _) => _ctrl.OpenLogFile());
        openDirBtn.Margin = new Thickness(0, 0, 8, 0);
        openJsonBtn.Margin = new Thickness(0, 0, 8, 0);
        fileRow.Children.Add(openDirBtn);
        fileRow.Children.Add(openJsonBtn);
        fileRow.Children.Add(openLogBtn);
        tab3Stack.Children.Add(Card("DOSYALAR", fileRow, topMargin: 12));
        _tabPanels[2] = new ScrollViewer { Content = tab3Stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };

        // Ana kapsayıcı
        var contentHost = new Grid();
        foreach (var p in _tabPanels) contentHost.Children.Add(p);

        // --- Alt durum ve güncelleme çubuğu ---
        _updateStatus = new TextBlock
        {
            Text = $"MyLang {Updater.CurrentVersionText}",
            Foreground = TextMuted,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var githubBtn = MakeButton("GitHub", (_, _) => OpenUrl(Updater.RepoUrl + "/releases"), padX: 10, padY: 4);
        _updateBtn = MakeButton("Güncellemeleri Kontrol Et", (_, _) => OnUpdateButtonClick(), padX: 12, padY: 4);
        _updateBtn.Margin = new Thickness(8, 0, 0, 0);

        var footerDock = new DockPanel();
        DockPanel.SetDock(_updateBtn, Dock.Right);
        DockPanel.SetDock(githubBtn, Dock.Right);
        footerDock.Children.Add(_updateBtn);
        footerDock.Children.Add(githubBtn);
        footerDock.Children.Add(_updateStatus);

        var footer = new Border
        {
            Background = BgHeader,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 8, 16, 8),
            Child = footerDock,
        };

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(contentHost);
        Content = root;

        SelectTab(0);
        RefreshView();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    // ------------------------------------------------------------ güncelleme

    public void RefreshView()
    {
        _updating = true;
        try
        {
            var active = _s.GetActiveProfile();
            bool paused = _pipeline.Paused;
            _activeBadge.Text = $"{(paused ? "Duraklatıldı" : "Çalışıyor")} · Profil: {active.Name}";
            _activeBadge.Foreground = paused ? TextWarn : BorderAccent;
            _toggleRunBtn.Content = paused ? "▶ Başlat (F2)" : "⏸ Duraklat (F2)";
            _toggleRunBtn.Background = paused ? BgAccent : Frozen(120, 88, 28);
            _toggleRunBtn.BorderBrush = paused ? BorderAccent : TextWarn;

            // Profil listesi
            _profileList.Items.Clear();
            foreach (var p in _s.Profiles)
            {
                var sp = new StackPanel { Margin = new Thickness(4, 4, 4, 4) };
                sp.Children.Add(new TextBlock
                {
                    Text = p.Name, Foreground = TextPrimary, FontWeight = FontWeights.SemiBold, FontSize = 13,
                });
                var sub = new List<string>();
                sub.Add(p.Region != null && !p.Region.IsEmpty ? "Altyazı ✓" : "Altyazı yok");
                if (p.PinnedRegions.Count > 0) sub.Add($"{p.PinnedRegions.Count} sabit");
                if (!string.IsNullOrWhiteSpace(p.ProcessName)) sub.Add(p.ProcessName);
                sp.Children.Add(new TextBlock { Text = string.Join(" · ", sub), Foreground = TextMuted, FontSize = 11 });

                bool isAct = p.Name.Equals(active.Name, StringComparison.OrdinalIgnoreCase);
                var item = new ListBoxItem
                {
                    Content = sp, Tag = p.Name,
                    Background = isAct ? Frozen(24, 62, 58) : Brushes.Transparent,
                    BorderBrush = isAct ? BorderAccent : Brushes.Transparent,
                    BorderThickness = new Thickness(isAct ? 1 : 0),
                    Padding = new Thickness(4, 2, 4, 2),
                    Margin = new Thickness(0, 0, 0, 3),
                };
                _profileList.Items.Add(item);
                if (isAct) _profileList.SelectedItem = item;
            }
            _deleteBtn.IsEnabled = _s.Profiles.Count > 1;
            _renameBtn.IsEnabled = _s.Profiles.Count > 0;

            // Altyazı alanı
            string hkLabel = string.IsNullOrWhiteSpace(_s.RegionsOverlayHotkey) ? "" : $" (Ctrl+Shift+{_s.RegionsOverlayHotkey})";
            _showRegionsBtn.Content = "Tüm İşaretli Alanları Ekranda Göster" + hkLabel;
            _regionInfo.Text = active.Region != null && !active.Region.IsEmpty
                ? $"{active.Region.Width} × {active.Region.Height} px   (X: {active.Region.X}, Y: {active.Region.Y})"
                : "Henüz seçilmedi — oyun açıkken 'Alanı Seç'e bas.";

            // Sabit kutular listesi
            _pinnedListPanel.Children.Clear();
            if (active.PinnedRegions.Count == 0)
            {
                _pinnedListPanel.Children.Add(new TextBlock
                {
                    Text = "Bu profilde kayıtlı sabit kutu yok.", Foreground = TextMuted, FontSize = 12, FontStyle = FontStyles.Italic,
                });
            }
            else
            {
                for (int i = 0; i < active.PinnedRegions.Count; i++)
                {
                    int idx = i;
                    var r = active.PinnedRegions[i];
                    var row = new DockPanel { Margin = new Thickness(0, 2, 0, 4) };
                    var rmBtn = MakeButton("Kaldır", (_, _) =>
                    {
                        _ctrl.RemovePinnedRegionAt(idx);
                        RefreshView();
                    }, danger: true, padX: 8, padY: 3);
                    DockPanel.SetDock(rmBtn, Dock.Right);
                    row.Children.Add(rmBtn);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"#{i + 1}   {r.Width} × {r.Height} px   (X: {r.X}, Y: {r.Y})",
                        Foreground = TextPrimary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
                    });
                    _pinnedListPanel.Children.Add(new Border
                    {
                        Background = BgInput, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 5, 8, 5),
                        Margin = new Thickness(0, 0, 0, 4), Child = row,
                    });
                }
            }
            _clearPinsBtn.IsEnabled = active.PinnedRegions.Count > 0;

            // İşlem adı
            if (!_processBox.IsFocused) _processBox.Text = active.ProcessName ?? "";

            // Filtre & görünüm
            SetPillSelected(_filterBtns[0], _s.Preprocess == PreprocessMode.BrightText);
            SetPillSelected(_filterBtns[1], _s.Preprocess == PreprocessMode.Gray);
            SetPillSelected(_filterBtns[2], _s.Preprocess == PreprocessMode.None);
            _brightSlider.Value = Math.Clamp(_s.BrightThreshold, 100, 230);
            _brightValue.Text = _s.BrightThreshold.ToString();
            _brightRow.Opacity = _s.Preprocess == PreprocessMode.BrightText ? 1.0 : 0.45;
            _brightSlider.IsEnabled = _s.Preprocess == PreprocessMode.BrightText;

            SetPillSelected(_placeBtns[0], _s.Placement == OverlayPlacement.Cover);
            SetPillSelected(_placeBtns[1], _s.Placement == OverlayPlacement.Above);
            SetPillSelected(_placeBtns[2], _s.Placement == OverlayPlacement.Below);

            _fontSlider.Value = Math.Clamp(_s.FontSize, 14, 48);
            _fontValue.Text = $"{_s.FontSize:0} px";
            _opacitySlider.Value = Math.Clamp(_s.BackgroundOpacity * 100, 0, 100);
            _opacityValue.Text = $"%{_s.BackgroundOpacity * 100:0}";
            _statsCheck.IsChecked = _s.ShowStats;

            // Sekme 2: Motor & diller
            SetPillSelected(_engineBtns[0], _s.Engine.Equals("Google", StringComparison.OrdinalIgnoreCase));
            SetPillSelected(_engineBtns[1], _s.Engine.Equals("MyMemory", StringComparison.OrdinalIgnoreCase));
            SetPillSelected(_engineBtns[2], _s.Engine.Equals("Bing", StringComparison.OrdinalIgnoreCase));
            SetPillSelected(_engineBtns[3], _s.Engine.Equals("DeepL", StringComparison.OrdinalIgnoreCase));

            var coolRem = _translator.GetCooldownRemaining(_s.Engine);
            if (coolRem > TimeSpan.Zero)
            {
                _cooldownText.Text = $"{_s.Engine} hız sınırında (429) · ~{Math.Ceiling(coolRem.TotalMinutes):0} dk boyunca yedek motor kullanılıyor.";
                _cooldownBanner.Visibility = Visibility.Visible;
            }
            else _cooldownBanner.Visibility = Visibility.Collapsed;

            if (!_deepLBox.IsFocused) _deepLBox.Text = _s.DeepLApiKey ?? "";

            RebuildOcrLangs();
            RebuildLangPills(_srcLangPanel, SourceLangs, _s.SourceLanguage, code =>
            {
                _s.SourceLanguage = code;
                _s.Save();
                _ctrl.NotifySettingsChanged(resetPipeline: true);
                RefreshView();
            });
            RebuildLangPills(_tgtLangPanel, TargetLangs, _s.TargetLanguage, code =>
            {
                _s.TargetLanguage = code;
                _s.Save();
                _ctrl.NotifySettingsChanged(resetPipeline: true);
                RefreshView();
            });

            _intervalSlider.Value = Math.Clamp(_s.IntervalMs, 100, 500);
            _intervalValue.Text = $"{_s.IntervalMs} ms";
            _debounceSlider.Value = Math.Clamp(_s.DebounceMs, 0, 400);
            _debounceValue.Text = _s.DebounceMs == 0 ? "Kapalı" : $"{_s.DebounceMs} ms";
            _simSlider.Value = Math.Clamp(Math.Round(_s.SimilarityThreshold * 100), 75, 96);
            _simValue.Text = $"%{_s.SimilarityThreshold * 100:0}";
            double coolMins = Math.Clamp(Math.Round(_s.RateLimitCooldownSeconds / 60.0), 1, 15);
            _cooldownSlider.Value = coolMins;
            _cooldownValue.Text = $"{coolMins:0} dk";
            _cacheInfo.Text = $"Önbellekte {_pipeline.CacheCount} çeviri kayıtlı (kalıcı).";

            // Sekme 3: Fare & alanlar kısayolu
            SetPillSelected(_mouseBtns[0], _s.SnipMouseButton == SnipMouseButton.Forward);
            SetPillSelected(_mouseBtns[1], _s.SnipMouseButton == SnipMouseButton.Back);
            SetPillSelected(_mouseBtns[2], _s.SnipMouseButton == SnipMouseButton.None);

            string rhk = (_s.RegionsOverlayHotkey ?? "").Trim().ToUpperInvariant();
            SetPillSelected(_regionsHkBtns[0], rhk.Length == 0);
            SetPillSelected(_regionsHkBtns[1], rhk == "F8");
            SetPillSelected(_regionsHkBtns[2], rhk == "F9");
            SetPillSelected(_regionsHkBtns[3], rhk == "F10");

            RefreshUpdateBar();
        }
        finally { _updating = false; }
    }

    public void RefreshUpdateBar()
    {
        string cur = Updater.CurrentVersionText;
        if (_ctrl.IsDownloadingUpdate)
        {
            _updateStatus.Text = $"MyLang {cur} · Güncelleme indiriliyor... %{_ctrl.DownloadPercent}";
            _updateStatus.Foreground = BorderAccent;
            _updateBtn.Content = $"İndiriliyor... %{_ctrl.DownloadPercent}";
            _updateBtn.IsEnabled = false;
            SetPillSelected(_updateBtn, true);
            return;
        }
        if (_ctrl.IsCheckingUpdate)
        {
            _updateStatus.Text = $"MyLang {cur} · Güncelleme kontrol ediliyor...";
            _updateStatus.Foreground = TextMuted;
            _updateBtn.Content = "Kontrol ediliyor...";
            _updateBtn.IsEnabled = false;
            SetPillSelected(_updateBtn, false);
            return;
        }

        _updateBtn.IsEnabled = true;
        var info = _ctrl.LastUpdateInfo;
        if (info == null)
        {
            _updateStatus.Text = $"MyLang {cur}";
            _updateStatus.Foreground = TextMuted;
            _updateBtn.Content = "Güncellemeleri Kontrol Et";
            SetPillSelected(_updateBtn, false);
        }
        else if (!string.IsNullOrEmpty(info.Error))
        {
            _updateStatus.Text = $"MyLang {cur} · Kontrol edilemedi ({info.Error})";
            _updateStatus.Foreground = TextWarn;
            _updateBtn.Content = "Tekrar Kontrol Et";
            SetPillSelected(_updateBtn, false);
        }
        else if (info.HasUpdate)
        {
            _updateStatus.Text = $"MyLang {cur} · Yeni sürüm hazır: {info.LatestVersionText}!";
            _updateStatus.Foreground = BorderAccent;
            _updateBtn.Content = $"İndir ve Güncelle ({info.LatestVersionText})";
            SetPillSelected(_updateBtn, true);
        }
        else
        {
            _updateStatus.Text = $"MyLang {cur} · Güncel ✓";
            _updateStatus.Foreground = TextMuted;
            _updateBtn.Content = "Güncellemeleri Kontrol Et";
            SetPillSelected(_updateBtn, false);
        }
    }

    private void OnUpdateButtonClick()
    {
        var info = _ctrl.LastUpdateInfo;
        if (info is { HasUpdate: true })
            _ = _ctrl.InstallUpdateAsync();
        else
            _ = _ctrl.CheckForUpdatesAsync(silent: false);
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    private void RebuildOcrLangs()
    {
        _ocrLangPanel.Children.Clear();
        var langs = OcrEngine.AvailableRecognizerLanguages;
        if (langs.Count == 0)
        {
            _ocrLangPanel.Children.Add(MutedNote("Yüklü Windows OCR dili bulunamadı."));
            return;
        }
        foreach (var l in langs)
        {
            string tag = l.LanguageTag;
            var b = MakeButton($"{l.DisplayName} ({tag})", (_, _) =>
            {
                _s.OcrLanguage = tag;
                _s.Save();
                _pipeline.ReloadOcr();
                RefreshView();
            });
            b.Margin = new Thickness(0, 0, 6, 4);
            SetPillSelected(b, tag.Equals(_s.OcrLanguage, StringComparison.OrdinalIgnoreCase));
            _ocrLangPanel.Children.Add(b);
        }
    }

    private void RebuildLangPills(WrapPanel panel, (string code, string label)[] items, string selected, Action<string> onPick)
    {
        panel.Children.Clear();
        foreach (var (code, label) in items)
        {
            string c = code;
            var b = MakeButton(label, (_, _) => onPick(c));
            b.Margin = new Thickness(0, 0, 6, 4);
            SetPillSelected(b, c.Equals(selected, StringComparison.OrdinalIgnoreCase));
            panel.Children.Add(b);
        }
    }

    // ------------------------------------------------------------ eylemler

    private void SelectTab(int idx)
    {
        _activeTab = idx;
        for (int i = 0; i < 3; i++)
        {
            _tabPanels[i].Visibility = i == idx ? Visibility.Visible : Visibility.Collapsed;
            SetPillSelected(_tabButtons[i], i == idx);
        }
    }

    private void AddProfile()
    {
        string name = _profileNameBox.Text.Trim();
        if (string.IsNullOrEmpty(name)) name = $"Oyun {_s.Profiles.Count + 1}";
        var p = _s.CreateProfile(name);
        _profileNameBox.Text = "";
        _ctrl.SwitchProfile(p.Name);
        RefreshView();
    }

    private void RenameProfile()
    {
        string newName = _profileNameBox.Text.Trim();
        if (string.IsNullOrEmpty(newName))
        {
            _profileNameBox.Text = _s.GetActiveProfile().Name;
            _profileNameBox.Focus();
            _profileNameBox.SelectAll();
            return;
        }
        var active = _s.GetActiveProfile();
        if (_s.Profiles.Any(x => x != active && x.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"'{newName}' adında bir profil zaten var.", "MyLang", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        active.Name = newName;
        _s.ActiveProfile = newName;
        _s.Save();
        _profileNameBox.Text = "";
        _ctrl.NotifyProfileListChanged();
        RefreshView();
    }

    private void DeleteProfile()
    {
        if (_s.Profiles.Count <= 1) return;
        var active = _s.GetActiveProfile();
        var res = MessageBox.Show(this, $"'{active.Name}' profilini silmek istediğine emin misin?",
            "Profili Sil", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (res != MessageBoxResult.Yes) return;

        _s.Profiles.Remove(active);
        _ctrl.SwitchProfile(_s.Profiles[0].Name);
        RefreshView();
    }

    private void PickSubtitleRegion()
    {
        Hide();
        try { _ctrl.SelectRegionFromUi(); }
        finally
        {
            Show();
            Activate();
            RefreshView();
        }
    }

    private void AddPinnedRegionFromSettings()
    {
        Hide();
        try { _ctrl.AddPinnedRegionFromUi(); }
        finally
        {
            Show();
            Activate();
            RefreshView();
        }
    }

    private void OpenRegionEditorFromSettings()
    {
        Hide();
        try { _ctrl.ShowRegionEditor(); }
        finally
        {
            Show();
            Activate();
            RefreshView();
        }
    }

    private void SaveProcessName()
    {
        if (_updating) return;
        var active = _s.GetActiveProfile();
        active.ProcessName = AppSettings.NormalizeProcessName(_processBox.Text);
        _processBox.Text = active.ProcessName;
        _s.Save();
        RefreshView();
    }

    private void ShowRunningProcessesMenu(Button anchor)
    {
        var cm = new ContextMenu { Background = BgCard, Foreground = TextPrimary, BorderBrush = BorderSubtle };
        var procs = Process.GetProcesses()
            .Where(p =>
            {
                try { return p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle); }
                catch { return false; }
            })
            .Select(p =>
            {
                try { return (name: p.ProcessName, title: p.MainWindowTitle); }
                catch { return (name: "", title: ""); }
            })
            .Where(x => x.name.Length > 0
                        && !x.name.Equals("MyLang", StringComparison.OrdinalIgnoreCase)
                        && !x.name.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                        && !x.name.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(x => x.name)
            .ToList();

        if (procs.Count == 0)
        {
            cm.Items.Add(new MenuItem { Header = "Açık pencere bulunamadı", IsEnabled = false, Foreground = TextMuted });
        }
        else
        {
            foreach (var (name, title) in procs)
            {
                string n = name;
                string shortTitle = title.Length > 34 ? title[..34] + "…" : title;
                var mi = new MenuItem { Header = $"{name}   ({shortTitle})", Background = BgCard, Foreground = TextPrimary };
                mi.Click += (_, _) =>
                {
                    _processBox.Text = n;
                    SaveProcessName();
                };
                cm.Items.Add(mi);
            }
        }
        cm.PlacementTarget = anchor;
        cm.IsOpen = true;
    }

    private void OnStatsChanged(bool value)
    {
        if (_updating) return;
        _s.ShowStats = value;
        _s.Save();
        _ctrl.NotifySettingsChanged(applyStyle: true);
    }

    private static void OpenExplorer(string dir)
    {
        try
        {
            System.IO.Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    // ------------------------------------------------------------ UI yardımcıları

    private static BitmapImage? LoadAppIcon()
    {
        try
        {
            using var s = typeof(SettingsWindow).Assembly.GetManifestResourceStream("MyLang.app.png");
            if (s == null) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = s;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private void ApplyDarkThemeResources()
    {
        Resources[SystemColors.HighlightBrushKey] = Frozen(26, 78, 70);
        Resources[SystemColors.HighlightTextBrushKey] = TextPrimary;
        Resources[SystemColors.InactiveSelectionHighlightBrushKey] = Frozen(24, 62, 58);
        Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = TextPrimary;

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

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text, Foreground = BorderAccent, FontSize = 11.5, FontWeight = FontWeights.Bold,
    };

    private static TextBlock FieldTitle(string text, double topMargin = 0) => new()
    {
        Text = text, Foreground = TextPrimary, FontSize = 13, FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, topMargin, 0, 0),
    };

    private static TextBlock MutedNote(string text) => new()
    {
        Text = text, Foreground = TextMuted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
    };

    private static Border Divider() => new()
    {
        Height = 1, Background = BorderSubtle, Margin = new Thickness(0, 6, 0, 10),
    };

    private static Border Card(string title, UIElement body, double topMargin = 0)
    {
        var stack = new StackPanel();
        var lbl = SectionLabel(title);
        lbl.Margin = new Thickness(0, 0, 0, 10);
        stack.Children.Add(lbl);
        stack.Children.Add(body);
        return new Border
        {
            Background = BgCard, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12, 14, 14),
            Margin = new Thickness(0, topMargin, 0, 0), Child = stack,
        };
    }

    private static Button MakeButton(string text, RoutedEventHandler onClick, bool accent = false, bool danger = false, double padX = 11, double padY = 5)
    {
        var b = new Button
        {
            Content = text,
            Foreground = TextPrimary,
            Background = danger ? BgDanger : accent ? BgAccent : BgButton,
            BorderBrush = danger ? Frozen(175, 70, 75) : accent ? BorderAccent : BorderSubtle,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(padX, padY, padX, padY),
            FontSize = 12,
            Cursor = Cursors.Hand,
        };
        b.Click += onClick;
        return b;
    }

    private static void SetPillSelected(Button b, bool selected)
    {
        b.Background = selected ? BgAccent : BgButton;
        b.BorderBrush = selected ? BorderAccent : BorderSubtle;
        b.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private static TextBox MakeTextBox(string tooltip) => new()
    {
        Background = BgInput, Foreground = TextPrimary, CaretBrush = BorderAccent,
        BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
        Padding = new Thickness(8, 5, 8, 5), FontSize = 12.5, ToolTip = tooltip,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private (Panel row, Slider slider, TextBlock val) MakeSliderRow(string label, double min, double max, double step, Action<double> onChanged)
    {
        var lbl = new TextBlock { Text = label, Foreground = TextPrimary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var val = new TextBlock { Foreground = BorderAccent, FontSize = 12.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var sl = new Slider
        {
            Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0),
        };
        sl.ValueChanged += (_, e) => { if (!_updating) onChanged(e.NewValue); };

        var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        g.Children.Add(lbl);
        Grid.SetColumn(sl, 1); g.Children.Add(sl);
        Grid.SetColumn(val, 2); g.Children.Add(val);
        return (g, sl, val);
    }
}
