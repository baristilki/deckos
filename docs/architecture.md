# PcCompanion — Mimari

Windows PC'yi izleyen ve kontrol eden tek bir sunucu (`PcCompanion.Server`) ve ona
WebSocket ile bağlanan istemciler (eski iPad Safari, modern tarayıcı, Android WebView).

## Teknoloji kararları

| Katman | Seçim | Not |
|---|---|---|
| Sunucu runtime | **.NET 10 (LTS)** | Talimatta .NET 8 yazıyordu; .NET 8 desteği 10 Kasım 2026'da bitti. Geri dönmek için csproj'lardaki `TargetFramework` değerini `net8.0` yap. |
| HTTP + WebSocket | ASP.NET Core Kestrel (minimal API) | Tek port: statik web istemcisi + REST + `/ws`. Ek kütüphane yok. |
| Sensörler | LibreHardwareMonitorLib | Tek iş parçacığında, ayarlanabilir aralıkla okunur (LHM thread-safe değil). |
| Fan / RGB (Faz 4) | HidSharp (Lian Li UNI HUB, VID 0x0CF2), OpenRGB SDK (TCP 6742) | |
| Medya (Faz 3) | Windows GSMTC (`Windows.Media.Control`) | `net10.0-windows10.0.19041.0` TFM gerekir. |
| Ses / Discord (Faz 3) | NAudio CoreAudio + Discord RPC / global hotkey | |
| Web istemcisi (Faz 2) | Saf HTML + CSS + **ES5** JS | iOS 9.3.5 Safari: `var`, `function`, `XMLHttpRequest`, `WebSocket`. Bundler yok. |
| Android (Faz 6) | Kotlin WebView sarmalayıcı | `adb reverse` ile USB üzerinden `localhost`. |
| PC ayar arayüzü (Faz 5) | Sunucunun servis ettiği `/admin` web sayfası + tepsi simgesi | Öneri; Faz 5 öncesi onaylanacak. |

## Klasör yapısı

```
mobil-uygulama/
├─ Directory.Build.props        ortak derleme ayarları
├─ PcCompanion.sln
├─ src/
│  ├─ PcCompanion.Core/         protokol zarfı, IEventBus, ICommandHandler — donanım bağımsız
│  ├─ PcCompanion.Hardware/     Faz 1 sensörler; Faz 4 fan (PWM + HID) ve RGB (HID + OpenRGB)
│  ├─ PcCompanion.Server/       ASP.NET Core host: WebSocket hub, REST, statik web, modül kaydı
│  ├─ PcCompanion.Media/        (Faz 3) GSMTC medya
│  ├─ PcCompanion.Audio/        (Faz 3) mikrofon/kulaklık, Discord
│  ├─ PcCompanion.Shortcuts/    (Faz 3) exe/URI/URL başlatma, klavye makroları
│  ├─ PcCompanion.AiQuota/      (Faz 3) Claude Code / Codex kota takibi
│  └─ PcCompanion.Adb/          (Faz 6) USB cihaz algılama + adb reverse
├─ web/                          ES5 istemci (Faz 2)
├─ android/                      Kotlin WebView (Faz 6)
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

## Yönetici yetkisi

LibreHardwareMonitor'ın CPU sıcaklığı, voltaj ve fan gibi sensörleri çoğu sistemde
**yönetici yetkisi** ister. Sunucu yetkisiz çalışırsa bu sensörler eksik gelir; `hello`
mesajındaki `elevated` alanı bunu istemciye bildirir. Faz 4 (fan yazma) yönetici gerektirir.
