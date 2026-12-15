using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Interop;

namespace MyLang;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "--selftest")
            return SelfTest.Run(args.Length >= 2 ? args[1] : "selftest.txt");

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "MyLang_ShowUi");
        using var mutex = new Mutex(true, "MyLang_TekKopya", out bool first);
        if (!first)
        {
            showEvent.Set();
            return 0;
        }

        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Logger.Write("Beklenmeyen hata: " + e.Exception);
            e.Handled = true;
        };
        using var controller = new AppController(app, showEvent);
        app.Startup += (_, _) => controller.Start();
        app.Run();
        return 0;
    }
}

internal sealed class AppController : IDisposable
{
    private const int HK_SELECT = 1, HK_PAUSE = 2, HK_HIDE = 3, HK_ENGINE = 4, HK_FILTER = 5, HK_SNIP = 6, HK_CLEAR_PINS = 7, HK_REGIONS = 8;

    private readonly System.Windows.Application _app;
    private readonly EventWaitHandle _showEvent;
    private readonly AppSettings _s = AppSettings.Load();
    private readonly TranslationService _translator;
    private readonly Pipeline _pipeline;
    private readonly System.Collections.Generic.List<PinnedRegion> _pins = new();
    private RegisteredWaitHandle? _showWait;
    private OverlayWindow? _overlay;
    private SettingsWindow? _settingsWindow;
    private NotifyIcon? _tray;
    private HwndSource? _hotkeyWindow;
    private MouseSideButtonHook? _mouseHook;
    private SnipSelectorWindow? _snipSelector;
    private SnipPopupWindow? _snipPopup;
    private RegionEditorWindow? _regionEditor;
    private CancellationTokenSource? _snipCts;
    private System.Windows.Threading.DispatcherTimer? _autoSwitchTimer;
    private IntPtr _lastFgHwnd;
    private DateTime _lastErrorToast = DateTime.MinValue;
    private bool _selecting;
    private bool _warmedUp;

    public UpdateInfo? LastUpdateInfo { get; private set; }
    public bool IsCheckingUpdate { get; private set; }
    public bool IsDownloadingUpdate { get; private set; }
    public int DownloadPercent { get; private set; }

    public AppController(System.Windows.Application app, EventWaitHandle showEvent)
    {
        _app = app;
        _showEvent = showEvent;
        _translator = new TranslationService(_s);
        _pipeline = new Pipeline(_s, _translator) { Paused = true }; // kullanıcı klavyeden başlatana kadar bekle
    }

    public void Start()
    {
        _overlay = new OverlayWindow(_s);
        _overlay.Show();
        _overlay.Reposition();

        _pipeline.Output += (tr, src, stats) => _app.Dispatcher.BeginInvoke(() => _overlay.ShowTranslation(tr, stats));
        _pipeline.Error += msg => _app.Dispatcher.BeginInvoke(() =>
        {
            if ((DateTime.Now - _lastErrorToast).TotalSeconds < 10) return;
            _lastErrorToast = DateTime.Now;
            bool isLimit = msg.Contains("429") || msg.Contains("403") || msg.Contains("hız sınırı");
            _overlay.Toast(isLimit
                ? "Çeviri motorları geçici hız sınırında – birazdan tekrar dener"
                : "Çeviri hatası – internet bağlantısını kontrol et");
        });
        _translator.Notice += msg => _app.Dispatcher.BeginInvoke(() =>
        {
            _overlay.Toast(msg);
            UpdateTrayText();
            _settingsWindow?.RefreshView();
        });

        CreateTray();
        RegisterHotkeys();
        _mouseHook = new MouseSideButtonHook(() => _s.SnipMouseButton, () => _app.Dispatcher.BeginInvoke(TriggerSnip));
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => _app.Dispatcher.BeginInvoke(ShowSettings), null, -1, false);

        if (!_pipeline.Start())
        {
            System.Windows.MessageBox.Show(
                "Windows OCR motoru başlatılamadı.\n\nAyarlar > Saat ve dil > Dil ve bölge > 'Dil ekle' ile " +
                "English (United States) dilini ekleyip uygulamayı yeniden başlat.",
                "MyLang", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            Exit();
            return;
        }

        var ocr = _pipeline.Ocr!;
        if (ocr.IsFallback)
            _tray!.ShowBalloonTip(8000, "İngilizce OCR paketi yüklü değil",
                $"Şimdilik '{ocr.LanguageTag}' ile okunuyor. Daha iyi sonuç için Windows'a English (United States) dilini ekle.",
                ToolTipIcon.Warning);

        RestoreProfilePins();
        StartAutoSwitchTimer();
        ShowSettings();
        UpdateTrayText();

        // Her açılışta arka planda sessiz güncelleme kontrolü.
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            await _app.Dispatcher.InvokeAsync(() => _ = CheckForUpdatesAsync(silent: true));
        });
    }

    public async Task CheckForUpdatesAsync(bool silent)
    {
        if (IsCheckingUpdate || IsDownloadingUpdate) return;
        IsCheckingUpdate = true;
        _settingsWindow?.RefreshUpdateBar();
        try
        {
            var info = await Updater.CheckAsync();
            LastUpdateInfo = info;
            if (info.HasUpdate)
            {
                Logger.Write($"Yeni sürüm bulundu: {info.LatestVersionText}");
                if (silent && (_settingsWindow == null || !_settingsWindow.IsVisible))
                    _tray?.ShowBalloonTip(7000, $"MyLang {info.LatestVersionText} hazır",
                        "Güncellemek için tepsideki simgeye çift tıklayıp 'İndir ve Güncelle'ye bas.", ToolTipIcon.Info);
            }
        }
        finally
        {
            IsCheckingUpdate = false;
            _settingsWindow?.RefreshUpdateBar();
        }
    }

    public async Task InstallUpdateAsync()
    {
        var info = LastUpdateInfo;
        if (info == null || !info.HasUpdate || IsDownloadingUpdate) return;

        if (string.IsNullOrWhiteSpace(info.DownloadUrl))
        {
            try { Process.Start(new ProcessStartInfo(info.ReleaseUrl) { UseShellExecute = true }); } catch { }
            return;
        }

        IsDownloadingUpdate = true;
        DownloadPercent = 0;
        _settingsWindow?.RefreshUpdateBar();
        try
        {
            var progress = new Progress<int>(pct =>
            {
                DownloadPercent = pct;
                _settingsWindow?.RefreshUpdateBar();
            });
            string installerPath = await Updater.DownloadInstallerAsync(info, progress, CancellationToken.None);
            Process.Start(new ProcessStartInfo(installerPath, "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS")
            {
                UseShellExecute = true,
            });
            Exit();
        }
        catch (Exception ex)
        {
            Logger.Write("Güncelleme indirilemedi: " + ex.Message);
            System.Windows.MessageBox.Show(
                "Güncelleme indirilirken hata oluştu:\n" + ex.Message,
                "MyLang Güncelleme", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
        finally
        {
            IsDownloadingUpdate = false;
            _settingsWindow?.RefreshUpdateBar();
        }
    }

    private void StartAutoSwitchTimer()
    {
        _autoSwitchTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _autoSwitchTimer.Tick += (_, _) => CheckForegroundAutoSwitch();
        _autoSwitchTimer.Start();
    }

    private void CheckForegroundAutoSwitch()
    {
        if (_selecting || !_s.Profiles.Any(p => !string.IsNullOrWhiteSpace(p.ProcessName))) return;
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _lastFgHwnd) return;
        _lastFgHwnd = fg;

        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0) return;

        string procName;
        try { procName = Process.GetProcessById((int)pid).ProcessName; }
        catch { return; }

        var match = _s.Profiles.FirstOrDefault(p =>
            !string.IsNullOrWhiteSpace(p.ProcessName) &&
            AppSettings.NormalizeProcessName(p.ProcessName).Equals(procName, StringComparison.OrdinalIgnoreCase));

        if (match != null && !match.Name.Equals(_s.ActiveProfile, StringComparison.OrdinalIgnoreCase))
            SwitchProfile(match.Name);
    }

    // ---------------------------------------------------------------- ayarlar & profiller

    public void ShowSettings()
    {
        if (_settingsWindow != null)
        {
            if (!_settingsWindow.IsVisible) _settingsWindow.Show();
            if (_settingsWindow.WindowState == System.Windows.WindowState.Minimized)
                _settingsWindow.WindowState = System.Windows.WindowState.Normal;
            _settingsWindow.RefreshView();
            _settingsWindow.Activate();
            var hwnd = new WindowInteropHelper(_settingsWindow).Handle;
            if (hwnd != IntPtr.Zero) Native.SetForegroundWindow(hwnd);
            return;
        }
        _settingsWindow = new SettingsWindow(this, _s, _translator, _pipeline);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public void SwitchProfile(string name)
    {
        _s.SyncToActiveProfile();
        var target = _s.Profiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (target == null) return;

        _s.ApplyProfile(target);
        _s.Save();
        RestoreProfilePins();
        _pipeline.Reset();
        _overlay!.ApplyStyle();
        _overlay.Toast($"Profil: {target.Name}");
        UpdateTrayText();
        _settingsWindow?.RefreshView();
    }

    private void RestoreProfilePins()
    {
        foreach (var p in _pins) p.Dispose();
        _pins.Clear();

        var active = _s.GetActiveProfile();
        foreach (var r in active.PinnedRegions.Take(4))
        {
            if (r == null || r.IsEmpty) continue;
            var pin = new PinnedRegion(r.Clone(), "", "", _s, _pipeline, _translator, _app.Dispatcher);
            pin.SetUserHidden(_overlay!.UserHidden);
            if (_pipeline.Paused) pin.SetPaused(true);
            _pins.Add(pin);
        }
    }

    private void SyncPinsToProfile()
    {
        var active = _s.GetActiveProfile();
        active.PinnedRegions = _pins.Select(p => p.Region.Clone()).ToList();
        _s.Save();
    }

    public void SelectRegionFromUi() => SelectRegion();

    public void ShowRegionEditor()
    {
        if (_regionEditor != null)
        {
            _regionEditor.Finish();
            return;
        }
        if (_selecting) return;

        _selecting = true;
        bool wasPaused = _pipeline.Paused;
        _pipeline.Paused = true;
        _overlay!.ShowTranslation(null, "");
        foreach (var p in _pins) p.SetPaused(true);

        bool changed = false;
        RegionRect? newSub = null;
        System.Collections.Generic.List<RegionRect>? newPins = null;
        try
        {
            _regionEditor = new RegionEditorWindow(_s.ActiveProfile, _s.Region, _pins.Select(p => p.Region));
            _regionEditor.ShowDialog();
            if (_regionEditor.HasChanges)
            {
                changed = true;
                newSub = _regionEditor.SubtitleResult;
                newPins = _regionEditor.PinnedResults;
            }
        }
        finally
        {
            _regionEditor = null;
            _selecting = false;
        }

        if (changed && newPins != null)
        {
            _s.Region = newSub;
            _s.GetActiveProfile().PinnedRegions = newPins;
            _s.Save();
            RestoreProfilePins();
            _pipeline.Reset();
            _overlay.ApplyStyle();
            _overlay.Toast("Alanlar güncellendi");
            _settingsWindow?.RefreshView();
        }

        _pipeline.Paused = wasPaused;
        foreach (var p in _pins) p.SetPaused(wasPaused);
    }

    public void AddPinnedRegionFromUi()
    {
        if (_selecting) return;
        _selecting = true;
        bool wasPaused = _pipeline.Paused;
        _pipeline.Paused = true;
        _overlay!.ShowTranslation(null, "");
        try
        {
            var dlg = new RegionSelectorWindow(null, "Sabitlemek istediğin kutuyu fareyle çiz (ör. soldaki görev kutusu) · ESC = iptal");
            if (dlg.ShowDialog() == true && dlg.Result != null && !dlg.Result.IsEmpty)
                PinRegion(dlg.Result, "", "");
        }
        finally
        {
            _pipeline.Paused = wasPaused;
            _selecting = false;
        }
    }

    public void RemovePinnedRegionAt(int index)
    {
        if (index < 0 || index >= _pins.Count) return;
        _pins[index].Dispose();
        _pins.RemoveAt(index);
        SyncPinsToProfile();
        _settingsWindow?.RefreshView();
    }

    public void SetEngineFromUi(string name) => SetEngine(name);
    public void SetFilterFromUi(PreprocessMode m) => SetFilter(m);
    public void OpenSettingsJson() => OpenSettingsFile();
    public void OpenLogFile() => OpenFile(Path.Combine(AppSettings.Directory, "log.txt"));
    public void NotifyProfileListChanged() => UpdateTrayText();

    public void NotifySettingsChanged(bool resetPipeline = false, bool applyStyle = false, bool reposition = false)
    {
        if (resetPipeline) _pipeline.Reset();
        if (applyStyle)
        {
            _overlay!.ApplyStyle();
            foreach (var p in _pins) p.ApplyStyle();
        }
        else if (reposition)
        {
            _overlay!.Reposition();
        }
        UpdateTrayText();
    }

    // ---------------------------------------------------------------- eylemler

    private void SelectRegion()
    {
        if (_selecting) return;
        _selecting = true;
        bool wasPaused = _pipeline.Paused;
        _pipeline.Paused = true;
        _overlay!.ShowTranslation(null, "");
        try
        {
            var dlg = new RegionSelectorWindow(_s.Region);
            if (dlg.ShowDialog() == true && dlg.Result != null)
            {
                _s.Region = dlg.Result;
                _s.Save();
                _pipeline.Reset();
                _overlay.Reposition();
                _overlay.Toast("Alan kaydedildi");
                _settingsWindow?.RefreshView();
            }
        }
        finally
        {
            _pipeline.Paused = wasPaused;
            _selecting = false;
        }
    }

    private void TriggerSnip()
    {
        if (_snipPopup != null)
        {
            try { _snipPopup.Close(); } catch { }
            return;
        }
        if (_snipSelector != null)
        {
            _snipSelector.Cancel();
            return;
        }
        if (_selecting || _pipeline.Ocr == null) return;

        _selecting = true;
        bool wasPaused = _pipeline.Paused;
        _pipeline.Paused = true;
        _overlay!.ShowTranslation(null, "");

        Bitmap? snap = null;
        int vx = 0, vy = 0;
        RegionRect? chosen = null;
        try
        {
            (snap, vx, vy, int vw, int vh) = ScreenCapturer.CaptureVirtualScreen();
            _snipSelector = new SnipSelectorWindow(snap, vx, vy, vw, vh);
            if (_snipSelector.ShowDialog() == true)
                chosen = _snipSelector.Result;
        }
        catch (Exception ex)
        {
            Logger.Write("Anlık çeviri başlatılamadı: " + ex.Message);
        }
        finally
        {
            _snipSelector = null;
            _pipeline.Paused = wasPaused;
            _selecting = false;
        }

        if (chosen == null || chosen.IsEmpty || snap == null)
        {
            snap?.Dispose();
            return;
        }

        Frame frame;
        try
        {
            var crop = new Rectangle(chosen.X - vx, chosen.Y - vy, chosen.Width, chosen.Height);
            frame = ScreenCapturer.PrepareCrop(snap, crop, OcrService.MaxDimension);
        }
        finally
        {
            snap.Dispose();
        }

        var popup = new SnipPopupWindow(_s, chosen, PinRegion);
        _snipPopup = popup;
        popup.Closed += (_, _) =>
        {
            _snipCts?.Cancel();
            if (_snipPopup == popup) _snipPopup = null;
        };
        popup.Show();

        _ = RunSnipTranslationAsync(frame, popup);
    }

    private async Task RunSnipTranslationAsync(Frame frame, SnipPopupWindow popup)
    {
        _snipCts?.Cancel();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _snipCts = cts;
        var ct = cts.Token;

        try
        {
            var t0 = Stopwatch.GetTimestamp();
            string raw = await _pipeline.Ocr!.RecognizeParagraphsAsync(frame);
            double ocrMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            string text = CleanParagraphs(raw);

            if (ct.IsCancellationRequested || _snipPopup != popup) return;

            if (!Pipeline.LooksLikeText(text))
            {
                popup.SetResult("Seçili alanda okunabilir metin bulunamadı.", $"OCR {ocrMs:0} ms", canCopy: false);
                return;
            }

            if (_pipeline.TryGetCached(text, out var cached))
            {
                popup.SetResult(cached, $"OCR {ocrMs:0} ms · önbellek", canCopy: true, sourceText: text);
                return;
            }

            popup.SetResult("Çevriliyor...", $"OCR {ocrMs:0} ms", canCopy: false);

            var t1 = Stopwatch.GetTimestamp();
            var (tr, engine) = await _translator.TranslateAsync(text, ct);
            double trMs = Stopwatch.GetElapsedTime(t1).TotalMilliseconds;
            _pipeline.PutCached(text, tr);

            if (ct.IsCancellationRequested || _snipPopup != popup) return;
            popup.SetResult(tr, $"OCR {ocrMs:0} ms · {engine} {trMs:0} ms", canCopy: true, sourceText: text);
        }
        catch (OperationCanceledException) { /* kapatıldı */ }
        catch (Exception ex)
        {
            Logger.Write("Anlık çeviri hatası: " + ex.Message);
            if (!ct.IsCancellationRequested && _snipPopup == popup)
            {
                bool isLimit = ex.Message.Contains("429") || ex.Message.Contains("403") || ex.Message.Contains("hız sınırı");
                popup.SetResult(isLimit
                    ? "Çeviri motorları geçici hız sınırında (429/403). Birkaç dakika sonra tekrar dene."
                    : "Çeviri hatası – internet bağlantısını kontrol et.", "", canCopy: false);
            }
        }
    }

    internal static string CleanParagraphs(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var part in raw.Split('\n'))
        {
            var line = new StringBuilder(part.Length);
            bool space = false;
            foreach (var c in part)
            {
                if (char.IsWhiteSpace(c)) { space = true; continue; }
                if (space && line.Length > 0) line.Append(' ');
                space = false;
                line.Append(c switch { '|' => 'I', '’' or '‘' => '\'', '“' or '”' => '"', _ => c });
            }
            var trimmed = line.ToString().Trim();
            if (trimmed.Length == 0) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(trimmed);
        }
        return sb.ToString();
    }

    private void PinRegion(RegionRect region, string sourceText, string translation)
    {
        for (int i = _pins.Count - 1; i >= 0; i--)
        {
            if (_pins[i].Overlaps(region))
            {
                _pins[i].Dispose();
                _pins.RemoveAt(i);
            }
        }
        while (_pins.Count >= 4)
        {
            _pins[0].Dispose();
            _pins.RemoveAt(0);
        }

        var pin = new PinnedRegion(region.Clone(), sourceText, translation, _s, _pipeline, _translator, _app.Dispatcher);
        pin.SetUserHidden(_overlay!.UserHidden);
        if (_pipeline.Paused) pin.SetPaused(true);
        _pins.Add(pin);
        SyncPinsToProfile();
        _overlay.Toast($"Sabitlendi ({_s.ActiveProfile}) · kapatmak için Ctrl+Shift+F7");
        _settingsWindow?.RefreshView();
    }

    public void ClearPins()
    {
        if (_pins.Count == 0 && _s.GetActiveProfile().PinnedRegions.Count == 0) return;
        foreach (var p in _pins) p.Dispose();
        _pins.Clear();
        SyncPinsToProfile();
        _overlay!.Toast("Sabit kutular kapatıldı");
        _settingsWindow?.RefreshView();
    }

    public void TogglePauseFromUi() => TogglePause();

    private void TogglePause()
    {
        _pipeline.Paused = !_pipeline.Paused;
        if (_pipeline.Paused)
        {
            _overlay!.ShowTranslation(null, "");
        }
        else
        {
            if (!_warmedUp) { _warmedUp = true; _ = _translator.WarmUpAsync(); }
            _pipeline.Reset();
        }
        foreach (var p in _pins) p.SetPaused(_pipeline.Paused);
        _overlay!.Toast(_pipeline.Paused ? "Duraklatıldı" : "Çeviri başlatıldı");
        UpdateTrayText();
        _settingsWindow?.RefreshView();
    }

    private void ToggleHide()
    {
        _overlay!.UserHidden = !_overlay.UserHidden;
        if (_overlay.UserHidden) _overlay.ShowTranslation(null, "");
        foreach (var p in _pins) p.SetUserHidden(_overlay.UserHidden);
        _overlay.Toast(_overlay.UserHidden ? "Çeviri gizlendi" : "Çeviri gösteriliyor");
    }

    private void SetEngine(string name)
    {
        var t = _translator.Engines.First(e => e.Name == name);
        if (!t.IsAvailable)
        {
            _overlay!.Toast("DeepL için settings.json'a DeepLApiKey gir");
            return;
        }
        _s.Engine = name;
        _s.Save();
        _translator.ClearCooldown(name);
        _pipeline.Reset();
        _overlay!.Toast("Motor: " + name);
        UpdateTrayText();
        _settingsWindow?.RefreshView();
    }

    private void CycleEngine()
    {
        var names = _translator.Engines.Where(e => e.IsAvailable).Select(e => e.Name).ToList();
        int i = names.FindIndex(n => n.Equals(_s.Engine, StringComparison.OrdinalIgnoreCase));
        SetEngine(names[(i + 1) % names.Count]);
    }

    private static string FilterName(PreprocessMode m) => m switch
    {
        PreprocessMode.None => "Yok (renkli)",
        PreprocessMode.Gray => "Gri tonlama",
        _ => "Parlak yazı ayıkla (beyaz/sarı)",
    };

    private void SetFilter(PreprocessMode m)
    {
        _s.Preprocess = m;
        _s.Save();
        _pipeline.Reset();
        _overlay!.Toast("Filtre: " + FilterName(m));
        _settingsWindow?.RefreshView();
    }

    private void CycleFilter() => SetFilter((PreprocessMode)(((int)_s.Preprocess + 1) % 3));

    private void Exit()
    {
        _app.Dispatcher.BeginInvoke(() =>
        {
            Dispose();
            _app.Shutdown();
        });
    }

    // ---------------------------------------------------------------- kısayollar

    private void RegisterHotkeys()
    {
        _hotkeyWindow = new HwndSource(new HwndSourceParameters("MyLangHotkeys") { Width = 0, Height = 0, WindowStyle = 0 });
        _hotkeyWindow.AddHook(HotkeyHook);
        uint mods = Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT;
        var list = new (int id, Keys key, string name)[]
        {
            (HK_SELECT, Keys.F1, "Ctrl+Shift+F1"), (HK_PAUSE, Keys.F2, "Ctrl+Shift+F2"),
            (HK_HIDE, Keys.F3, "Ctrl+Shift+F3"), (HK_ENGINE, Keys.F4, "Ctrl+Shift+F4"),
            (HK_FILTER, Keys.F5, "Ctrl+Shift+F5"), (HK_SNIP, Keys.F6, "Ctrl+Shift+F6"),
            (HK_CLEAR_PINS, Keys.F7, "Ctrl+Shift+F7"),
        };
        var failed = new System.Collections.Generic.List<string>();
        foreach (var (id, key, name) in list)
            if (!Native.RegisterHotKey(_hotkeyWindow.Handle, id, mods, (uint)key))
            {
                failed.Add(name);
                Logger.Write($"Kısayol kaydedilemedi (başka program kullanıyor olabilir): {name}");
            }
        if (failed.Count > 0)
            _tray?.ShowBalloonTip(6000, "Bazı kısayollar alınamadı",
                string.Join(", ", failed) + " başka bir program tarafından kullanılıyor.", ToolTipIcon.Warning);
        UpdateRegionsHotkey();
    }

    public void UpdateRegionsHotkey()
    {
        if (_hotkeyWindow == null) return;
        Native.UnregisterHotKey(_hotkeyWindow.Handle, HK_REGIONS);

        string code = (_s.RegionsOverlayHotkey ?? "").Trim().ToUpperInvariant();
        Keys? key = code switch { "F8" => Keys.F8, "F9" => Keys.F9, "F10" => Keys.F10, _ => null };
        if (key == null) return;

        uint mods = Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT;
        if (!Native.RegisterHotKey(_hotkeyWindow.Handle, HK_REGIONS, mods, (uint)key.Value))
            Logger.Write($"Kısayol kaydedilemedi: Ctrl+Shift+{code}");
    }

    private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        handled = true;
        switch (wParam.ToInt32())
        {
            case HK_SELECT: SelectRegion(); break;
            case HK_PAUSE: TogglePause(); break;
            case HK_HIDE: ToggleHide(); break;
            case HK_ENGINE: CycleEngine(); break;
            case HK_FILTER: CycleFilter(); break;
            case HK_SNIP: TriggerSnip(); break;
            case HK_CLEAR_PINS: ClearPins(); break;
            case HK_REGIONS: ShowRegionEditor(); break;
        }
        return IntPtr.Zero;
    }

    // ---------------------------------------------------------------- tepsi

    private void CreateTray()
    {
        var menu = new ContextMenuStrip();

        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(new ToolStripMenuItem(StatusText()) { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());

            foreach (var p in _s.Profiles)
            {
                string pn = p.Name;
                var mi = new ToolStripMenuItem(pn, null, (_, _) => SwitchProfile(pn))
                {
                    Checked = pn.Equals(_s.ActiveProfile, StringComparison.OrdinalIgnoreCase),
                };
                menu.Items.Add(mi);
            }

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Çıkış", null, (_, _) => Exit());
        };

        _tray = new NotifyIcon { Icon = CreateIcon(), ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowSettings();
        UpdateTrayText();
    }

    private string StatusText()
    {
        string eng = _s.Engine;
        var rem = _translator.GetCooldownRemaining(eng);
        if (rem > TimeSpan.Zero) eng += $" (429→yedek, {Math.Ceiling(rem.TotalMinutes):0} dk)";
        return $"{(_pipeline.Paused ? "⏸" : "▶")} {_s.ActiveProfile} · {eng}";
    }

    private void UpdateTrayText()
    {
        if (_tray == null) return;
        var t = "MyLang – " + StatusText();
        _tray.Text = t.Length > 63 ? t[..63] : t;
    }

    private void OpenSettingsFile()
    {
        _s.Save();
        OpenFile(AppSettings.FilePath);
        _tray!.ShowBalloonTip(6000, "Ayar dosyası",
            "Değişiklikten sonra kaydedip uygulamayı yeniden başlat. DeepL için: \"DeepLApiKey\": \"...:fx\"", ToolTipIcon.Info);
    }

    private static void OpenFile(string path)
    {
        try
        {
            if (!File.Exists(path)) File.WriteAllText(path, "");
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Logger.Write("Dosya açılamadı: " + ex.Message); }
    }

    private static Icon CreateIcon()
    {
        try
        {
            using var s = typeof(Program).Assembly.GetManifestResourceStream("MyLang.app.ico");
            if (s != null) return new Icon(s, SystemInformation.SmallIconSize);
        }
        catch (Exception ex) { Logger.Write("Simge yüklenemedi: " + ex.Message); }

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var bg = new SolidBrush(Color.FromArgb(20, 140, 115));
            g.FillEllipse(bg, 1, 1, 30, 30);
        }
        IntPtr h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        Native.DestroyIcon(h);
        return icon;
    }

    public void Dispose()
    {
        _showWait?.Unregister(null);
        _showWait = null;
        _autoSwitchTimer?.Stop();
        _snipCts?.Cancel();
        try { _snipPopup?.Close(); } catch { }
        if (_settingsWindow != null)
        {
            _settingsWindow.AllowClose = true;
            try { _settingsWindow.Close(); } catch { }
            _settingsWindow = null;
        }
        foreach (var p in _pins) p.Dispose();
        _pins.Clear();
        _mouseHook?.Dispose();
        _mouseHook = null;
        if (_hotkeyWindow != null)
        {
            for (int i = HK_SELECT; i <= HK_REGIONS; i++) Native.UnregisterHotKey(_hotkeyWindow.Handle, i);
            _hotkeyWindow.Dispose();
            _hotkeyWindow = null;
        }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        _pipeline.Dispose();
    }
}
