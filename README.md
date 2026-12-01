# PcCompanion

Windows PC'yi tablet/telefondan izleyen ve kontrol eden companion sunucusu.
Mimari: [docs/architecture.md](docs/architecture.md) · Protokol: [docs/protocol.md](docs/protocol.md) · Düzen: [docs/layout.md](docs/layout.md)

## Durum

| Faz | Kapsam | Durum |
|---|---|---|
| 1 | .NET sunucu, LibreHardwareMonitor sensörleri, WebSocket yayını | ✅ |
| 2 | ES5 web istemcisi (eski iPad), JSON düzen, canlı senkron | ✅ |
| 3 | Eşleştirme, medya, ses/Discord, kısayollar, AI kota | ✅ |
| 4 | Fan kontrolü (anakart + ekran kartı), RGB (OpenRGB) | ✅ (Lian Li doğrudan USB yok, bkz. mimari) |
| 5 | Sürükle-bırak tasarımcı + ayarlar (`/admin/`) | ✅ |
| 6 | Android APK + `adb reverse` | — |

## Kurulum paketi (son kullanıcı)

```powershell
.\installer\build.ps1
```

Çıktı: `artifacts\installer\PcCompanion-Setup-<sürüm>.exe` (~45 MB, .NET içinde). Tek kurulumda:

- Sunucu + web arayüzü → `Program Files\PcCompanion`
- **PawnIO** sürücüsü (CPU sıcaklığı/saat/güç) — kurulu değilse resmi GitHub sürümünden indirilir,
  SHA-256 doğrulanır, sessiz kurulur
- Güvenlik duvarı izni (yalnız Özel ağlar)
- Oturum açılınca **yönetici olarak, UAC sorusu olmadan** arka planda başlatma (zamanlanmış görev)
- Düzen ve ayarlar: `C:\ProgramData\PcCompanion\config`, loglar: `C:\ProgramData\PcCompanion\logs`
- Başlat menüsü: "PcCompanion'ı başlat", "Paneli aç", "Ayarlar klasörü"

Kaldırma: görev, güvenlik duvarı kuralı ve program silinir; PawnIO ve ayarlar korunur.

## Çalıştırma (geliştirme)

Gereken: .NET 10 SDK. RGB için bir kez: `.\installer\get-openrgb.ps1` (OpenRGB'yi `tools\openrgb`'ye indirir,
özeti doğrular; sunucu onu kendisi başlatır).

En kolayı: proje klasöründeki **`baslat.bat`** dosyasına çift tıkla (yönetici için sağ tık →
Yönetici olarak çalıştır). Terminalden, hangi klasörde olursan ol:

```powershell
dotnet run --project "C:\Users\PC\Documents\claude\mobil-uygulama\src\PcCompanion.Server"
```

Sunucu `http://0.0.0.0:8770` dinler; ilk açılışta Windows Güvenlik Duvarı izin isteyebilir.
Konsolda tabletin tarayıcısında açılacak `http://<LAN-IP>:8770/` adresleri yazılır.
iPad'de Safari → Paylaş → **Ana Ekrana Ekle** ile tam ekran uygulama gibi açılır.

**Tablet eşleştirme:** Butonlar (medya, kısayollar, ses) ilk kullanımda eşleştirme ister.
Tablette "Kod iste" → PC'deki sunucu penceresinde (veya PC'de açık panelde) görünen 6 haneli kodu
girin. Bir kez yapılır. Cihazı iptal etmek: ayar ekranı → Cihazlar.

**Ayar ekranı (PC'de): http://localhost:8770/admin/** — sürükle-bırak düzen tasarımcısı (widget ekle,
taşı, boyutlandır; buton ikonu, resim yükleme, ikon boyutu, eylem), ayarlar ve kısayollar, eşleştirilmiş
cihazlar. Yalnızca bu PC'den açılır. Kaydedince tabletler anında güncellenir.
Elle düzenlemek istersen: `config/layout.json`, `config/settings.json`.

CPU sıcaklığı, voltaj ve fan sensörleri için terminali **yönetici olarak** açıp çalıştırın.

Yalnızca bu PC'den erişim (güvenlik duvarı sorusu olmadan):

```powershell
dotnet run --project src/PcCompanion.Server -- --Server:Urls=http://127.0.0.1:8770
```

Ayarlar: `src/PcCompanion.Server/appsettings.json` (`Server`, `Sensors` bölümleri).
