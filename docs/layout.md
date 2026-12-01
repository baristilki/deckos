# Düzen dosyası (`config/layout.json`)

> Kolay yol: PC'de **http://localhost:8770/admin/** — sürükle-bırak tasarımcı. Widget ekle, taşı,
> boyutlandır, buton ikonu/eylemi seç, resim yükle, "Kaydet". Bu sayfa yalnızca PC'nin kendisinden açılır.
> Kaydedince önceki sürüm `layout.json.bak` olarak saklanır (dosyadaki `//` yorumlar kaydedilmez).

Sunucu bu dosyayı `layout` topic'i ile tüm istemcilere gönderir. Dosyayı kaydettiğin anda
tabletler güncellenir; sayfayı yenilemek gerekmez. Dosya yoksa ilk açılışta
`config/layout.default.json` kopyalanır. JSON içinde `//` yorum ve sondaki virgül kabul edilir.

Geçersiz bir kayıtta (bozuk JSON, ızgara dışına taşan widget) sunucu log'a uyarı yazar ve
**önceki düzen ekranda kalır**.

## Kök

```jsonc
{
  "version": 1,
  "grid": { "cols": 6, "rows": 4 },   // ızgara; her widget x/y/w/h bu hücrelerle
  "autoRotate": true,                 // dikey ekranda yatay ızgarayı çevir (varsayılan true)
  "pages": [ { "id": "system", "name": "Sistem", "widgets": [ ... ] } ]
}
```

Dikey ekranda (`cols > rows` iken) ızgara otomatik döner: `(x, y, w, h) → (y, x, h, w)`.
6×4 düzen telefonda 4×6 olur, 2×1 kart 1×2 olur.

## Widget

```jsonc
{ "id": "cpu-load", "type": "sensor", "x": 0, "y": 0, "w": 2, "h": 2, "props": { ... } }
```

| type | props |
|---|---|
| `sensor` | `sensor` (seçici, zorunlu), `label`, `color`, `max` (çubuk/grafik ölçeği), `warn`, `crit`, `history` (`false` = grafik yok), `model` (`true` = donanım adı başlıkta), `stats` (alt değerler, aşağıda) |
| `pair` | `label`, `color`, `items`: `[{ "label", "icon", "color", "sensor" }]` — iki değer yan yana, ortak ölçekli tek grafik (ör. indirme/yükleme) |
| `list` | `label`, `color`, `items`: `[{ "label", "sensor", "warn", "crit" }]` |
| `clock` | `label` (boşsa hava durumu konumu), `seconds` (`false` = saniyeyi gizle), `weather` (`false` = hava durumunu gösterme) |
| `button` | `label`, `icon` (arayüz ikonu, yüklenmiş resim `"/icons/<ad>.png"` ya da metin/emoji), `iconSize` (`s` / `m` / `l` / `xl`), `showLabel` (`false` = yalnız ikon), `color`, `action`, `args`, `shortcut` (settings.json kısayol id'si — etiket/ikon oradan gelir), `state`: `{ "topic", "path", "equals" }`, `activeLabel`, `activeIcon`, `activeColor` |
| `media` | `volume` (`false` = ses kaydırıcısını gizle). Kapak, başlık, ilerleme (dokunarak sarma), önceki/oynat/sonraki, ses. En az 3×2 önerilir |
| `ai` | `provider`: `"claude"` veya `"codex"`. 3×2 ve üstü önerilir |
| `fans` | `label`, `groups` (gösterilecek gruplar: `"board"` anakart, `"gpu"` ekran kartı, `"lianli"` Lian Li kablosuz; boşsa hepsi). Hazır ayarlar (Oto/Sessiz/Dengeli/Performans/Maks — pompa ve ekran kartı hariç; yalnız Lian Li kartında gizli), fan başına devir + kaydırıcı + "Oto". Lian Li gruplarında "Oto" eğrisinin izleyeceği ısı: CPU / GPU / İkisi. 3×4 önerilir |
| `rgb` | `label`. Tüm RGB cihazları (OpenRGB): aç/kapat, 10 hazır renk + ton kaydırıcısı, parlaklık, efekt (Sabit/Nefes/Gökkuşağı). 3×4 önerilir |

Arayüz ikonları: `play`, `pause`, `next`, `prev`, `mic`, `mic-off`, `headphones`, `headphones-off`,
`volume`, `volume-off`, `activity`, `desktop`, `scissors`, `folder`, `calculator`, `gamepad`,
`play-circle`, `lock`, `keyboard`, `link`, `music`, `sparkle`, `terminal`, `shield`, `power`, `ram`, `gpu`,
`mouse`, `board`, `layers`, `home`, `settings`, `globe`, `mail`, `chat`, `camera`, `video`, `image`, `code`,
`bolt`, `sun`, `moon`, `star`, `heart`, `bell`, `refresh`, `download`, `upload`, `trash`, `wifi`, `phone`,
`cpu`, `fan`, `thermometer`, `plus`, `check`, `x`, `record`, `stop`, `shuffle`, `clipboard`.

Resim ikonlar: ayar ekranından yüklenir (PNG/JPG/GIF/SVG, en fazla 512 KB), `config/icons/` altında
içerik özetiyle adlandırılır ve `/icons/<ad>` adresinden herkese açık sunulur.

| `label` | `text`, `size` (`s` / `m` / `l`), `align` (`left` / `center` / `right`), `color` |

- 2 hücre ve üstü `sensor` kartlarında son 60 saniyenin grafiği çizilir; 1×1'de doluluk çubuğu.
- `stats`: kartın altında küçük değerler şeridi. Her öğe `{ "label", "sensor", "warn", "crit" }`.
  `total` (seçici listesi) verilirse toplamla birlikte yazılır: RAM için
  `"total": [kullanılan, boş]` → `27,5 / 61,4 GB`; VRAM için `"total": [toplam]` → `1,5 / 12,0 GB`.
- Eşikler: sıcaklık 75 / 88 °C, yük %85 / %95 (değiştirmek için `warn`, `crit`).
- Sıcaklık değerlerinin rengi sıcaklıkla kesintisiz değişir: 65 °C'ye kadar normal (beyaz rakam,
  yeşil çubuk), sonra 65 °C amber → 75 °C turuncu → 85 °C kızıl → 92 °C+ kırmızı.
  Alt şeritteki sıcaklıkların altında ince bir ısı çubuğu çıkar.
- `clock` hava durumunu sunucudan alır (Open-Meteo). Konum: `config/settings.json` →
  `weather.location` (ör. `"Beylikdüzü"`); kaydedince hemen güncellenir. 2×2'de ikon, derece,
  durum, en yüksek/düşük ve hissedilen; 2×1'de sağ üstte ikon + derece.
- `button` bir komut gönderir (`{"type":"cmd","action":...}`); başarıda yeşil, hatada kırmızı yanıp söner.
  `state` verilirse o topic'teki değere göre "aktif" görünür (Faz 3: mikrofon kapalı vb.).

## Sensör seçici

Sensör kimlikleri PC'den PC'ye değişir (`/amdcpu/0/...`, `/intelcpu/0/...`). Bu yüzden düzen
sensörü **tarif eder**:

```jsonc
"sensor": {
  "hw": ["GpuNvidia", "GpuAmd", "GpuIntel"], // donanım tipi — sıra tercih sırası
  "hwName": ["Total Memory"],                // donanım adı — sıra tercih sırası
  "type": "Temperature",                     // sensör tipi
  "name": ["GPU Core", "GPU Hot Spot"]       // sensör adı — sıra tercih sırası
}
```

Önce donanım tercihi, sonra ad tercihi kazanır. Belirli bir sensör için kimlik de verilebilir:
`"sensor": "/gpu-nvidia/0/temperature/0"`. Mevcut adları görmek için:
`http://<PC>:8770/api/topics/sensors.catalog`.

Okunamayan değerler `—` olarak görünür. Sunucu yönetici olarak çalışmıyorsa kartta
"Yönetici gerekli" notu çıkar (CPU sıcaklığı, voltaj, fan için gerekli).
