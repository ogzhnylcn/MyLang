# Canlı Çevirici

Oyun altyazılarını ekrandan okuyup (Windows OCR) anında Türkçeye çeviren hafif bir masaüstü aracı.

## Çalıştırma

```
CanliCevirici\bin\Release\net11.0-windows10.0.19041.0\CanliCevirici.exe
```

Yeniden derlemek için: `cd CanliCevirici; dotnet build -c Release`

## Kullanım

1. Oyunu **pencereli** veya **çerçevesiz tam ekran** modunda aç.
2. Uygulamayı başlat: doğrudan **Ayarlar ve Profiller** arayüzü açılır (çeviri **duraklatılmış** başlar).
3. Arayüzü kapattığında uygulama sistem tepsisine küçülür. Çeviriyi istediğin zaman **`Ctrl+Shift+F2`** ile başlatıp duraklatabilirsin.

| Kısayol | İşlev |
|---|---|
| Ctrl+Shift+F1 | Altyazı alanını yeniden seç |
| Ctrl+Shift+F2 | Çeviriyi başlat / duraklat |
| Ctrl+Shift+F3 | Çeviriyi gizle / göster |
| Ctrl+Shift+F4 | Çeviri motorunu değiştir (Google → Bing → DeepL) |
| Ctrl+Shift+F5 | Görüntü filtresini değiştir |
| Fare ön yan tuşu (veya Ctrl+Shift+F6) | Anlık kutu çiz-çevir (harita, dükkân, mektup vb.) |
| Ctrl+Shift+F7 | Sabitlenmiş kutuları kapat |

Sistem tepsisindeki **TR** simgesi:
- **Çift tıkla** (veya `.exe`'ye tekrar tıkla): ayar arayüzünü geri açar.
- **Sağ tıkla:** sadece oyun profili değiştirme ve Çıkış menüsü açılır.

## İpuçları

- Altyazı okunmuyorsa **Ctrl+Shift+F5** ile filtreyi değiştir. Oyun sahnesi karışıksa "Parlak yazı ayıkla" filtresi beyaz/sarı altyazılar için en iyisidir.
- Çeviri motorları ücretsiz: **Google** (varsayılan, ~110 ms), **Bing** (yedek, ~1 sn). Biri hata verirse otomatik olarak diğerine geçilir.
- **DeepL** isteğe bağlı: Ayarlar → **Çeviri & Hız** sekmesinden DeepL API anahtarını (`xxxx:fx`) girip seçebilirsin.
- Ayarlar ve günlük: `%APPDATA%\CanliCevirici\`
