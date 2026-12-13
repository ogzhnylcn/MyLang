using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Text;
using System.Threading;

namespace MyLang;

/// <summary>"MyLang.exe --selftest çıktı.txt": OCR, filtre ve çeviri motorlarını dener.</summary>
internal static class SelfTest
{
    public static int Run(string outFile)
    {
        var sb = new StringBuilder();
        void W(string s) => sb.AppendLine(s);
        int fails = 0;

        try
        {
            W("Yüklü OCR dilleri: " + OcrService.AvailableLanguages);
            var ocr = OcrService.Create("en-US");
            W(ocr == null ? "OCR: BAŞLATILAMADI" : $"OCR dili: {ocr.LanguageTag} (yedek: {ocr.IsFallback}), azami boyut {OcrService.MaxDimension}");

            const string expected = "I never thought we'd make it this far, Arthur.";
            if (ocr != null)
            {
                using var img = RenderSubtitle(expected, 1000, 70, 30);
                // Gerçek akıştaki gibi 2.5x büyütüp her filtreyle dene.
                using var scaled = new Bitmap(2500, 175, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(img, 0, 0, 2500, 175);
                }
                foreach (PreprocessMode m in Enum.GetValues<PreprocessMode>())
                {
                    var sw = Stopwatch.StartNew();
                    var frame = ScreenCapturer.Process(scaled, m, 170);
                    double pre = sw.Elapsed.TotalMilliseconds;
                    string text = ocr.RecognizeAsync(frame).GetAwaiter().GetResult();
                    // ikinci okuma: ısınmış motor süresi
                    sw.Restart();
                    text = ocr.RecognizeAsync(frame).GetAwaiter().GetResult();
                    double ms = sw.Elapsed.TotalMilliseconds;
                    double sim = Pipeline.Similarity(text.ToLowerInvariant(), expected.ToLowerInvariant());
                    if (sim < 0.85) fails++;
                    W($"OCR [{m}] ön işleme {pre:0} ms, OCR {ms:0} ms, benzerlik {sim:P0}: \"{text}\"");
                }

                // Değişim filtresi: aynı kare -> değişmedi, farklı kare -> değişti.
                var f1 = ScreenCapturer.Process(img, PreprocessMode.BrightText, 170);
                var f2 = ScreenCapturer.Process(img, PreprocessMode.BrightText, 170);
                using var img2 = RenderSubtitle("Get down!", 1000, 70, 30);
                var f3 = ScreenCapturer.Process(img2, PreprocessMode.BrightText, 170);
                bool same = !ScreenCapturer.HasChanged(f1.Signature, f2.Signature);
                bool diff = ScreenCapturer.HasChanged(f1.Signature, f3.Signature);
                if (!same || !diff) fails++;
                W($"Değişim filtresi: aynı kare={(same ? "OK" : "HATA")}, farklı kare={(diff ? "OK" : "HATA")}");

                // Anlık kutu çevirisi: çok paragraflı eşya açıklaması OCR testi
                using var cardImg = RenderItemCard();
                var cropFrame = ScreenCapturer.PrepareCrop(cardImg, new Rectangle(20, 20, 560, 220), OcrService.MaxDimension);
                string para = ocr.RecognizeParagraphsAsync(cropFrame).GetAwaiter().GetResult();
                bool paraOk = para.Contains("Wiggenweld", StringComparison.OrdinalIgnoreCase) &&
                              para.Contains("health", StringComparison.OrdinalIgnoreCase) &&
                              para.Contains('\n');
                if (!paraOk) fails++;
                W($"Paragraf OCR: {(paraOk ? "OK" : "HATA")} -> \"{para.Replace("\n", " / ")}\"");
            }

            double s = Pipeline.Similarity("i never thought we d make it this far", "i never thougnt we d make it this far");
            W($"Benzerlik (tek harf hatası): {s:P0} -> {(s >= 0.88 ? "aynı cümle (OK)" : "HATA")}");
            if (s < 0.88) fails++;

            // Gürültü filtresi testleri
            var textCases = new (string txt, bool want)[]
            {
                ("II", false), ("lll", false), ("I l a", false), ("a I o l", false), ("1 2 3", false),
                ("No!", true), ("Go!", true), ("OK", true), ("I am a man.", true), (expected, true),
            };
            int txtFails = 0;
            foreach (var (txt, want) in textCases)
                if (Pipeline.LooksLikeText(txt) != want) { txtFails++; fails++; W($"Gürültü filtresi HATA: \"{txt}\" beklenen={want}"); }
            W($"Gürültü filtresi ({textCases.Length} durum): {(txtFails == 0 ? "TÜMÜ OK" : $"{txtFails} HATA")}");

            // 429 soğuma testi
            var coolSettings = new AppSettings();
            var coolSvc = new TranslationService(coolSettings);
            coolSvc.MarkRateLimited("Google");
            bool coolOk = coolSvc.IsCoolingDown("Google") && !coolSvc.IsCoolingDown("Bing");
            coolSvc.ClearCooldown("Google");
            coolOk = coolOk && !coolSvc.IsCoolingDown("Google");
            if (!coolOk) fails++;
            W($"429 soğuma mekanizması: {(coolOk ? "OK" : "HATA")}");

            // Sabit kutu değişim kontrolü (görev sayacı 1/3 -> 2/3 yakalanmalı, ufak OCR hatası göz ardı edilmeli)
            bool pinSameOk = PinnedRegion.SameText("Find Sebastian in the Undercroft", "Find Sebastlan in the Undercroft")
                             && !PinnedRegion.SameText("Defeat Dugbogs (1/3)", "Defeat Dugbogs (2/3)");
            if (!pinSameOk) fails++;
            W($"Sabit kutu görev değişim kontrolü: {(pinSameOk ? "OK" : "HATA")}");

            // Oyun profilleri: eski ayar göçü + profil ekleme/geçiş/sabit kutu ayrımı
            var profTest = new AppSettings { Region = new RegionRect { X = 100, Y = 800, Width = 1200, Height = 120 }, FontSize = 28 };
            profTest.EnsureProfiles();
            var hogwarts = profTest.GetActiveProfile();
            hogwarts.Name = "Hogwarts Legacy";
            profTest.ActiveProfile = "Hogwarts Legacy";
            hogwarts.PinnedRegions.Add(new RegionRect { X = 40, Y = 400, Width = 320, Height = 100 });
            var rdr2 = profTest.CreateProfile("RDR2");
            profTest.ApplyProfile(rdr2);
            profTest.Region = new RegionRect { X = 200, Y = 900, Width = 1000, Height = 90 };
            profTest.FontSize = 24;
            profTest.SyncToActiveProfile();
            profTest.ApplyProfile(hogwarts);
            bool profOk = profTest.Region?.X == 100 && profTest.FontSize == 28 && profTest.GetActiveProfile().PinnedRegions.Count == 1
                          && rdr2.Region?.X == 200 && rdr2.FontSize == 24 && rdr2.PinnedRegions.Count == 0;
            if (!profOk) fails++;
            W($"Oyun profilleri testi: {(profOk ? "OK" : "HATA")}");

            // Sürüm karşılaştırma testi
            var v1 = Updater.ParseVersion("v1.0.0");
            var v2 = Updater.ParseVersion("v1.1.0");
            bool verOk = v1 != null && v2 != null && v2 > v1 && Updater.CurrentVersion == v1;
            if (!verOk) fails++;
            W($"Güncelleme sürüm testi ({Updater.CurrentVersionText}): {(verOk ? "OK" : "HATA")}");

            var settings = new AppSettings();
            var ts = new TranslationService(settings);
            foreach (var t in ts.Engines)
            {
                if (!t.IsAvailable) { W($"{t.Name}: atlandı (anahtar yok)"); continue; }
                for (int i = 0; i < 2; i++)
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        var r = t.TranslateAsync(expected, "auto", "tr", CancellationToken.None).GetAwaiter().GetResult();
                        W($"{t.Name} #{i + 1}: {sw.ElapsedMilliseconds} ms -> \"{r}\"");
                    }
                    catch (Exception ex)
                    {
                        W($"{t.Name} #{i + 1}: HATA {ex.GetType().Name}: {ex.Message}");
                        fails++;
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            W("BEKLENMEYEN: " + ex);
            fails++;
        }

        W(fails == 0 ? "SONUÇ: TÜMÜ GEÇTİ" : $"SONUÇ: {fails} sorun");
        File.WriteAllText(outFile, sb.ToString(), Encoding.UTF8);
        return fails == 0 ? 0 : 1;
    }

    /// <summary>Oyun benzeri: renkli/gürültülü arka plan üstünde gölgeli beyaz altyazı.</summary>
    private static Bitmap RenderSubtitle(string text, int w, int h, float size)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(60, 80, 50), Color.FromArgb(110, 90, 70), 20f))
            g.FillRectangle(bg, 0, 0, w, h);
        var rnd = new Random(1);
        for (int i = 0; i < 60; i++)
        {
            using var p = new SolidBrush(Color.FromArgb(rnd.Next(40, 110), rnd.Next(60, 120), rnd.Next(40, 100)));
            g.FillEllipse(p, rnd.Next(w), rnd.Next(h), rnd.Next(10, 60), rnd.Next(10, 40));
        }
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        using var font = new Font("Segoe UI", size, FontStyle.Regular, GraphicsUnit.Pixel);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        var rect = new RectangleF(0, 0, w, h);
        using var shadow = new SolidBrush(Color.FromArgb(200, 0, 0, 0));
        g.DrawString(text, font, shadow, new RectangleF(2, 2, w, h), sf);
        g.DrawString(text, font, Brushes.White, rect, sf);
        return bmp;
    }

    private static Bitmap RenderItemCard()
    {
        var bmp = new Bitmap(600, 260, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(24, 28, 34));
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        using var title = new Font("Segoe UI", 26, FontStyle.Bold, GraphicsUnit.Pixel);
        using var body = new Font("Segoe UI", 18, FontStyle.Regular, GraphicsUnit.Pixel);
        g.DrawString("Wiggenweld Potion", title, Brushes.Gold, 30, 30);
        g.DrawString("Restores a portion of your", body, Brushes.White, 30, 90);
        g.DrawString("health when consumed.", body, Brushes.White, 30, 118);
        g.DrawString("Cost: 100 Galleons", body, Brushes.LightGreen, 30, 175);
        return bmp;
    }
}
