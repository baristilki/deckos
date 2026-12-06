<p align="center">
  <img src="web/brand/icon-192.png" width="96" alt="DeckOS">
</p>

<h1 align="center">DeckOS</h1>

<p align="center">
  Bilgisayarını eski bir iPad'den, tabletten ya da telefondan izle ve yönet.<br>
  Sensörler, fanlar, RGB ışıklar, medya, ses, kısayollar — tek panelde, uygulama kurmadan, tarayıcıdan.
</p>

<p align="center">
  <a href="https://github.com/baristilki/deckos/releases/latest"><img src="https://img.shields.io/github/v/release/baristilki/deckos?label=s%C3%BCr%C3%BCm&color=c8ff3e&labelColor=0d1114" alt="Sürüm"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-4f8cff?labelColor=0d1114" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/panel-iPad%20%C2%B7%20Android%20%C2%B7%20taray%C4%B1c%C4%B1-a78bfa?labelColor=0d1114" alt="Panel">
  <a href="LICENSE"><img src="https://img.shields.io/badge/lisans-MIT-3ecf8e?labelColor=0d1114" alt="MIT"></a>
</p>

<p align="center">
  <a href="https://github.com/baristilki/deckos/releases/latest"><b>⬇ DeckOS-Setup.exe indir</b></a>
</p>

<p align="center">
  <img src="docs/screenshots/pulse-sistem.png" alt="DeckOS paneli — Sistem sayfası (Pulse teması)" width="900">
</p>

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/pulse-kontrol.png" alt="Kontrol: medya, oyunlar, kısayollar"><br><sub><b>Kontrol</b> — çalan şarkı, afişli oyun başlatıcı, mikrofon / Discord / kısayol tuşları</sub></td>
    <td width="50%"><img src="docs/screenshots/pulse-fanlar.png" alt="Fanlar"><br><sub><b>Fanlar</b> — anakart, ekran kartı ve Lian Li kablosuz fanlar; hazır ayarlar ve ısıya göre eğri</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/pulse-isiklar.png" alt="Işıklar"><br><sub><b>Işıklar</b> — RAM, ekran kartı, anakart, klavye, fare ve Lian Li fanlar tek yerden</sub></td>
    <td><img src="docs/screenshots/admin-tasarimci.png" alt="Tasarımcı"><br><sub><b>Tasarımcı</b> — bilgisayarda sürükle-bırak ile kendi sayfalarını kur</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/fable-sistem.png" alt="Fable teması"><br><sub><b>Fable</b> teması</sub></td>
    <td><img src="docs/screenshots/classic-sistem.png" alt="Klasik tema"><br><sub><b>Klasik</b> tema</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/admin-baglan.png" alt="Bağlan sayfası"><br><sub><b>Bağlan</b> — tablet adresi, iPad ve Android için tam ekran rehberi, güncelleme</sub></td>
    <td align="center"><img src="docs/screenshots/telefon-sistem.png" alt="Telefonda" width="260"><br><sub><b>Telefonda</b> — dikey ekranda düzen kendiliğinden döner</sub></td>
  </tr>
</table>

> **English summary:** DeckOS turns any old tablet or phone into a Stream-Deck-like control panel for a
> Windows PC. A small .NET server on the PC exposes hardware sensors, fan control (motherboard, NVIDIA GPU,
> Lian Li wireless fans), RGB lighting (OpenRGB + Lian Li wireless), media/audio controls and shortcuts over
> WebSocket. The panel is plain ES5 web code, so it runs even on an iPad mini with iOS 9. A drag-and-drop
> designer lets you build your own pages. The UI and docs are in Turkish.

---

## Neye yarar?

Masanın yanındaki eski bir tablet ya da telefon, bilgisayarın için ikinci bir kontrol ekranına dönüşür:

- Oyun oynarken **CPU/GPU ısısını, yükünü, fan devirlerini** görürsün.
- Tek dokunuşla **müziği** durdurur, **mikrofonu** kapatır, **Discord**'da sessize alırsın.
- **Fan hızlarını** ve **tüm RGB ışıklarını** (RAM, ekran kartı, klavye, fare, anakart, Lian Li fanlar)
  üretici programlarına ihtiyaç duymadan tek yerden yönetirsin.
- Program açan, site açan, tuş kombinasyonu gönderen **kısayol butonları** kurarsın.
- Panelin görünümünü bilgisayardaki **sürükle-bırak tasarımcıyla** kendin düzenlersin.

Uygulama mağazası, hesap, bulut yok: her şey yerel ağında, kendi bilgisayarında çalışır.

## Özellikler

| Alan | Neler var |
|---|---|
| **Sensörler** | CPU / GPU yük, ısı, saat, güç; RAM ve VRAM kullanımı; ağ hızı; diskler. Isıya göre renk değiştiren kartlar, son 60 sn grafiği. |
| **Fanlar** | Anakart fan başlıkları ve NVIDIA ekran kartı fanları: hazır ayarlar (Oto / Sessiz / Dengeli / Performans / Maks), fan başına hız. Aşırı ısı koruması (CPU/GPU 85 °C'de %100). Fanlara kendi isimlerini verme. |
| **Lian Li kablosuz fanlar** | L-Connect olmadan: devir okuma, hız, "CPU / GPU / ikisinin ısısına göre hızlan" eğrisi, RGB efektleri, LCD ekran parlaklığı / kapatma. |
| **RGB ışıklar** | OpenRGB üzerinden RAM, ekran kartı, klavye, fare, anakart ARGB. Cihaz başına aç/kapat, renk, parlaklık, efekt; tüm cihazlarda **senkron** yazılım efektleri (Nefes, Spektrum, Gökkuşağı, Dalga) ve hız ayarı; "Tümü" kilidi. Işıkları ezen üretici programlarını (MSI Mystic Light, Logitech G HUB) isteğe bağlı kapatma. |
| **Medya ve ses** | Çalan şarkı (kapak, ilerleme, önceki/oynat/sonraki), ses seviyesi, hoparlör ve mikrofon aç/kapat, Discord sessiz/sağır. |
| **Kısayollar** | Program, uygulama bağlantısı (`steam://`), web sitesi, tuş/makro, metin yazdırma. |
| **Saat ve hava durumu** | Tarih/saat, konuma göre hava durumu (Open-Meteo, anahtar gerekmez). |
| **AI kota** | Claude Code (saatlik/haftalık limit ya da yerel tahmin) ve Codex kullanımı. |
| **Tasarımcı ve ayarlar** | `http://localhost:8770/admin/`: widget ekle/taşı/boyutlandır, sayfaları aç/kapat, buton ikonu (60 hazır ikon ya da kendi resmin), ikon boyutu ve eylemi; tüm ayarlar formdan; eşleştirilmiş cihazlar. |
| **Oyunlar** | Steam ve Riot oyunları kendiliğinden bulunur; afişleriyle tek dokunuşta başlatma. |
| **İşlemler** | Çalışan programlar kendi ikonlarıyla; program başına CPU, RAM ve GPU (Görev Yöneticisi ile aynı ölçüm). Aynı programın işlemleri tek satırda; arka plandaki Windows hizmetleri gizli. Dokununca onaylı "Görevi sonlandır". |
| **Temalar** | Pulse, Fable ve Klasik; tasarımcıdan tek tıkla. |
| **Saatin yanında simge** | Ayarlar, tablet bağlama rehberi, adresi kopyala, kapat. Eşleştirme kodu Windows bildirimi olarak gelir. Uykudan dönünce ışıklar yeniden uygulanır. |
| **Otomatik güncelleme** | Yeni sürüm GitHub'dan denetlenir, SHA-256 ile doğrulanıp sessizce kurulur (ayarlardan kapatılabilir). |
| **Güvenlik** | Yeni cihaz bilgisayardaki bildirime tıklanarak (ya da 6 haneli kodla) eşleşir; ayar ekranı yalnızca bilgisayarın kendisinden açılır. |

## Desteklenen cihazlar

**Panel (istemci):** tarayıcısı olan her şey.

- iPad / iPhone — **iOS 9.3.5'e kadar eski cihazlar dahil** (ör. iPad mini). Safari → Paylaş →
  *Ana Ekrana Ekle* ile tam ekran uygulama gibi açılır.
- Android tablet ve telefonlar, bilgisayar tarayıcıları.
- Dikey ekranda düzen otomatik döner.

**Sunucu (bilgisayar):** Windows 10 / 11 (64 bit).

**Donanım** — denenmiş olanlar kalın:

| Tür | Destek |
|---|---|
| Sensörler | LibreHardwareMonitor'ün desteklediği her şey (Intel/AMD CPU, NVIDIA/AMD/Intel GPU, çoğu anakart). **AMD Ryzen 7 9800X3D, MSI MAG X870 Tomahawk, RTX 3080 Ti** |
| Anakart fanları | LibreHardwareMonitor'ün yazabildiği SuperIO çipleri. **Nuvoton NCT6687D (MSI)** — BIOS'a bırakılamayan çipte yazılım eğrisi |
| Ekran kartı fanları | NVIDIA (**EVGA RTX 3080 Ti FTW3**) |
| Lian Li kablosuz | UNI FAN SL V3 / SL V3 LCD / TL LCD Wireless (alıcı 0416:8040/8041) — **4 grup / 7 fan ile denendi**. Protokol diğer kablosuz modelleri de kapsar, denenmedi. |
| RGB (OpenRGB) | OpenRGB'nin desteklediği yüzlerce cihaz. **Kingston Fury DDR5, EVGA RTX 3080 Ti FTW3, Logitech G502 X Plus / G512, MSI Mystic Light (X870)** |

> MSI anakart ARGB çıkışları OpenRGB üzerinden saniyede ~5–6 kez güncellenebiliyor: hızlı efektler
> adım adım görünür. Bu bir donanım/sürücü sınırıdır.

## Kurulum

### Hazır kurulum

**[Son sürümü indir → DeckOS-Setup.exe](https://github.com/baristilki/deckos/releases/latest)**

Tek kurulum: sunucu + web arayüzü, PawnIO sürücüsü (CPU ısısı için), OpenRGB, güvenlik duvarı izni ve
oturum açılınca yönetici olarak arka planda başlatma. Kurulumdan sonra DeckOS saatin yanında simge olarak
çalışır. Paket imzasız olduğu için Windows SmartScreen uyarabilir: **Ek bilgi → Yine de çalıştır**.
Kurulum paketini kendin üretmek için: `installer/build.ps1` (Inno Setup gerekir).

### Kaynaktan çalıştırma

Gerekenler: **.NET 10 SDK**, Windows 10/11.

```powershell
git clone https://github.com/<kullanıcı>/deckos.git
cd deckos
.\installer\get-openrgb.ps1        # RGB için bir kez: OpenRGB'yi indirir ve özetini doğrular
```

Sonra `baslat.bat`'a **sağ tık → Yönetici olarak çalıştır**: derler ve arka planda başlatır (konsol penceresi kalmaz). CPU ısısı, fan kontrolü ve RAM/anakart ışıkları
yönetici yetkisi ve [PawnIO](https://github.com/namazso/PawnIO.Setup) sürücüsü ister.

Sunucu açılınca saatin yanında **DeckOS simgesi** çıkar:

- **Çift tık / Ayarlar:** ayar ekranını tarayıcıda açar.
- **Tablet / telefon bağla:** bağlanma adresi, iPad ve Android için tam ekran rehberi.
- **Adresi kopyala:** tabletinde açacağın `http://deckos.local` adresi.
- **Kapat:** sunucuyu kapatır; durdurduğu üretici servis ve programlarını geri açar.

Uykudan dönünce ışık ayarları kendiliğinden yeniden uygulanır.

### İlk kullanım

1. Tabletin tarayıcısında `http://deckos.local` adresini aç. Açılmazsa (bazı Android telefonlar `.local` adını tanımaz)
   `http://<bilgisayarın-IP>:8770/` adresini kullan. Güvenlik duvarı izni DeckOS açılırken kendiliğinden eklenir.
2. Cihaz ilk açılışta **eşleştirme** ister ve bilgisayarda bildirim çıkar: bildirime tıklayınca cihaz
   kod yazmadan eşleşir (ya da bildirimdeki 6 haneli kodu cihaza yaz). Bir kez yapılır.
3. Bilgisayarda `http://localhost:8770/admin/` → düzeni, ayarları ve kısayolları kendine göre düzenle.

### Üretici programlarıyla birlikte kullanım

Aynı donanımı aynı anda iki program yönetemez:

- **Lian Li L-Connect 3:** DeckOS kablosuz alıcıyı kullanırken kapalı olmalı.
  `tools\rgb-conflicts\lconnect.ps1 kapat` / `ac`.
- **MSI Center (Mystic Light), Logitech G HUB:** ışıkları geri ezer.

En kolayı: Ayarlar → **Üretici yazılımları** → "DeckOS açıkken durdur". Listedeki servis ve programlar
DeckOS açıkken durur, simgeden "Kapat" deyince geri açılır (Windows kapanırken açılmaz; açılışta kendileri
başlar). Elle yönetmek için: `tools\rgb-conflicts\lconnect.ps1` ve `msi-center.ps1` (`ac` / `kapat`).

### Claude limitleri (isteğe bağlı)

Claude Code'un gerçek saatlik/haftalık limit yüzdesi yalnızca terminaldeki Claude Code oturumunun
durum satırından gelir. `~/.claude/settings.json`:

```json
"statusLine": { "type": "command", "refreshInterval": 60,
  "command": "powershell -NoProfile -ExecutionPolicy Bypass -File \"<DeckOS klasörü>\\tools\\claude-statusline.ps1\"" }
```

Terminalde Claude Code açık değilken kart, yerel kayıtlardan **tahmini** kullanımı gösterir.

## Nasıl çalışır?

```
 Tablet / telefon (tarayıcı, ES5)  ──WebSocket──►  DeckOS sunucusu (.NET 10, Windows)
                                                    ├─ LibreHardwareMonitor  → sensörler, anakart/GPU fanları
                                                    ├─ OpenRGB (yerel SDK)   → RGB cihazları
                                                    ├─ WinUSB                → Lian Li kablosuz fan + LCD
                                                    ├─ Windows medya/ses API → medya, ses, mikrofon
                                                    └─ /admin/               → tasarımcı ve ayarlar
```

Ayrıntılar: [mimari](docs/architecture.md) · [protokol](docs/protocol.md) · [düzen dosyası](docs/layout.md)

## Klasörler

```
src/DeckOS.Server     sunucu: WebSocket, REST, ayar ekranı, statik web
src/DeckOS.Core       protokol, olay yolu, komut arayüzleri
src/DeckOS.Hardware   sensörler, fan kontrolü, Lian Li (WinUSB, tinyuz, LCD)
src/DeckOS.Lighting   RGB (OpenRGB), yazılım efektleri, senkron
src/DeckOS.Media / Audio / Shortcuts / Weather / AiQuota
web/                  panel (ES5) ve ayar ekranı (web/admin)
config/               varsayılan düzen ve ayarlar
installer/            kurulum paketi (Inno Setup)
tools/                yardımcı betikler
```

## Teşekkür ve üçüncü taraf

DeckOS şu açık kaynak projeler sayesinde var:

- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) — sensörler ve fan kontrolü (MPL-2.0)
- [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) — RGB cihazları (GPL-2.0; ayrı bir program olarak indirilir ve çalıştırılır, DeckOS'a gömülü değildir)
- [OpenRGB.NET](https://github.com/diogotr7/OpenRGB.NET) — OpenRGB istemci kütüphanesi (MIT)
- [NAudio](https://github.com/naudio/NAudio) — ses (MIT)
- [lian-li-linux](https://github.com/sgtaziz/lian-li-linux) — Lian Li kablosuz protokolü bu projeden C#'a taşındı (MIT)
- [tinyuz](https://github.com/sisong/tinyuz) — sıkıştırma biçimi; uyumlu kodlayıcı C#'a yazıldı (MIT)
- [PawnIO](https://github.com/namazso/PawnIO.Setup) — donanım erişim sürücüsü (kurulumda indirilir)
- [Open-Meteo](https://open-meteo.com/) — hava durumu verisi

Lian Li, MSI, Logitech, Kingston, EVGA, NVIDIA, Claude ve diğer adlar sahiplerinin markalarıdır; DeckOS bu
şirketlerle bağlantılı değildir. Donanım kontrolü kendi sorumluluğunuzdadır (fan ve ısı koruması olsa da).

## Lisans

[MIT](LICENSE)
