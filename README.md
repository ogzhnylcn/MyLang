# MyLang

Oyun içi altyazıları, görev kutularını, harita/dükkân açıklamalarını ve mektupları ekrandan okuyup (Windows WinRT OCR) düşük gecikmeyle Türkçeye çeviren hafif masaüstü aracı.

## Kurulum

[GitHub Releases](https://github.com/ogzhnylcn/MyLang/releases/latest) sayfasından `MyLang-Setup-x.x.x.exe` dosyasını indirip kurabilirsin. Bağımsız kurulumdur — ek olarak .NET kurman gerekmez.

Uygulama her açılışta yeni sürüm kontrolü yapar ve güncelleme geldiğinde tek tıkla kendini güncelleyebilir.

## Özellikler

- **Canlı altyazı çevirisi:** Tıklamaları oyuna geçiren yarı saydam katman; çift katmanlı piksel + metin benzerlik filtresi, gürültü filtresi ve kalıcı disk önbelleği.
- **Ücretsiz çeviri motorları:** Google Translate (~120 ms), otomatik Bing yedeği (429 soğuma korumasıyla) ve isteğe bağlı DeepL API.
- **Anlık kutu çiz-çevir (fare yan tuşu / `Ctrl+Shift+F6`):** Ekranı dondurur (hover ipuçları kaybolmaz), harita, eşya veya mektup metinlerini paragrafları koruyarak çevirir.
- **Sabit kutular (Görev / HUD takibi):** Anlık çeviride `Sabitle` (`P`) dediğinde o bölgeyi saniyede 1 kez izleyip yeni görev geldikçe günceller, menüde gizlenip oyunda 0 ms'de geri gelir.
- **Oyun profilleri:** Her oyun için ayrı altyazı alanı, sabit kutular, filtre, motor ve görünüm ayarları; isteğe bağlı `.exe` ile otomatik profil geçişi.
- **Tüm işaretli alanları göster (`Ctrl+Shift+F8`):** Ekrandaki altyazı ve sabit kutuları aynı anda görüp sürükle-bırak ile taşı, boyutlandır, yeniden çiz veya sil.

## Kısayollar

| Kısayol | İşlev |
|---|---|
| `Ctrl+Shift+F1` | Aktif profilin altyazı alanını seç |
| `Ctrl+Shift+F2` | Çeviriyi başlat / duraklat |
| `Ctrl+Shift+F3` | Çeviriyi gizle / göster |
| `Ctrl+Shift+F4` | Çeviri motorunu değiştir (Google → Bing → DeepL) |
| `Ctrl+Shift+F5` | Görüntü filtresini değiştir |
| Fare ön yan tuşu / `Ctrl+Shift+F6` | Anlık kutu çiz-çevir (ekran donar) |
| `P` *(anlık kart açıkken)* | Çevrilen kutuyu profile sabitle |
| `Ctrl+Shift+F7` | Aktif profildeki sabit kutuları kapat |
| `Ctrl+Shift+F8` *(isteğe bağlı)* | Tüm işaretli alanları ekranda göster / düzenle |

> **Not:** Çeviri katmanının oyunun üstünde görünmesi için oyunu **Pencereli** veya **Çerçevesiz Tam Ekran (Borderless Windowed)** modunda çalıştır.

## Kaynaktan Derleme

```powershell
# Hızlı geliştirme derlemesi
dotnet build MyLang\MyLang.csproj -c Release

# Bağımsız Setup paketi üretme (Inno Setup 6 gerekir)
.\release.ps1 -Version 1.0.0
```

Ayarlar, oyun profilleri ve kalıcı önbellek `%APPDATA%\MyLang\` klasöründe tutulur; güncellemelerde silinmez.
