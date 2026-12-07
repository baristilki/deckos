# WebSocket protokolü (v1)

Uç nokta: `ws://<host>:8770/ws`. Tüm mesajlar tek bir JSON nesnesi, alan adları camelCase.
Her mesajda `type` alanı var.

## Sunucu → istemci

### hello
Bağlantı açılınca bir kez.
```json
{"type":"hello","v":1,"server":{"name":"DeckOS","version":"0.1.0","machine":"DESKTOP-1","elevated":false},"topics":["sensors.catalog","sensors.values"]}
```

### event
Bir topic'e yayın. `retained:true` ise abone olunca gönderilen saklı son durumdur.
```json
{"type":"event","topic":"sensors.values","ts":1764460800000,"retained":false,"data":{}}
```

### result
Bir `cmd` mesajının cevabı; `id` istemcinin gönderdiğiyle aynı.
```json
{"type":"result","id":"c7","ok":true,"data":null}
{"type":"result","id":"c7","ok":false,"error":{"code":"unknown_action","message":"..."}}
```

### pong
```json
{"type":"pong","ts":1764460800000}
```

### error
`cmd` dışındaki bir istemci mesajı işlenemediğinde. Kodlar: `bad_json`, `bad_message`, `unknown_type`.
```json
{"type":"error","code":"bad_json","message":"Geçersiz JSON."}
```

Değeri `null` olan alanlar gönderilmez (ör. `ok:true` olan `result` mesajında `error` yoktur).

## İstemci → sunucu

```json
{"type":"sub","topics":["sensors.catalog","sensors.values"]}
{"type":"unsub","topics":["sensors.values"]}
{"type":"cmd","id":"c7","action":"media.playPause","args":{}}
{"type":"ping","ts":1764460800000}
{"type":"auth","token":"..."}
{"type":"pair.request","name":"iPad"}
{"type":"pair.confirm","code":"316621"}
```

## Güvenlik ve eşleştirme

`hello.auth` = `{"required":true,"trusted":false,"guestView":true}`.

- **trusted**: bağlantı PC'nin kendisinden (localhost) veya USB'deki Android'den (`adb reverse`).
  Eşleştirmesiz tam yetki. (`Server:TrustLoopback=false` ile kapatılabilir; test için.)
- **Eşleştirilmemiş cihaz**: `guestView` true ise abone olup veri görebilir; `cmd` →
  `{"type":"result","ok":false,"error":{"code":"unauthorized"}}`. `sub` (guestView false ise) →
  `{"type":"error","code":"unauthorized"}`.
- **Eşleştirme**: `pair.request` → `{"type":"pair","state":"pending","expiresAt":...}`. Sunucu 6 haneli
  kodu konsola/loga yazar ve yalnızca güvenilir bağlantılara gönderir:
  `{"type":"pairing","pending":[{"device","remote","code","expiresAt"}]}` (asla topic değil).
  Kod 2 dk geçerli, isteyen bağlantıya özel, en fazla 5 yanlış deneme.
  `pair.confirm` → `{"type":"pair","state":"paired","token":"...","device":"iPad"}` veya
  `{"type":"pair","state":"failed","reason":"..."}`.
- **Sonraki bağlantılar**: `auth` → `{"type":"auth","ok":true,"device":"iPad"}`; `ok:false` ise
  istemci token'ı siler. Token'ların SHA-256 özeti `config/devices.json`'da; cihazı iptal etmek için
  kaydı silin.

## Komutlar

| Komut | Argümanlar |
|---|---|
| `media.playPause` `media.play` `media.pause` `media.next` `media.previous` | — |
| `media.seek` | `{"seconds":120}` |
| `audio.setVolume` | `{"value":0-100}` |
| `audio.stepVolume` | `{"delta":-5}` |
| `audio.toggleMute` `audio.toggleMic` | — |
| `audio.setMute` `audio.setMic` | `{"muted":true}` |
| `audio.toggleAppMute` | `{"app":"chrome"}` — yalnız o programın sesi (işlem adı; medya durumundaki `audioApp`) |
| `audio.setAppMute` | `{"app":"chrome","muted":true}` |
| `discord.toggleMute` `discord.toggleDeafen` | — |
| `discord.reset` | `{"muted":false,"deafened":false}` (takip edilen durumu eşitler, tuş göndermez) |
| `shortcut.run` | `{"id":"steam"}` — yalnız settings.json'da tanımlı kısayollar |
| `fan.set` | `{"id":"/lpc/nct6687dr/0/control/11","percent":60}` — alt sınırın altına inmez |
| `fan.auto` | `{"id":"..."}` — BIOS'a bırakır; bırakılamıyorsa DeckOS sıcaklık eğrisi |
| `fan.preset` | `{"name":"auto"/"quiet"/"balanced"/"performance"/"max"}` — pompa hariç |
| `fan.allAuto` | — |
| `rgb.color` | `{"hex":"#2f6bff"}` |
| `rgb.brightness` | `{"value":0-100}` |
| `rgb.effect` | `{"name":"static"/"breathing"/"rainbow"}` — cihazda yoksa sabit renk |
| `rgb.power` | `{"on":true/false}` (yoksa tersine çevir) · `rgb.on` · `rgb.off` |
| `server.info` | — |

## Diğer topic'ler (retained)

| Topic | İçerik |
|---|---|
| `media` | `{active, app, title, artist, album, status:"playing"/"paused"/"stopped", canPlayPause, canNext, canPrevious, canSeek, position, duration, positionAt, cover}` — `position` `positionAt` (ms) anındadır; `cover` = `/api/media/cover?v=özet` |
| `audio` | `{volume, muted, output, micAvailable, micMuted, input}` |
| `discord` | `{muted, deafened, mode:"hotkey"}` |
| `fans` | `{controllable, reason, failsafe, cpuTemperature, gpuTemperature, fans:[{id, name, rpm, percent, mode:"auto"/"curve"/"manual"/"failsafe", target, min, isPump, group:"board"/"gpu"}]}` |
| `rgb` | `{connected, reason, on, color:"#rrggbb", brightness, effect, devices:[{index, name, type, leds, effects}]}` |
| `shortcuts` | `[{id, name, icon, type}]` (hedef yollar gönderilmez) |
| `ai` | `{claude:{active, blockStart, resetsAt, tokens, outputTokens, messages, percent, weekTokens, weekMessages, lastActivity, model}, codex:{plan, primary:{usedPercent, windowMinutes, resetsAt}, secondary, observedAt}, updatedAt}` |

`topics` içinde `*` ile biten değer önek eşleşmesidir: `"sensors.*"`.

## Sensör topic'leri

### sensors.catalog (retained)
Donanım değişince veya sunucu açılınca yayınlanır. `rev` her değişimde artar.
Varsayılan olarak yalnızca açık ve IPv4 adresi olan ağ kartları dahildir
(`Sensors:ActiveNetworkOnly`); aksi halde Windows filtre sürücüleri katalogu ~4 kat büyütür.
```json
{
  "rev": 1,
  "hardware": [
    {"id":"/amdcpu/0","name":"AMD Ryzen 7 5800X","type":"Cpu","parent":null}
  ],
  "sensors": [
    {"id":"/amdcpu/0/temperature/2","hw":"/amdcpu/0","name":"Core (Tctl/Tdie)","type":"Temperature","unit":"°C"}
  ]
}
```

### sensors.values (retained)
Her tick. `v[i]`, katalogdaki `sensors[i]` değeridir; okunamayan değer `null`.
İstemci `rev` katalogdakiyle eşleşmiyorsa değerleri yok sayıp yeni kataloğu bekler.
```json
{"rev":1,"v":[54.3,null,1250]}
```

## layout (retained)

`config/layout.json` içeriği aynen. Dosya kaydedilince yeniden yayınlanır. Biçim: [layout.md](layout.md).

## weather (retained)

Open-Meteo'dan, varsayılan 15 dakikada bir. Konum: `config/settings.json` → `weather`.
```json
{"location":"Kadıköy","region":"İstanbul","temperature":6.2,"feelsLike":-0.4,"humidity":78,"wind":33.5,
 "code":61,"isDay":true,"condition":"Hafif yağmur","icon":"rain","min":5,"max":6.6,"updatedAt":1796031725933}
```
Alınamazsa son veri `"error"` alanıyla yayında kalır; hiç veri yoksa yalnızca `location` ve `error` gelir.

## HTTP

| Yol | Açıklama |
|---|---|
| `GET /api/health` | `{"ok":true,"version":"0.1.0","elevated":false,"clients":2}` |
| `GET /api/topics/{topic}` | Topic'in saklı son durumu (WebSocket kullanamayan istemci / hata ayıklama). Yoksa 404. |
| `GET /` | `web/` klasöründeki statik istemci (Faz 2). |
