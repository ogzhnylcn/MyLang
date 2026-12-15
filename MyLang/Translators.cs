using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MyLang;

internal interface ITranslator
{
    string Name { get; }
    bool IsAvailable { get; }
    Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct);
    Task WarmUpAsync();
}

internal static class Http
{
    public static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(3),
    })
    {
        Timeout = TimeSpan.FromSeconds(4),
        DefaultRequestHeaders =
        {
            { "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0" },
        },
    };
}

/// <summary>Google Translate (ücretsiz "gtx" istemcisi, anahtar gerekmez).</summary>
internal sealed class GoogleTranslator : ITranslator
{
    public string Name => "Google";
    public bool IsAvailable => true;

    public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct)
    {
        string url = "https://translate.googleapis.com/translate_a/single?client=gtx&dt=t" +
                     $"&sl={Uri.EscapeDataString(from)}&tl={Uri.EscapeDataString(to)}&q={Uri.EscapeDataString(text)}";
        using var resp = await Http.Client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var sb = new StringBuilder();
        foreach (var seg in doc.RootElement[0].EnumerateArray())
            if (seg.ValueKind == JsonValueKind.Array && seg[0].ValueKind == JsonValueKind.String)
                sb.Append(seg[0].GetString());
        return sb.ToString().Trim();
    }

    public async Task WarmUpAsync()
    {
        try { await TranslateAsync("hello", "en", "tr", CancellationToken.None); } catch { }
    }
}

/// <summary>Bing Translator web çevirisi (ücretsiz, anahtar gerekmez).</summary>
internal sealed class BingTranslator : ITranslator
{
    public string Name => "Bing";
    public bool IsAvailable => true;

    private readonly HttpClient _client;
    private string? _ig, _iid, _key, _token;
    private DateTime _expiry = DateTime.MinValue;
    private int _count;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public BingTranslator()
    {
        _client = new HttpClient(new SocketsHttpHandler
        {
            CookieContainer = new CookieContainer(),
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(3),
        }) { Timeout = TimeSpan.FromSeconds(5) };
        _client.DefaultRequestHeaders.Add("User-Agent", Http.Client.DefaultRequestHeaders.UserAgent.ToString());
    }

    private async Task EnsureSessionAsync(CancellationToken ct, bool force)
    {
        if (!force && _token != null && DateTime.UtcNow < _expiry) return;
        await _lock.WaitAsync(ct);
        try
        {
            if (!force && _token != null && DateTime.UtcNow < _expiry) return;
            string html = await _client.GetStringAsync("https://www.bing.com/translator", ct);
            _ig = Regex.Match(html, "IG:\"([^\"]+)\"").Groups[1].Value;
            _iid = Regex.Match(html, "data-iid=\"([^\"]+)\"").Groups[1].Value;
            var m = Regex.Match(html, @"params_AbusePreventionHelper\s*=\s*\[(\d+),""([^""]+)"",(\d+)");
            if (!m.Success || _ig.Length == 0) throw new HttpRequestException("Bing oturum bilgisi alınamadı");
            _key = m.Groups[1].Value;
            _token = m.Groups[2].Value;
            long validMs = long.TryParse(m.Groups[3].Value, out var v) ? v : 3_600_000;
            _expiry = DateTime.UtcNow.AddMilliseconds(Math.Min(validMs, 3_600_000) * 0.8);
            if (_iid.Length == 0) _iid = "translator.5023";
        }
        finally { _lock.Release(); }
    }

    public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await EnsureSessionAsync(ct, force: attempt > 0);
            string url = $"https://www.bing.com/ttranslatev3?isVertical=1&IG={_ig}&IID={_iid}.{Interlocked.Increment(ref _count)}";
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["fromLang"] = from == "auto" ? "auto-detect" : from,
                    ["to"] = to,
                    ["text"] = text,
                    ["token"] = _token!,
                    ["key"] = _key!,
                }),
            };
            using var resp = await _client.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode && body.TrimStart().StartsWith("["))
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement[0].GetProperty("translations")[0].GetProperty("text").GetString()?.Trim() ?? "";
            }
            // Oturum düşmüş olabilir (örn. {"statusCode":205}); yenileyip bir kez daha dene.
            if (attempt == 1) throw new HttpRequestException($"Bing yanıtı geçersiz ({(int)resp.StatusCode}): {body[..Math.Min(80, body.Length)]}");
        }
        return "";
    }

    public async Task WarmUpAsync()
    {
        try { await TranslateAsync("hello", "en", "tr", CancellationToken.None); } catch { }
    }
}

/// <summary>MyMemory resmi ücretsiz çeviri API'si (anahtar gerekmez, Google 429'a düşerse güvenilir yedek).</summary>
internal sealed class MyMemoryTranslator : ITranslator
{
    private readonly Func<string> _ocrLanguage;
    public MyMemoryTranslator(Func<string> ocrLanguage) => _ocrLanguage = ocrLanguage;

    public string Name => "MyMemory";
    public bool IsAvailable => true;

    public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct)
    {
        string src = from == "auto" ? PrimaryLang(_ocrLanguage()) : PrimaryLang(from);
        string dst = PrimaryLang(to);
        if (src.Equals(dst, StringComparison.OrdinalIgnoreCase)) src = "en";

        // MyMemory tek sorguda ~500 bayt kabul eder; uzunsa satır satır çevir.
        if (Encoding.UTF8.GetByteCount(text) <= 460)
            return await TranslateChunkAsync(text, src, dst, ct);

        var lines = text.Split('\n');
        var outLines = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (Encoding.UTF8.GetByteCount(trimmed) <= 460)
                outLines.Add(await TranslateChunkAsync(trimmed, src, dst, ct));
            else
                outLines.Add(await TranslateChunkAsync(trimmed[..Math.Min(trimmed.Length, 300)], src, dst, ct));
        }
        return string.Join("\n", outLines);
    }

    private static async Task<string> TranslateChunkAsync(string chunk, string src, string dst, CancellationToken ct)
    {
        string url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(chunk)}&langpair={Uri.EscapeDataString(src)}|{Uri.EscapeDataString(dst)}";
        using var resp = await Http.Client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;

        if (root.TryGetProperty("responseStatus", out var st))
        {
            int code = st.ValueKind == JsonValueKind.Number ? st.GetInt32()
                : int.TryParse(st.GetString(), out var parsed) ? parsed : 200;
            if (code == 429) throw new HttpRequestException("MyMemory günlük limit (429)", null, HttpStatusCode.TooManyRequests);
            if (code != 200) throw new HttpRequestException($"MyMemory hata ({code})");
        }

        string tr = root.GetProperty("responseData").GetProperty("translatedText").GetString()?.Trim() ?? "";
        if (tr.StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase))
            throw new HttpRequestException("MyMemory günlük limit (429)", null, HttpStatusCode.TooManyRequests);

        return WebUtility.HtmlDecode(tr);
    }

    private static string PrimaryLang(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return "en";
        int dash = tag.IndexOf('-');
        return (dash > 0 ? tag[..dash] : tag).Trim().ToLowerInvariant();
    }

    public Task WarmUpAsync() => Task.CompletedTask;
}

/// <summary>DeepL API Free/Pro (isteğe bağlı, anahtar gerekir).</summary>
internal sealed class DeepLTranslator : ITranslator
{
    private readonly Func<string> _key;
    public DeepLTranslator(Func<string> key) => _key = key;

    public string Name => "DeepL";
    public bool IsAvailable => !string.IsNullOrWhiteSpace(_key());

    public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct)
    {
        string key = _key().Trim();
        string host = key.EndsWith(":fx") ? "https://api-free.deepl.com" : "https://api.deepl.com";
        using var req = new HttpRequestMessage(HttpMethod.Post, host + "/v2/translate");
        req.Headers.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", key);

        var body = new Dictionary<string, object> { ["text"] = new[] { text }, ["target_lang"] = to.ToUpperInvariant() };
        if (from != "auto") body["source_lang"] = from.ToUpperInvariant();
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        using var resp = await Http.Client.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return doc.RootElement.GetProperty("translations")[0].GetProperty("text").GetString()?.Trim() ?? "";
    }

    public Task WarmUpAsync() => Task.CompletedTask; // kotayı harcamamak için ısınma yok
}

/// <summary>Seçili motoru dener; hata olursa sıradaki ücretsiz motora geçer. 429/403 alan motoru dinlendirir.</summary>
internal sealed class TranslationService
{
    private readonly AppSettings _settings;
    private readonly ITranslator[] _all;
    private readonly ConcurrentDictionary<string, DateTime> _cooldownUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _strikes = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string>? Notice;

    public TranslationService(AppSettings settings)
    {
        _settings = settings;
        _all = new ITranslator[]
        {
            new GoogleTranslator(),
            new MyMemoryTranslator(() => _settings.OcrLanguage),
            new BingTranslator(),
            new DeepLTranslator(() => _settings.DeepLApiKey),
        };
    }

    public IReadOnlyList<ITranslator> Engines => _all;

    public TimeSpan GetCooldownRemaining(string name)
    {
        if (!_cooldownUntil.TryGetValue(name, out var until)) return TimeSpan.Zero;
        var rem = until - DateTime.UtcNow;
        if (rem <= TimeSpan.Zero)
        {
            _cooldownUntil.TryRemove(name, out _);
            return TimeSpan.Zero;
        }
        return rem;
    }

    public bool IsCoolingDown(string name) => GetCooldownRemaining(name) > TimeSpan.Zero;

    public void ClearCooldown(string name)
    {
        _cooldownUntil.TryRemove(name, out _);
        _strikes.TryRemove(name, out _);
    }

    public void MarkRateLimited(string name, string reason = "429")
    {
        int strikes = _strikes.AddOrUpdate(name, 1, (_, c) => Math.Min(c + 1, 3));
        int baseSec = Math.Clamp(_settings.RateLimitCooldownSeconds, 30, 3600);
        int sec = Math.Min(baseSec * strikes, 15 * 60);
        bool wasCooling = IsCoolingDown(name);
        _cooldownUntil[name] = DateTime.UtcNow.AddSeconds(sec);
        if (!wasCooling)
        {
            string mins = sec >= 60 ? $"{Math.Ceiling(sec / 60.0):0} dk" : $"{sec} sn";
            Logger.Write($"{name} erişim/hız sınırına takıldı ({reason}); {mins} dinlendiriliyor.");
            if (name.Equals(_settings.Engine, StringComparison.OrdinalIgnoreCase))
                Notice?.Invoke($"{name} hız sınırı ({reason}) – {mins} yedek motor kullanılacak");
        }
    }

    private static bool IsRateOrBlock(Exception ex, out string code)
    {
        if (ex is HttpRequestException hre)
        {
            if (hre.StatusCode == HttpStatusCode.TooManyRequests) { code = "429"; return true; }
            if (hre.StatusCode == HttpStatusCode.Forbidden) { code = "403"; return true; }
        }
        if (ex.Message.Contains("429", StringComparison.Ordinal)) { code = "429"; return true; }
        if (ex.Message.Contains("(403)", StringComparison.Ordinal)) { code = "403"; return true; }
        code = "";
        return false;
    }

    private IEnumerable<ITranslator> Order()
    {
        var primary = _all.FirstOrDefault(t => t.Name.Equals(_settings.Engine, StringComparison.OrdinalIgnoreCase) && t.IsAvailable)
                      ?? _all[0];

        var candidates = new List<ITranslator> { primary };
        foreach (var t in _all)
            if (t != primary && t.IsAvailable && t is not DeepLTranslator) // yedekte DeepL kotası harcanmasın
                candidates.Add(t);

        // Önce soğumada olmayanları dene; hepsi soğumadaysa yine de sırayla dene.
        var ready = candidates.Where(t => !IsCoolingDown(t.Name)).ToList();
        return ready.Count > 0 ? ready : candidates;
    }

    public async Task<(string text, string engine)> TranslateAsync(string text, CancellationToken ct)
    {
        Exception? last = null;
        bool sawLimit = false;
        foreach (var t in Order())
        {
            try
            {
                var r = await t.TranslateAsync(text, _settings.SourceLanguage, _settings.TargetLanguage, ct);
                if (!string.IsNullOrWhiteSpace(r))
                {
                    _strikes.TryRemove(t.Name, out _);
                    return (r, t.Name);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                last = ex;
                if (IsRateOrBlock(ex, out var code))
                {
                    sawLimit = true;
                    MarkRateLimited(t.Name, code);
                }
                else
                {
                    Logger.Write($"{t.Name} hatası: {ex.Message}");
                }
            }
        }
        throw new Exception(sawLimit ? "Çeviri motorları geçici hız sınırında (429/403)" : "Hiçbir çeviri motoru yanıt vermedi", last);
    }

    public Task WarmUpAsync() => Task.WhenAll(_all.Where(t => t.IsAvailable && t is GoogleTranslator).Select(async t =>
    {
        try
        {
            await t.TranslateAsync("hello", "en", "tr", CancellationToken.None);
        }
        catch (Exception ex)
        {
            if (IsRateOrBlock(ex, out var code)) MarkRateLimited(t.Name, code);
        }
    }));
}
