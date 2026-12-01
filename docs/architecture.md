# DeckOS — Mimari

Windows PC'yi izleyen ve kontrol eden tek bir sunucu (`DeckOS.Server`) ve ona
WebSocket ile bağlanan istemciler (eski iPad Safari, modern tarayıcı, Android WebView).

## Teknoloji kararları

| Katman | Seçim | Not |
|---|---|---|
| Sunucu runtime | **.NET 10 (LTS)** | Talimatta .NET 8 yazıyordu; .NET 8 desteği 10 Kasım 2026'da bitti. Geri dönmek için csproj'lardaki `TargetFramework` değerini `net8.0` yap. |
| HTTP + WebSocket | ASP.NET Core Kestrel (minimal API) | Tek port: statik web istemcisi + REST + `/ws`. Ek kütüphane yok. |
| Sensörler | LibreHardwareMonitorLib | Tek iş parçacığında, ayarlanabilir aralıkla okunur (LHM thread-safe değil). |
| Fan / RGB (Faz 4) | LibreHardwareMonitor (anakart/GPU fanları), OpenRGB SDK (TCP 6742), WinUSB (Lian Li kablosuz alıcı 0416:8040/8041 ve LCD'ler 1CBE:0005/0006) | Lian Li protokolü lian-li-linux'ten (MIT) taşındı; RGB animasyonları tinyuz biçiminde sıkıştırılır. |
| Medya (Faz 3) | Windows GSMTC (`Windows.Media.Control`) | `net10.0-windows10.0.19041.0` TFM gerekir. |
| Ses / Discord (Faz 3) | NAudio CoreAudio + Discord RPC / global hotkey | |
| Web istemcisi (Faz 2) | Saf HTML + CSS + **ES5** JS | iOS 9.3.5 Safari: `var`, `function`, `XMLHttpRequest`, `WebSocket`. Bundler yok. |
| Android (Faz 6) | — | İptal edildi: web paneli Android tarayıcısında ve ana ekran kısayoluyla yeterli. |
| PC ayar arayüzü (Faz 5) | Sunucunun servis ettiği `/admin/` web sayfası (`web/admin/`) + `/api/admin/*` | Yalnız loopback; `X-DeckOS: admin` başlığı, Host ve Origin kontrolü (CSRF / DNS rebinding). Önizlemeler panelin gerçek widget kodu. |

## Klasör yapısı

```
mobil-uygulama/
├─ Directory.Build.props        ortak derleme ayarları
├─ DeckOS.slnx
├─ src/
│  ├─ DeckOS.Core/         protokol zarfı, IEventBus, ICommandHandler — donanım bağımsız
│  ├─ DeckOS.Hardware/     sensörler; fan kontrolü; Lian Li kablosuz (WinUSB) fan, ışık ve LCD
│  ├─ DeckOS.Lighting/     RGB (OpenRGB), yazılım efektleri ve senkron
│  ├─ DeckOS.Server/       ASP.NET Core host: WebSocket hub, REST, statik web, modül kaydı
│  ├─ DeckOS.Media/        (Faz 3) GSMTC medya
│  ├─ DeckOS.Audio/        (Faz 3) mikrofon/kulaklık, Discord
│  ├─ DeckOS.Shortcuts/    (Faz 3) exe/URI/URL başlatma, klavye makroları
│  ├─ DeckOS.AiQuota/      (Faz 3) Claude Code / Codex kota takibi
│  └─ DeckOS.Weather/      hava durumu (Open-Meteo)
├─ web/                          ES5 istemci (Faz 2)
├─ config/                       layout.json, settings.json (Faz 5)
└─ docs/                         mimari, protokol
```

## Çekirdek fikir: topic + command

Her modül sunucuya iki şey kaydeder:

1. **State topic'leri** — `IEventBus.PublishState("sensors.values", snapshot)`.
   Sunucu son değeri saklar (retained). Yeni bağlanan istemci abone olduğu anda son
   durumu alır; beklemesi gerekmez. Mesaj bir kez serialize edilir, tüm abonelere aynı
   byte dizisi gönderilir.
2. **Komutlar** — `ICommandHandler` önek ile kaydolur (`media.`, `audio.`, `rgb.` ...).
   İstemci `{"type":"cmd","action":"media.playPause"}` gönderir, router doğru handler'a iletir.

Yeni bir özellik eklemek = yeni modül projesi + `services.AddXxxModule()` satırı.
Sunucu ve istemci protokolü değişmez.

## Performans kuralları

- Sensör okuma tek bir arka plan döngüsünde (`PeriodicTimer`); varsayılan 1000 ms.
- Sensör değerleri **katalog + değer dizisi** olarak yayınlanır: sensör adları/birimleri
  yalnızca katalogda (`sensors.catalog`), her tick'te sadece sayı dizisi (`sensors.values`).
- Her bağlantının kendi gönderim kuyruğu var (sınırlı, en eskiyi düşürür). Yavaş bir
  istemci diğerlerini veya sensör döngüsünü bekletmez. State mesajları tam anlık görüntü
  olduğundan düşen eski mesaj veri kaybı yaratmaz.

## Bağlantı modları

| Mod | Adres | Faz |
|---|---|---|
| Wi-Fi | `ws://<PC-LAN-IP>:8770/ws` | 1 |
| USB (Android) | `adb reverse tcp:8770 tcp:8770` → `ws://localhost:8770/ws` | 6 |
| Tarayıcı | `http://<PC-LAN-IP>:8770/` | 2 |

## Güvenlik (açık konu)

Faz 1 yalnızca okuma yapar (sensör verisi). Faz 3'te exe başlatma ve klavye makroları
geleceği için LAN'daki herkesin komut gönderebilmesi kabul edilemez. Faz 3'ten önce:
eşleştirme kodu + cihaz başına token, `cmd` mesajlarında zorunlu kimlik doğrulama.

## Fan kontrolü (Faz 4)

Anakart fan başlıkları LibreHardwareMonitor üzerinden (bu PC'de MSI + Nuvoton NCT6687D-R) kontrol edilir.
Ekran kartı fanları da (NVIDIA/AMD, LHM üzerinden): alt sınır %30, GPU 85 °C'de %100, "Oto" sürücüye geri bırakır
(NVIDIA'da sorunsuz çalışıyor). Hazır ayarlar (Sessiz/Dengeli...) ekran kartına ve pompaya dokunmaz.
Lian Li hub'ı "anakart senkronu"ndaysa onun fanları da bağlı olduğu başlığı izler.
Lian Li hub'ına doğrudan USB ile yazılmaz: bu PC'deki fanlar 4× ekranlı UNI FAN SL V3 (L-Connect logu
`Slv3.log`), hub `187C:100C` ("Hub Controller") talimattaki UNI HUB'dan (`0CF2`) farklı, protokolü belgelenmemiş
(ekranlara video akışı da var) ve L-Connect 3 onu yönetiyor.

Güvenlik: başlık başına alt sınır (pompa %60, CPU %25, kasa %20), CPU 85 °C'de yönetilen fanlar %100,
kapanışta BIOS'a bırakma. NCT6687D'de LHM'nin BIOS'a bırakma komutu etkisiz (fan son değerde takılır);
bu 8 sn içinde ölçülür ve o çipte "Oto" = DeckOS'ın sıcaklık eğrisi olur, kapanışta %70'te bırakılır.
Denetleyici değeri kademeli uygular (≈%2/sn) ve yazılım değerini geri çekebildiği için her saniye yeniden yazılır.

## RGB (Faz 4)

OpenRGB 1.1 (GPL-2.0, değiştirilmeden) ayrı program olarak çalışır; DeckOS onunla yalnızca SDK protokolüyle
(OpenRGB.NET, `127.0.0.1:6742`) konuşur. Sunucu, OpenRGB çalışmıyorsa onu arka planda başlatır
(`--server --server-host 127.0.0.1 --noautoconnect --localconfig`) ve kapanırken kapatır. Yönetici olarak
başlatıldığı için SMBus cihazlarını (RAM) da görür. Bu PC'de: Kingston Fury DDR5, EVGA RTX 3080 Ti FTW3,
Logitech G502 X Plus, G512. MSI Mystic Light'ın ARGB başlıklarında LED tanımlı değil (gizlenir); Lian Li SL V3
OpenRGB'de yok, L-Connect'te kalır. Geliştirme: `installer\get-openrgb.ps1` → `tools\openrgb` (git dışı);
kurulum paketi `{app}\openrgb`'ye lisans ve kaynak bilgisiyle koyar.

## Yönetici yetkisi

LibreHardwareMonitor'ın CPU sıcaklığı, voltaj ve fan gibi sensörleri çoğu sistemde
**yönetici yetkisi** ister. Sunucu yetkisiz çalışırsa bu sensörler eksik gelir; `hello`
mesajındaki `elevated` alanı bunu istemciye bildirir. Faz 4 (fan yazma) yönetici gerektirir.
