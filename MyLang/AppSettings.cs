using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyLang;

public sealed class RegionRect
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    [JsonIgnore] public bool IsEmpty => Width < 8 || Height < 8;
    [JsonIgnore] public int Bottom => Y + Height;

    public RegionRect Clone() => new() { X = X, Y = Y, Width = Width, Height = Height };
}

public enum PreprocessMode { None, Gray, BrightText }

public enum OverlayPlacement { Cover, Above, Below }

public enum SnipMouseButton { None = 0, Back = 1, Forward = 2 }

/// <summary>Tek bir oyun için kayıtlı altyazı alanı, sabit kutular ve görünüm ayarları.</summary>
public sealed class GameProfile
{
    public string Name { get; set; } = "Varsayılan";

    /// <summary>İsteğe bağlı işlem adı (örn. HogwartsLegacy). Doluysa o oyun öne gelince otomatik geçer.</summary>
    public string ProcessName { get; set; } = "";

    public RegionRect? Region { get; set; }
    public List<RegionRect> PinnedRegions { get; set; } = new();

    public string Engine { get; set; } = "Google";
    public PreprocessMode Preprocess { get; set; } = PreprocessMode.Gray;
    public int BrightThreshold { get; set; } = 170;
    public OverlayPlacement Placement { get; set; } = OverlayPlacement.Cover;
    public double FontSize { get; set; } = 26;
    public double BackgroundOpacity { get; set; } = 0.80;
    public bool ShowStats { get; set; } = true;
}

public sealed class AppSettings
{
    /// <summary>Altyazı alanı (fiziksel piksel – aktif profilin kopyası).</summary>
    public RegionRect? Region { get; set; }

    /// <summary>OCR dili (Windows'ta yüklü olmalı).</summary>
    public string OcrLanguage { get; set; } = "en-US";

    public string SourceLanguage { get; set; } = "auto";
    public string TargetLanguage { get; set; } = "tr";

    /// <summary>Google, Bing veya DeepL.</summary>
    public string Engine { get; set; } = "Google";

    /// <summary>İsteğe bağlı. DeepL API Free anahtarı (":fx" ile biter).</summary>
    public string DeepLApiKey { get; set; } = "";

    public PreprocessMode Preprocess { get; set; } = PreprocessMode.Gray;
    public int BrightThreshold { get; set; } = 170;

    public OverlayPlacement Placement { get; set; } = OverlayPlacement.Cover;
    public double FontSize { get; set; } = 26;
    public double BackgroundOpacity { get; set; } = 0.80;
    public bool ShowStats { get; set; } = true;

    /// <summary>Ekran kontrol aralığı (ms). 150 ms ≈ saniyede ~6-7 kontrol.</summary>
    public int IntervalMs { get; set; } = 150;

    /// <summary>Metin çeviriye gönderilmeden önce bu süre sabit kalmalı (ms). 0 = bekleme yok.</summary>
    public int DebounceMs { get; set; } = 150;

    /// <summary>429 hız sınırı alınınca o motorun dinlendirileceği süre (saniye).</summary>
    public int RateLimitCooldownSeconds { get; set; } = 300;

    /// <summary>Bu orandan benzer metin "aynı cümle" sayılır ve tekrar çevrilmez.</summary>
    public double SimilarityThreshold { get; set; } = 0.88;

    /// <summary>Anlık kutu çiz-çevir için fare yan tuşu (None, Back=arka/geri, Forward=ön/ileri).</summary>
    public SnipMouseButton SnipMouseButton { get; set; } = SnipMouseButton.Forward;

    /// <summary>Tüm işaretli alanları gösterme kısayolu (boş = kapalı, "F8", "F9", "F10").</summary>
    public string RegionsOverlayHotkey { get; set; } = "F8";

    /// <summary>Aktif oyun profilinin adı.</summary>
    public string ActiveProfile { get; set; } = "Varsayılan";

    /// <summary>Kayıtlı oyun profilleri.</summary>
    public List<GameProfile> Profiles { get; set; } = new();

    // --------------------------------------------------------------- profiller

    public void EnsureProfiles()
    {
        Profiles ??= new List<GameProfile>();
        if (Profiles.Count == 0)
        {
            var initial = new GameProfile
            {
                Name = string.IsNullOrWhiteSpace(ActiveProfile) ? "Varsayılan" : ActiveProfile.Trim(),
                Region = Region?.Clone(),
                Engine = Engine,
                Preprocess = Preprocess,
                BrightThreshold = BrightThreshold,
                Placement = Placement,
                FontSize = FontSize,
                BackgroundOpacity = BackgroundOpacity,
                ShowStats = ShowStats,
            };
            Profiles.Add(initial);
            ActiveProfile = initial.Name;
            return;
        }

        foreach (var p in Profiles)
            p.PinnedRegions ??= new List<RegionRect>();

        var active = GetActiveProfile();
        ApplyProfile(active);
    }

    public GameProfile GetActiveProfile()
    {
        if (Profiles.Count == 0) EnsureProfiles();
        var p = Profiles.FirstOrDefault(x => x.Name.Equals(ActiveProfile, StringComparison.OrdinalIgnoreCase))
                ?? Profiles[0];
        ActiveProfile = p.Name;
        return p;
    }

    /// <summary>Aktif çalışma alanındaki ayarları seçili profile yansıtır.</summary>
    public void SyncToActiveProfile()
    {
        var p = GetActiveProfile();
        p.Region = Region?.Clone();
        p.Engine = Engine;
        p.Preprocess = Preprocess;
        p.BrightThreshold = BrightThreshold;
        p.Placement = Placement;
        p.FontSize = FontSize;
        p.BackgroundOpacity = BackgroundOpacity;
        p.ShowStats = ShowStats;
    }

    /// <summary>Verilen profilin ayarlarını aktif çalışma alanına yükler.</summary>
    public void ApplyProfile(GameProfile p)
    {
        ActiveProfile = p.Name;
        Region = p.Region?.Clone();
        Engine = string.IsNullOrWhiteSpace(p.Engine) ? "Google" : p.Engine;
        Preprocess = p.Preprocess;
        BrightThreshold = Math.Clamp(p.BrightThreshold, 80, 240);
        Placement = p.Placement;
        FontSize = Math.Clamp(p.FontSize, 12, 60);
        BackgroundOpacity = Math.Clamp(p.BackgroundOpacity, 0, 1);
        ShowStats = p.ShowStats;
    }

    public GameProfile CreateProfile(string name, bool copyCurrentStyle = true)
    {
        SyncToActiveProfile();
        string baseName = string.IsNullOrWhiteSpace(name) ? "Yeni Oyun" : name.Trim();
        string unique = baseName;
        int n = 2;
        while (Profiles.Any(x => x.Name.Equals(unique, StringComparison.OrdinalIgnoreCase)))
            unique = $"{baseName} {n++}";

        var p = new GameProfile
        {
            Name = unique,
            Engine = copyCurrentStyle ? Engine : "Google",
            Preprocess = copyCurrentStyle ? Preprocess : PreprocessMode.Gray,
            BrightThreshold = copyCurrentStyle ? BrightThreshold : 170,
            Placement = copyCurrentStyle ? Placement : OverlayPlacement.Cover,
            FontSize = copyCurrentStyle ? FontSize : 26,
            BackgroundOpacity = copyCurrentStyle ? BackgroundOpacity : 0.80,
            ShowStats = copyCurrentStyle ? ShowStats : true,
        };
        Profiles.Add(p);
        return p;
    }

    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string n = name.Trim();
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        return n.Trim();
    }

    // ---------------------------------------------------------------

    public static string Directory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyLang");

    public static string LegacyDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CanliCevirici");

    public static string FilePath => Path.Combine(Directory, "settings.json");
    public static string CacheFilePath => Path.Combine(Directory, "cache.json");

    /// <summary>Eski CanliCevirici klasöründeki ayar ve önbelleği ilk geçişte MyLang'a kopyalar.</summary>
    public static void MigrateLegacyDataIfNeeded()
    {
        try
        {
            if (File.Exists(FilePath) || !System.IO.Directory.Exists(LegacyDirectory)) return;
            System.IO.Directory.CreateDirectory(Directory);
            foreach (var name in new[] { "settings.json", "cache.json" })
            {
                string src = Path.Combine(LegacyDirectory, name);
                string dst = Path.Combine(Directory, name);
                if (File.Exists(src) && !File.Exists(dst))
                    File.Copy(src, dst, overwrite: false);
            }
        }
        catch (Exception ex)
        {
            Logger.Write("Eski veriler taşınamadı: " + ex.Message);
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AppSettings Load()
    {
        MigrateLegacyDataIfNeeded();
        AppSettings? loaded = null;
        try
        {
            if (File.Exists(FilePath))
                loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOpts);
        }
        catch (Exception ex)
        {
            Logger.Write("Ayarlar okunamadı: " + ex.Message);
        }
        var s = loaded ?? new AppSettings();
        s.EnsureProfiles();
        return s;
    }

    public void Save()
    {
        try
        {
            SyncToActiveProfile();
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch (Exception ex)
        {
            Logger.Write("Ayarlar kaydedilemedi: " + ex.Message);
        }
    }
}

internal static class Logger
{
    private static readonly object Lock = new();

    public static void Write(string msg)
    {
        try
        {
            lock (Lock)
            {
                System.IO.Directory.CreateDirectory(AppSettings.Directory);
                File.AppendAllText(Path.Combine(AppSettings.Directory, "log.txt"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {msg}{Environment.NewLine}");
            }
        }
        catch { /* yut */ }
    }
}
