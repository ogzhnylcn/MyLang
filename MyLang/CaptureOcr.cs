using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace MyLang;

/// <summary>Bir kare: OCR'a hazır BGRA piksel verisi + değişim kontrolü için küçük imza.</summary>
internal sealed class Frame
{
    public required byte[] Pixels { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required byte[] Signature { get; init; }
}

/// <summary>Seçili alanı yakalar, ölçekler, ön işler.</summary>
internal sealed class ScreenCapturer : IDisposable
{
    private const int SigW = 96, SigH = 24;

    private Bitmap? _raw;
    private Bitmap? _scaled;

    public Frame Capture(RegionRect r, PreprocessMode mode, int threshold, int maxDim)
    {
        if (_raw == null || _raw.Width != r.Width || _raw.Height != r.Height)
        {
            _raw?.Dispose();
            _raw = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
        }

        using (var g = Graphics.FromImage(_raw))
            g.CopyFromScreen(r.X, r.Y, 0, 0, new Size(r.Width, r.Height), CopyPixelOperation.SourceCopy);

        // Küçük yazılar OCR'da kötü okunur -> büyüt. Ama OCR'ın azami boyutunu aşma.
        double scale = r.Height < 90 ? 2.5 : r.Height < 160 ? 2.0 : r.Height < 300 ? 1.5 : 1.0;
        scale = Math.Min(scale, (double)maxDim / Math.Max(r.Width, r.Height));
        if (scale < 1.0) scale = Math.Max(0.1, scale);

        Bitmap src = _raw;
        if (Math.Abs(scale - 1.0) > 0.01)
        {
            int w = Math.Max(1, (int)(r.Width * scale));
            int h = Math.Max(1, (int)(r.Height * scale));
            if (_scaled == null || _scaled.Width != w || _scaled.Height != h)
            {
                _scaled?.Dispose();
                _scaled = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            }
            using var g = Graphics.FromImage(_scaled);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(_raw, 0, 0, w, h);
            src = _scaled;
        }

        return Process(src, mode, threshold);
    }

    /// <summary>Tüm sanal ekranı tek kare olarak yakalar (anlık çeviri için ekranı dondurmak üzere).</summary>
    public static (Bitmap bitmap, int vx, int vy, int vw, int vh) CaptureVirtualScreen()
    {
        int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
        int vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));
        var bmp = new Bitmap(vw, vh, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(vx, vy, 0, 0, new Size(vw, vh), CopyPixelOperation.SourceCopy);
        return (bmp, vx, vy, vw, vh);
    }

    /// <summary>Dondurulmuş ekran görüntüsünden seçili kutuyu kırpar, büyütür ve OCR karesine çevirir.</summary>
    public static Frame PrepareCrop(Bitmap source, Rectangle crop, int maxDim)
    {
        int x = Math.Clamp(crop.X, 0, source.Width - 1);
        int y = Math.Clamp(crop.Y, 0, source.Height - 1);
        int cw = Math.Clamp(crop.Width, 1, source.Width - x);
        int ch = Math.Clamp(crop.Height, 1, source.Height - y);

        double scale = ch < 90 ? 2.5 : ch < 260 ? 2.0 : ch < 520 ? 1.5 : 1.0;
        int cap = Math.Min(maxDim, 3200);
        scale = Math.Min(scale, (double)cap / Math.Max(cw, ch));
        if (scale < 1.0) scale = Math.Max(0.2, scale);

        int w = Math.Max(1, (int)(cw * scale));
        int h = Math.Max(1, (int)(ch * scale));
        using var scaled = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(source, new Rectangle(0, 0, w, h), new Rectangle(x, y, cw, ch), GraphicsUnit.Pixel);
        }
        // Renkli ham görüntü: hem koyu arka planda açık yazı (menü) hem açık parşömende koyu yazı (mektup) okunur.
        return Process(scaled, PreprocessMode.None, 170);
    }

    public static Frame Process(Bitmap src, PreprocessMode mode, int threshold)
    {
        int w = src.Width, h = src.Height;
        var data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var px = new byte[w * h * 4];
        try
        {
            if (data.Stride == w * 4)
                Marshal.Copy(data.Scan0, px, 0, px.Length);
            else
                for (int y = 0; y < h; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, px, y * w * 4, w * 4);
        }
        finally { src.UnlockBits(data); }

        var sum = new int[SigW * SigH];
        var cnt = new int[SigW * SigH];

        for (int y = 0; y < h; y++)
        {
            int sy = y * SigH / h;
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int i = row + x * 4;
                int b = px[i], gg = px[i + 1], rr = px[i + 2];
                int lum = (rr * 77 + gg * 150 + b * 29) >> 8;
                int v;
                switch (mode)
                {
                    case PreprocessMode.BrightText:
                        // Parlak (beyaz/sarı) yazı -> siyah, gerisi -> beyaz. OCR koyu-açık seviyor.
                        v = lum >= threshold ? 0 : 255;
                        px[i] = px[i + 1] = px[i + 2] = (byte)v;
                        break;
                    case PreprocessMode.Gray:
                        v = lum;
                        px[i] = px[i + 1] = px[i + 2] = (byte)v;
                        break;
                    default:
                        v = lum;
                        break;
                }
                px[i + 3] = 255;
                int si = sy * SigW + x * SigW / w;
                sum[si] += v;
                cnt[si]++;
            }
        }

        var sig = new byte[SigW * SigH];
        for (int i = 0; i < sig.Length; i++)
            sig[i] = (byte)(cnt[i] == 0 ? 0 : sum[i] / cnt[i]);

        return new Frame { Pixels = px, Width = w, Height = h, Signature = sig };
    }

    /// <summary>İki imza arasında anlamlı fark var mı?</summary>
    public static bool HasChanged(byte[]? a, byte[]? b)
    {
        if (a == null || b == null || a.Length != b.Length) return true;
        long total = 0;
        int strong = 0;
        for (int i = 0; i < a.Length; i++)
        {
            int d = Math.Abs(a[i] - b[i]);
            total += d;
            if (d > 10) strong++;
        }
        double mean = (double)total / a.Length;
        return mean > 1.2 || strong >= 3;
    }

    public void Dispose()
    {
        _raw?.Dispose();
        _scaled?.Dispose();
    }
}

/// <summary>Windows'un yerleşik WinRT OCR motoru.</summary>
internal sealed class OcrService
{
    private readonly OcrEngine _engine;
    private readonly System.Threading.SemaphoreSlim _lock = new(1, 1);

    public string LanguageTag => _engine.RecognizerLanguage.LanguageTag;
    public static int MaxDimension => (int)OcrEngine.MaxImageDimension;
    public bool IsFallback { get; }

    private OcrService(OcrEngine engine, bool fallback)
    {
        _engine = engine;
        IsFallback = fallback;
    }

    public static string AvailableLanguages =>
        string.Join(", ", OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag));

    public static OcrService? Create(string languageTag)
    {
        try
        {
            var exact = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(languageTag));
            if (exact != null) return new OcrService(exact, false);

            // Aynı ana dilden bir varyant (örn. en-GB) dene.
            string primary = languageTag.Split('-')[0];
            var similar = OcrEngine.AvailableRecognizerLanguages
                .FirstOrDefault(l => l.LanguageTag.StartsWith(primary, StringComparison.OrdinalIgnoreCase));
            if (similar != null)
            {
                var e = OcrEngine.TryCreateFromLanguage(similar);
                if (e != null) return new OcrService(e, false);
            }

            // Son çare: kullanıcının profil dili (Latin alfabesiyse İngilizceyi de okur).
            var profile = OcrEngine.TryCreateFromUserProfileLanguages();
            return profile == null ? null : new OcrService(profile, true);
        }
        catch (Exception ex)
        {
            Logger.Write("OCR başlatılamadı: " + ex);
            return null;
        }
    }

    public async Task<string> RecognizeAsync(Frame f)
    {
        OcrResult result;
        await _lock.WaitAsync();
        try
        {
            using var bmp = SoftwareBitmap.CreateCopyFromBuffer(
                f.Pixels.AsBuffer(), BitmapPixelFormat.Bgra8, f.Width, f.Height, BitmapAlphaMode.Premultiplied);
            result = await _engine.RecognizeAsync(bmp);
        }
        finally { _lock.Release(); }

        // Altyazının satırlarını tek cümle olarak birleştir.
        var sb = new StringBuilder();
        foreach (var line in result.Lines)
        {
            var t = line.Text.Trim();
            if (t.Length == 0) continue;
            if (sb.Length > 0)
            {
                // Satır sonu tire ile bölünmüş kelimeyi birleştir.
                if (sb[^1] == '-' && sb.Length > 1 && char.IsLetter(sb[^2])) sb.Length--;
                else sb.Append(' ');
            }
            sb.Append(t);
        }
        return sb.ToString();
    }

    /// <summary>Çok satırlı kutu / menü / mektup okuma: paragraf boşluklarını korur, sarılmış satırları birleştirir.</summary>
    public async Task<string> RecognizeParagraphsAsync(Frame f)
    {
        OcrResult result;
        await _lock.WaitAsync();
        try
        {
            using var bmp = SoftwareBitmap.CreateCopyFromBuffer(
                f.Pixels.AsBuffer(), BitmapPixelFormat.Bgra8, f.Width, f.Height, BitmapAlphaMode.Premultiplied);
            result = await _engine.RecognizeAsync(bmp);
        }
        finally { _lock.Release(); }

        var items = new System.Collections.Generic.List<(double x, double minY, double maxY, double cy, double h, string text)>();
        foreach (var line in result.Lines)
        {
            var t = line.Text.Trim();
            if (t.Length == 0) continue;
            if (line.Words.Count == 0)
            {
                double y0 = items.Count * 30;
                items.Add((0, y0, y0 + 20, y0 + 10, 20, t));
                continue;
            }
            double minX = double.MaxValue, minY = double.MaxValue, maxY = double.MinValue;
            foreach (var w in line.Words)
            {
                var r = w.BoundingRect;
                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
            }
            items.Add((minX, minY, maxY, (minY + maxY) * 0.5, Math.Max(1, maxY - minY), t));
        }
        if (items.Count == 0) return "";
        items.Sort((a, b) => a.cy.CompareTo(b.cy));

        // Aynı yatay satırdaki parçaları birleştir.
        var rows = new System.Collections.Generic.List<(double minX, double minY, double maxY, double h, string text)>();
        var currentRow = new System.Collections.Generic.List<(double x, double minY, double maxY, double cy, double h, string text)> { items[0] };
        void FlushRow()
        {
            currentRow.Sort((a, b) => a.x.CompareTo(b.x));
            double rMinX = currentRow[0].x;
            double rMinY = currentRow.Min(i => i.minY);
            double rMaxY = currentRow.Max(i => i.maxY);
            double rH = currentRow.Max(i => i.h);
            rows.Add((rMinX, rMinY, rMaxY, rH, string.Join(" ", currentRow.Select(i => i.text))));
        }

        for (int i = 1; i < items.Count; i++)
        {
            var prev = currentRow[0];
            var cur = items[i];
            if (Math.Abs(cur.cy - prev.cy) <= Math.Max(prev.h, cur.h) * 0.55)
            {
                currentRow.Add(cur);
            }
            else
            {
                FlushRow();
                currentRow.Clear();
                currentRow.Add(cur);
            }
        }
        FlushRow();

        var sb = new StringBuilder();
        for (int i = 0; i < rows.Count; i++)
        {
            var cur = rows[i];
            if (i > 0)
            {
                var prev = rows[i - 1];
                double gap = cur.minY - prev.maxY;
                double lh = Math.Min(prev.h, cur.h);
                bool bigGap = gap > lh * 1.15;
                bool titleBreak = prev.h > cur.h * 1.38 && prev.text.Length <= 45;
                if (bigGap || titleBreak)
                    sb.Append('\n');
                else if (sb.Length > 1 && sb[^1] == '-' && char.IsLetter(sb[^2]))
                    sb.Length--;
                else
                    sb.Append(' ');
            }
            sb.Append(cur.text);
        }
        return sb.ToString();
    }
}
