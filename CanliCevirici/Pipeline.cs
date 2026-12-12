using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanliCevirici;

/// <summary>
/// Boru hattı: yakala → piksel değişti mi? → OCR → gürültü/benzerlik/sabitlenme → önbellek → çeviri → overlay.
/// </summary>
internal sealed class Pipeline : IDisposable
{
    private const int MaxCacheEntries = 10000;

    private readonly AppSettings _s;
    private readonly TranslationService _translator;
    private readonly ScreenCapturer _capturer = new();
    private readonly ConcurrentDictionary<string, string> _cache = new();
    private readonly object _cacheSaveLock = new();
    private volatile bool _cacheDirty;
    private DateTime _lastCacheSave = DateTime.UtcNow;

    private OcrService? _ocr;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    private byte[]? _lastSignature;
    private string _lastSource = "";      // en son çeviriye gönderilen/gösterilen metin
    private string? _candidate;           // sabitlenmesi beklenen aday metin
    private long _candidateAt;
    private double _candidateOcrMs;
    private int _emptyCount;

    // Çeviri: aynı anda tek istek; arada gelen en yeni metin bekler.
    private readonly object _tLock = new();
    private bool _translating;
    private string? _pendingText;
    private long _generation;            // ekran temizlendiğinde eski sonuçları iptal etmek için

    public volatile bool Paused;

    /// <summary>(çeviri, kaynak metin, durum bilgisi). Çeviri null ise overlay gizlenir.</summary>
    public event Action<string?, string, string>? Output;
    public event Action<string>? Error;

    public Pipeline(AppSettings settings, TranslationService translator)
    {
        _s = settings;
        _translator = translator;
    }

    public OcrService? Ocr => _ocr;
    public int CacheCount => _cache.Count;

    public bool ReloadOcr()
    {
        var next = OcrService.Create(_s.OcrLanguage);
        if (next == null) return false;
        _ocr = next;
        Reset();
        Logger.Write($"OCR dili değiştirildi: {_ocr.LanguageTag}");
        return true;
    }

    public bool Start()
    {
        _ocr = OcrService.Create(_s.OcrLanguage);
        if (_ocr == null) return false;
        LoadCache();
        Logger.Write($"OCR dili: {_ocr.LanguageTag} (yüklü: {OcrService.AvailableLanguages}, önbellek: {_cache.Count})");

        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
        return true;
    }

    /// <summary>Alan veya ön işleme değiştiğinde çağrılır.</summary>
    public void Reset()
    {
        _lastSignature = null;
        _lastSource = "";
        _candidate = null;
        _emptyCount = 0;
        Interlocked.Increment(ref _generation);
        lock (_tLock) _pendingText = null;
        Output?.Invoke(null, "", "");
    }

    public void ClearCache()
    {
        _cache.Clear();
        _cacheDirty = false;
        try
        {
            if (File.Exists(AppSettings.CacheFilePath)) File.Delete(AppSettings.CacheFilePath);
        }
        catch (Exception ex) { Logger.Write("Önbellek dosyası silinemedi: " + ex.Message); }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var sw = new Stopwatch();
        while (!ct.IsCancellationRequested)
        {
            sw.Restart();
            try
            {
                var region = _s.Region;
                if (!Paused && region != null && !region.IsEmpty)
                    await TickAsync(region);

                if (_cacheDirty && (DateTime.UtcNow - _lastCacheSave).TotalSeconds >= 15)
                    SaveCache();
            }
            catch (Exception ex)
            {
                Logger.Write("Döngü hatası: " + ex);
            }

            int wait = _s.IntervalMs - (int)sw.ElapsedMilliseconds;
            try { await Task.Delay(Math.Max(15, wait), ct); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task TickAsync(RegionRect region)
    {
        var t0 = Stopwatch.GetTimestamp();
        var frame = _capturer.Capture(region, _s.Preprocess, _s.BrightThreshold, OcrService.MaxDimension);

        // 1. filtre: pikseller değişmediyse OCR'a hiç gitme.
        if (!ScreenCapturer.HasChanged(_lastSignature, frame.Signature))
        {
            if (_candidate != null && IsStable(_candidateAt))
            {
                var confirmed = _candidate;
                var ms = _candidateOcrMs;
                _candidate = null;
                Dispatch(confirmed, ms);
            }
            return;
        }
        _lastSignature = frame.Signature;

        var raw = await _ocr!.RecognizeAsync(frame);
        double ocrMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        var text = Clean(raw);

        if (!LooksLikeText(text))
        {
            _candidate = null;
            // Altyazı kayboldu: iki ardışık boş okumada overlay'i gizle (titreşim önleme).
            if (++_emptyCount >= 2 && _lastSource.Length > 0)
            {
                _lastSource = "";
                Interlocked.Increment(ref _generation);
                lock (_tLock) _pendingText = null;
                Output?.Invoke(null, "", "");
            }
            return;
        }
        _emptyCount = 0;

        // 2. filtre: OCR tek harf farklı okuduysa aynı cümle say.
        if (Similarity(Key(text), Key(_lastSource)) >= _s.SimilarityThreshold)
        {
            _candidate = null;
            return;
        }

        // Önbellek: aynı cümle daha önce çevrildiyse ağ isteği atmadan 0 ms.
        if (_cache.TryGetValue(CacheKey(text), out var cached))
        {
            _candidate = null;
            _lastSource = text;
            lock (_tLock) _pendingText = null;
            Output?.Invoke(cached, text, $"OCR {ocrMs:0} ms · önbellek");
            return;
        }

        // 3. filtre (sabitlenme): tek karelik OCR gürültüsünü önlemek için metnin sabit kalmasını bekle.
        if (_s.DebounceMs <= 0)
        {
            _candidate = null;
            Dispatch(text, ocrMs);
            return;
        }

        if (_candidate != null && Similarity(Key(text), Key(_candidate)) >= _s.SimilarityThreshold)
        {
            if (IsStable(_candidateAt))
            {
                _candidate = null;
                Dispatch(text, ocrMs);
            }
        }
        else
        {
            _candidate = text;
            _candidateAt = t0;
            _candidateOcrMs = ocrMs;
        }
    }

    private bool IsStable(long since) =>
        Stopwatch.GetElapsedTime(since).TotalMilliseconds >= Math.Max(0, _s.DebounceMs - 20);

    private void Dispatch(string text, double ocrMs)
    {
        _lastSource = text;
        if (_cache.TryGetValue(CacheKey(text), out var cached))
        {
            lock (_tLock) _pendingText = null;
            Output?.Invoke(cached, text, $"OCR {ocrMs:0} ms · önbellek");
            return;
        }
        lock (_tLock)
        {
            if (_translating) { _pendingText = text; return; }
            _translating = true;
        }
        _ = TranslateLoopAsync(text, ocrMs);
    }

    private async Task TranslateLoopAsync(string text, double ocrMs)
    {
        string? next = text;
        while (next != null)
        {
            long gen = Interlocked.Read(ref _generation);
            var t0 = Stopwatch.GetTimestamp();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var (tr, engine) = await _translator.TranslateAsync(next, cts.Token);
                double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                AddToCache(next, tr);

                if (gen == Interlocked.Read(ref _generation) && next == _lastSource)
                    Output?.Invoke(tr, next, $"OCR {ocrMs:0} ms · {engine} {ms:0} ms");
            }
            catch (Exception ex)
            {
                Logger.Write("Çeviri hatası: " + ex.Message);
                Error?.Invoke(ex.Message);
            }

            lock (_tLock)
            {
                next = _pendingText;
                _pendingText = null;
                if (next == null) _translating = false;
            }
            ocrMs = 0;
        }
    }

    // ------------------------------------------------------------ önbellek (disk)

    public bool TryGetCached(string source, out string translation) =>
        _cache.TryGetValue(CacheKey(source), out translation!);

    public void PutCached(string source, string translation) =>
        AddToCache(source, translation);

    private string CacheKey(string text) => $"{_s.TargetLanguage.ToLowerInvariant()}|{Key(text)}";

    private void AddToCache(string source, string translation)
    {
        if (_cache.Count >= MaxCacheEntries)
        {
            foreach (var oldKey in _cache.Keys.Take(2000))
                _cache.TryRemove(oldKey, out _);
        }
        _cache[CacheKey(source)] = translation;
        _cacheDirty = true;
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(AppSettings.CacheFilePath)) return;
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(AppSettings.CacheFilePath));
            if (dict == null) return;
            foreach (var (k, v) in dict.Take(MaxCacheEntries))
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                    _cache[k] = v;
        }
        catch (Exception ex)
        {
            Logger.Write("Önbellek okunamadı: " + ex.Message);
        }
    }

    private void SaveCache()
    {
        if (!_cacheDirty) return;
        lock (_cacheSaveLock)
        {
            if (!_cacheDirty) return;
            try
            {
                Directory.CreateDirectory(AppSettings.Directory);
                var snapshot = new Dictionary<string, string>(_cache);
                string tmp = AppSettings.CacheFilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot), Encoding.UTF8);
                File.Move(tmp, AppSettings.CacheFilePath, overwrite: true);
                _cacheDirty = false;
                _lastCacheSave = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                Logger.Write("Önbellek kaydedilemedi: " + ex.Message);
            }
        }
    }

    // ------------------------------------------------------------ metin yardımcıları

    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool space = false;
        foreach (var c in s)
        {
            if (char.IsWhiteSpace(c)) { space = true; continue; }
            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(c switch { '|' => 'I', '’' or '‘' => '\'', '“' or '”' => '"', _ => c });
        }
        return sb.ToString().Trim(' ', '-', '_', '~', '=', '*', '•');
    }

    public static bool LooksLikeText(string s)
    {
        if (s.Length < 2) return false;
        int letters = 0, nonSpace = 0;
        int maxRun = 0, run = 0;
        bool onlyIL = true;

        foreach (var c in s)
        {
            if (!char.IsWhiteSpace(c)) nonSpace++;
            if (char.IsLetter(c))
            {
                letters++;
                run++;
                if (run > maxRun) maxRun = run;
                if (c != 'I' && c != 'l') onlyIL = false;
            }
            else
            {
                run = 0;
            }
        }

        // En az 2 harf, en az 2 bitişik harf, ve sadece dikey çizgi gürültüsü ("II", "lll") olmasın.
        if (letters < 2 || maxRun < 2 || onlyIL) return false;
        if (letters < nonSpace * 0.45) return false;

        // 3+ parçada çoğu tek harfli gürültüyse ("a I o l") reddet.
        var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3)
        {
            int singleChar = parts.Count(p => p.Count(char.IsLetter) <= 1);
            if (singleChar * 10 > parts.Length * 6) return false;
        }
        return true;
    }

    /// <summary>Karşılaştırma anahtarı: küçük harf, sadece harf/rakam/boşluk.</summary>
    private static string Key(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.ToLowerInvariant())
            if (char.IsLetterOrDigit(c) || c == ' ') sb.Append(c);
            else if (c is '\n' or '\r' or '\t') sb.Append(' ');
        return sb.ToString().Trim();
    }

    /// <summary>Levenshtein tabanlı benzerlik oranı (0..1).</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0) return 1;
        if (a.Length == 0 || b.Length == 0) return 0;
        if (Math.Abs(a.Length - b.Length) > Math.Max(a.Length, b.Length) * 0.3) return 0;

        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return 1.0 - (double)prev[b.Length] / Math.Max(a.Length, b.Length);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _loop?.Wait(1000); } catch { }
        SaveCache();
        _capturer.Dispose();
    }
}
