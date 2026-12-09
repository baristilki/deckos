/*
 * PC ayar ekranı: sürükle-bırak düzen tasarımcısı, ayarlar merkezi, eşleştirilmiş cihazlar.
 * Yalnızca bu PC'deki modern tarayıcıda çalışır (sunucu /api/admin'i loopback'e kısıtlar), bu yüzden ES5 şartı yok.
 * Önizlemeler panelin gerçek widget kodudur (../js/widgets*.js): tablette ne görünecekse burada o görünür.
 */
(() => {
  'use strict';

  // ================================================================ yardımcılar

  const $ = (sel, root = document) => root.querySelector(sel);
  const clone = (v) => JSON.parse(JSON.stringify(v));
  const clamp = (v, lo, hi) => Math.max(lo, Math.min(hi, v));

  /** h('div', { class: 'x', onclick: fn }, 'metin', childNode) */
  function h(tag, attrs, ...children) {
    const node = document.createElement(tag);
    for (const [key, value] of Object.entries(attrs || {})) {
      if (value === undefined || value === null || value === false) continue;
      if (key === 'class') node.className = value;
      else if (key.startsWith('on')) node.addEventListener(key.slice(2), value);
      else if (key === 'value') node.value = value;
      else if (key === 'checked') node.checked = !!value;
      else if (key === 'html') node.innerHTML = value;
      else node.setAttribute(key, value === true ? '' : value);
    }
    for (const child of children.flat()) {
      if (child === null || child === undefined || child === false) continue;
      node.appendChild(typeof child === 'string' || typeof child === 'number' ? document.createTextNode(String(child)) : child);
    }
    return node;
  }

  let toastTimer = null;
  function toast(text, kind) {
    const el = $('#toast');
    el.textContent = text;
    el.className = 'ad-toast is-on' + (kind ? ' is-' + kind : '');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { el.className = 'ad-toast'; }, kind === 'err' ? 5000 : 2600);
  }

  /**
   * Sayfa içi soru penceresi. Tarayıcının prompt()/confirm()'i bazı gömülü tarayıcılarda yok
   * ("prompt() is not supported"), bu yüzden kendi penceremiz. withInput: metin kutusu göster.
   * Sonuç: metin (Tamam), true (Evet) ya da null/false (Vazgeç, Esc, dışarı tıklama).
   */
  function dialog(message, withInput, initial) {
    return new Promise((resolve) => {
      const input = withInput ? h('input', { type: 'text', value: initial || '' }) : null;
      const close = (result) => {
        document.removeEventListener('keydown', onKey, true);
        overlay.remove();
        resolve(result);
      };
      const ok = () => close(withInput ? input.value : true);
      const cancel = () => close(withInput ? null : false);
      const onKey = (e) => {
        if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); cancel(); }
        else if (e.key === 'Enter') { e.preventDefault(); e.stopPropagation(); ok(); }
      };
      const overlay = h('div', { class: 'ad-modal', onpointerdown: (e) => { if (e.target === overlay) cancel(); } },
        h('div', { class: 'ad-modal-box' },
          h('p', null, message),
          input,
          h('div', { class: 'ad-modal-actions' },
            h('button', { class: 'ad-btn ad-btn-ghost', onclick: cancel }, 'Vazgeç'),
            h('button', { class: 'ad-btn ad-btn-primary', onclick: ok }, withInput ? 'Tamam' : 'Evet'))));
      document.body.appendChild(overlay);
      document.addEventListener('keydown', onKey, true);
      (input || overlay.querySelector('.ad-btn-primary')).focus();
      if (input) input.select();
    });
  }

  const askText = (message, initial) => dialog(message, true, initial);
  const askYes = (message) => dialog(message, false);

  async function api(method, path, body, contentType) {
    const headers = { 'X-DeckOS': 'admin' };
    let payload;
    if (body !== undefined) {
      headers['Content-Type'] = contentType || 'application/json';
      payload = contentType ? body : JSON.stringify(body);
    }
    const res = await fetch('/api/admin' + path, { method, headers, body: payload });
    const text = await res.text();
    let data = null;
    try { data = text ? JSON.parse(text) : null; } catch { /* düz metin */ }
    if (!res.ok) throw new Error((data && data.error) || ('HTTP ' + res.status));
    return data;
  }

  // ================================================================ canlı veri (önizlemeler için)

  const store = new PC.Store();
  const conn = new PC.Connection((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/ws');
  PC.toast = (text, kind) => toast(text, kind === 'error' ? 'err' : kind);

  conn.on('event', (msg) => {
    if (msg.topic === 'sensors.catalog') { store.setCatalog(msg.data); onCatalog(); }
    else if (msg.topic === 'sensors.values') store.setValues(msg.data);
    else if (msg.topic !== 'layout') store.setState(msg.topic, msg.data);
  });
  conn.on('state', (state) => {
    const el = $('#conn');
    el.textContent = state === 'open' ? 'Sunucuya bağlı' : state === 'connecting' ? 'Bağlanıyor…' : 'Bağlantı yok';
    el.className = 'ad-conn' + (state === 'open' ? ' is-ok' : state === 'connecting' ? '' : ' is-off');
  });
  conn.subscribe(['sensors.catalog', 'sensors.values', 'shortcuts']);
  conn.connect();

  // ================================================================ sabitler

  const TYPES = {
    button: { icon: 'star', name: 'Buton', desc: 'Komut, program, kısayol', w: 1, h: 1, props: () => ({ label: 'Yeni buton', icon: 'star', color: '#4f8cff' }) },
    sensor: { icon: 'activity', name: 'Sensör', desc: 'Yük, ısı, grafik', w: 2, h: 2, props: () => ({ label: 'CPU', sensor: { hw: ['Cpu'], type: 'Load', name: ['CPU Total'] } }) },
    pair: {
      icon: 'download', name: 'Çift değer', desc: 'İndirme / yükleme', w: 2, h: 2,
      props: () => ({
        label: 'Ağ',
        items: [
          { label: 'İndirme', icon: '↓', color: '#2dd4bf', sensor: { hw: ['Network'], type: 'Throughput', name: ['Download Speed'] } },
          { label: 'Yükleme', icon: '↑', color: '#a78bfa', sensor: { hw: ['Network'], type: 'Throughput', name: ['Upload Speed'] } }
        ]
      })
    },
    list: {
      icon: 'layers', name: 'Liste', desc: 'Birden çok sensör', w: 2, h: 3,
      props: () => ({ label: 'Liste', items: [{ label: 'CPU Isı', sensor: { hw: ['Cpu'], type: 'Temperature', name: ['CPU Package', 'Core (Tctl/Tdie)', 'Core Max'] } }] })
    },
    clock: { icon: 'sun', name: 'Saat', desc: 'Tarih, hava durumu', w: 2, h: 2, props: () => ({}) },
    media: { icon: 'music', name: 'Medya', desc: 'Çalan şarkı, ses', w: 4, h: 2, props: () => ({}) },
    fans: { icon: 'fan', name: 'Fanlar', desc: 'Fan kontrolü', w: 4, h: 4, props: () => ({}) },
    rgb: { icon: 'sparkle', name: 'Işıklar', desc: 'RGB kontrolü', w: 4, h: 4, props: () => ({}) },
    ai: { icon: 'bolt', name: 'AI kota', desc: 'Claude / Codex', w: 3, h: 2, props: () => ({ provider: 'claude' }) },
    games: { icon: 'gamepad', name: 'Oyunlar', desc: 'Afişli oyun başlatıcı', w: 4, h: 1, props: () => ({}) },
    programs: { icon: 'desktop', name: 'Programlar', desc: 'Bilgisayardaki programları aç', w: 4, h: 2, props: () => ({}) },
    processes: { icon: 'cpu', name: 'İşlemler', desc: 'Programların CPU / RAM / GPU kullanımı', w: 4, h: 4, props: () => ({}) },
    fps: { icon: 'gamepad', name: 'FPS', desc: 'Oyunun saniyedeki kare sayısı', w: 2, h: 2, props: () => ({}) },
    obs: { icon: 'video', name: 'OBS', desc: 'Sahneler, yayın, kayıt', w: 4, h: 2, props: () => ({}) },
    timer: { icon: 'bell', name: 'Zamanlayıcı', desc: 'Geri sayım ve kronometre', w: 2, h: 2, props: () => ({}) },
    mixer: { icon: 'volume', name: 'Ses karıştırıcı', desc: 'Her programın sesi ayrı (Chrome, Discord, oyun)', w: 4, h: 2, props: () => ({}) },
    label: { icon: 'clipboard', name: 'Yazı', desc: 'Başlık, not', w: 2, h: 1, props: () => ({ text: 'Başlık', size: 'm' }) }
  };

  /** Küçük çizgi ikonları (sayfa listesi, ayar menüsü). */
  const svgPath = (d) => `<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${d}</svg>`;
  const GLYPH = {
    up: svgPath('<path d="M6 15l6-6 6 6"/>'),
    down: svgPath('<path d="M6 9l6 6 6-6"/>'),
    edit: svgPath('<path d="M4 20h4L19 9l-4-4L4 16v4z"/><path d="M13.5 6.5l4 4"/>'),
    trash: svgPath('<path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13"/>'),
    check: svgPath('<path d="M5 12.5l4.5 4.5L19 7.5"/>'),
    close: svgPath('<path d="M6 6l12 12M18 6L6 18"/>'),
    minus: svgPath('<path d="M5 12h14"/>'),
    plus: svgPath('<path d="M12 5v14M5 12h14"/>'),
    alignLeft: svgPath('<path d="M4 4v16"/><rect x="8" y="7" width="10" height="10" rx="2"/>'),
    alignCenter: svgPath('<path d="M12 3v3M12 18v3"/><rect x="7" y="7" width="10" height="10" rx="2"/>'),
    alignRight: svgPath('<path d="M20 4v16"/><rect x="6" y="7" width="10" height="10" rx="2"/>'),
    alignTop: svgPath('<path d="M4 4h16"/><rect x="7" y="8" width="10" height="10" rx="2"/>'),
    alignMiddle: svgPath('<path d="M3 12h3M18 12h3"/><rect x="7" y="7" width="10" height="10" rx="2"/>'),
    alignBottom: svgPath('<path d="M4 20h16"/><rect x="7" y="6" width="10" height="10" rx="2"/>'),
    reset: svgPath('<path d="M4 12a8 8 0 1 0 2.5-5.8"/><path d="M4 4v5h5"/>')
  };

  const COLORS = ['#4f8cff', '#60a5fa', '#2dd4bf', '#3ecf8e', '#a3e635', '#f5c542', '#ff8a4c', '#ff5c6c', '#f472b6', '#a78bfa', '#5865f2', '#66c0f4', '#ffffff'];

  const FAN_PRESETS = [['auto', 'Otomatik'], ['quiet', 'Sessiz'], ['balanced', 'Dengeli'], ['performance', 'Performans'], ['max', 'Maksimum']];

  /** Butonun "Eylem" listesi. key: listedeki kimlik; action/args: gönderilecek komut. */
  const ACTIONS = [
    { key: 'none', name: '— Eylem yok —' },
    { key: 'sc.app', group: 'Aç / çalıştır', name: 'Program aç', icon: 'desktop', label: '', shortcutType: 'app' },
    { key: 'sc.url', group: 'Aç / çalıştır', name: 'Web sitesi aç', icon: 'globe', label: '', shortcutType: 'url' },
    { key: 'sc.uri', group: 'Aç / çalıştır', name: 'Uygulama bağlantısı (steam://, spotify:)', icon: 'link', label: '', shortcutType: 'uri' },
    { key: 'sc.keys', group: 'Aç / çalıştır', name: 'Tuş kombinasyonu', icon: 'keyboard', label: '', shortcutType: 'keys' },
    { key: 'sc.text', group: 'Aç / çalıştır', name: 'Metin yaz', icon: 'clipboard', label: '', shortcutType: 'text' },
    { key: 'shortcut', group: 'Aç / çalıştır', name: 'Kayıtlı kısayol (Ayarlar → Kısayollar)', icon: 'link', label: '' },
    { key: 'media.playPause', group: 'Medya ve ses', name: 'Medya: Oynat / Duraklat', icon: 'play', label: 'Oynat' },
    { key: 'media.next', group: 'Medya ve ses', name: 'Medya: Sonraki', icon: 'next', label: 'Sonraki' },
    { key: 'media.previous', group: 'Medya ve ses', name: 'Medya: Önceki', icon: 'prev', label: 'Önceki' },
    { key: 'audio.toggleMute', group: 'Medya ve ses', name: 'Hoparlörü aç / kapat', icon: 'volume', label: 'Hoparlör', state: { topic: 'audio', path: 'muted' }, activeIcon: 'volume-off', activeLabel: 'Ses kapalı' },
    { key: 'audio.toggleMic', group: 'Medya ve ses', name: 'Mikrofonu aç / kapat', icon: 'mic', label: 'Mikrofon', state: { topic: 'audio', path: 'micMuted' }, activeIcon: 'mic-off', activeLabel: 'Mikrofon kapalı' },
    { key: 'volume.up', group: 'Medya ve ses', action: 'audio.stepVolume', args: { delta: 5 }, name: 'Sesi artır (+5)', icon: 'volume', label: 'Ses +' },
    { key: 'volume.down', group: 'Medya ve ses', action: 'audio.stepVolume', args: { delta: -5 }, name: 'Sesi azalt (−5)', icon: 'volume', label: 'Ses −' },
    { key: 'audio.cycleOutput', group: 'Medya ve ses', name: 'Ses çıkışını değiştir (kulaklık / hoparlör)', icon: 'headphones', label: 'Ses çıkışı', args: { names: [] }, outputs: true, liveLabel: { topic: 'audio', path: 'output' } },
    { key: 'discord.toggleMute', group: 'Discord', name: 'Discord: Sessiz', icon: 'mic', label: 'Discord Sessiz', state: { topic: 'discord', path: 'muted' }, activeIcon: 'mic-off', activeLabel: 'Discord sessizde' },
    { key: 'discord.toggleDeafen', group: 'Discord', name: 'Discord: Sağırlaştır', icon: 'headphones', label: 'Discord Sağır', state: { topic: 'discord', path: 'deafened' }, activeIcon: 'headphones-off', activeLabel: 'Discord sağır' },
    { key: 'fan.preset', group: 'Fan ve ışık', name: 'Fan hazır ayarı', icon: 'fan', label: 'Fanlar', args: { name: 'balanced' }, choice: { key: 'name', label: 'Hazır ayar', options: FAN_PRESETS } },
    { key: 'rgb.power', group: 'Fan ve ışık', name: 'Işıkları aç / kapat', icon: 'sparkle', label: 'Işıklar', state: { topic: 'rgb', path: 'on' }, activeLabel: 'Işıklar açık' },
    { key: 'rgb.on', group: 'Fan ve ışık', name: 'Işıkları aç', icon: 'sparkle', label: 'Işık aç' },
    { key: 'rgb.off', group: 'Fan ve ışık', name: 'Işıkları kapat', icon: 'power', label: 'Işık kapat' },
    { key: 'rgb.color', group: 'Fan ve ışık', name: 'Işık rengini ayarla', icon: 'sparkle', label: 'Renk', args: { hex: '#4f8cff' }, colorArg: 'hex' },
    { key: 'obs.toggleStream', group: 'OBS', name: 'OBS: Yayını başlat / bitir', icon: 'video', label: 'Yayın', state: { topic: 'obs', path: 'streaming' }, activeLabel: 'Yayında' },
    { key: 'obs.toggleRecord', group: 'OBS', name: 'OBS: Kaydı başlat / durdur', icon: 'record', label: 'Kayıt', state: { topic: 'obs', path: 'recording' }, activeLabel: 'Kayıtta' },
    { key: 'obs.toggleRecordPause', group: 'OBS', name: 'OBS: Kaydı duraklat / devam', icon: 'pause', label: 'Duraklat', state: { topic: 'obs', path: 'recordPaused' }, activeLabel: 'Duraklatıldı' },
    { key: 'obs.scene', group: 'OBS', name: 'OBS: Sahneye geç', icon: 'layers', label: 'Sahne', args: { name: '' }, textArg: { key: 'name', label: 'Sahne adı', help: 'OBS\x27teki adıyla aynı yaz (büyük/küçük harf dahil)' } },
    { key: 'obs.toggleMic', group: 'OBS', name: 'OBS: Mikrofonu sustur / aç', icon: 'mic', label: 'OBS mikrofon' },
    { key: 'obs.toggleDesktop', group: 'OBS', name: 'OBS: Masaüstü sesini sustur / aç', icon: 'volume', label: 'OBS ses' },
    { key: 'obs.saveReplay', group: 'OBS', name: 'OBS: Tekrar oynatmayı kaydet', icon: 'download', label: 'Klip' },
    { key: 'power.lock', group: 'Bilgisayar', name: 'Kilitle', icon: 'lock', label: 'Kilitle' },
    { key: 'power.monitorOff', group: 'Bilgisayar', name: 'Ekranı kapat', icon: 'moon', label: 'Ekranı kapat' },
    { key: 'power.sleep', group: 'Bilgisayar', name: 'Uyku', icon: 'moon', label: 'Uyku', confirm: true },
    { key: 'power.signOut', group: 'Bilgisayar', name: 'Oturumu kapat', icon: 'power', label: 'Oturumu kapat', confirm: true },
    { key: 'power.restart', group: 'Bilgisayar', name: 'Yeniden başlat', icon: 'refresh', label: 'Yeniden başlat', confirm: true },
    { key: 'power.shutdown', group: 'Bilgisayar', name: 'Bilgisayarı kapat', icon: 'power', label: 'Kapat', confirm: true },
    { key: 'macro', group: 'Diğer', name: 'Birden çok iş (sırayla, makro)', icon: 'layers', label: '' },
    { key: 'wait', group: 'Diğer', name: 'Bekle', stepOnly: true },
    { key: 'custom', group: 'Diğer', name: 'Özel komut (gelişmiş)' }
  ];

  // ================================================================ durum

  let layout = null;
  let savedJson = '';
  let pageIndex = 0;
  let selectedId = null;
  let ratio = 4 / 3;
  let cell = { w: 100, h: 100 };
  let frames = [];          // { def, frame, instance }
  let settings = null;      // settings.json (kısayollar, buton eylemi seçici için)
  let settingsSaved = '';
  let advOpen = false;      // widget panelindeki "Gelişmiş (JSON)" açık mı
  let uploadedIcons = [];   // [{ name, url }]

  const page = () => layout.pages[pageIndex];
  const widgetById = (id) => page().widgets.find((w) => w.id === id);
  const grid = () => layout.grid;

  // ================================================================ görünümler (sekme)

  for (const btn of document.querySelectorAll('#nav button')) {
    btn.addEventListener('click', () => showView(btn.dataset.view));
  }

  function showView(name) {
    for (const btn of document.querySelectorAll('#nav button')) btn.classList.toggle('is-active', btn.dataset.view === name);
    for (const view of document.querySelectorAll('.ad-view')) view.classList.toggle('is-active', view.id === 'view-' + name);
    if (name === 'designer') requestAnimationFrame(renderPage);
    if (name === 'settings') renderSettings();
    if (name === 'devices') loadDevices();
    if (name === 'connect') loadConnect();
    if (name === 'updates') loadUpdates();
    try { localStorage.setItem('pc.admin.view', name); } catch { /* yok say */ }
  }

  // ================================================================ yükleme / kaydetme

  async function loadLayout() {
    layout = await api('GET', '/layout');
    layout.grid = layout.grid || { cols: 6, rows: 4 };
    layout.pages = layout.pages || [];
    for (const p of layout.pages) p.widgets = p.widgets || [];
    savedJson = JSON.stringify(layout);
    pageIndex = clamp(pageIndex, 0, Math.max(0, layout.pages.length - 1));
    selectedId = null;
    renderAll();
  }

  const layoutDirty = () => !!layout && JSON.stringify(layout) !== savedJson;
  const settingsChanged = () => !!settings && JSON.stringify(settings) !== settingsSaved;

  function markDirty() { updateSaveBar(); }

  /**
   * Alttaki kaydetme çubuğu: tasarımda ya da ayarlarda kaydedilmemiş değişiklik varsa görünür.
   * Kaydet ikisini birden kaydeder; sekmeler arasında gezinmek değişiklikleri kaybettirmez.
   */
  function updateSaveBar() {
    const parts = [];
    if (layoutDirty()) parts.push('tasarımda');
    if (settingsChanged()) parts.push('ayarlarda');
    $('#savebar').classList.toggle('is-on', parts.length > 0);
    $('#savebar-text').textContent = parts.length ? 'Kaydedilmemiş değişiklik var (' + parts.join(' ve ') + ')' : '';
    const dots = document.querySelectorAll('#nav .ad-nav-dot.is-dirty');
    dots[0].hidden = !layoutDirty();
    dots[1].hidden = !settingsChanged();
  }

  async function saveAll() {
    syncOwnedShortcutNames();
    if (settingsChanged()) await saveSettings();
    if (layoutDirty()) await saveLayout();
  }

  $('#savebar-save').addEventListener('click', saveAll);
  $('#savebar-revert').addEventListener('click', async () => {
    if (!await askYes('Kaydedilmemiş değişiklikler silinsin mi? Son kaydedilen hâline döner.')) return;
    if (layoutDirty()) await loadLayout();
    if (settingsChanged()) {
      settings = JSON.parse(settingsSaved);
      if ($('#view-settings').classList.contains('is-active')) renderSettings();
      if (selectedId) renderInspector();
    }
    updateSaveBar();
    toast('Son kaydedilen hâline döndü');
  });

  async function saveLayout() {
    try {
      await api('PUT', '/layout', layout);
      savedJson = JSON.stringify(layout);
      markDirty();
      try { localStorage.setItem('pc.admin.saved', '1'); } catch { /* yok say */ }
      renderWelcome();
      toast('Kaydedildi · tabletler güncellendi', 'ok');
    } catch (e) {
      toast('Kaydedilemedi: ' + e.message, 'err');
    }
  }

  window.addEventListener('beforeunload', (e) => {
    if (layoutDirty() || settingsChanged()) {
      e.preventDefault();
      e.returnValue = '';
    }
  });

  async function loadIcons() {
    try { uploadedIcons = await api('GET', '/icons'); } catch { uploadedIcons = []; }
  }

  async function loadSettings() {
    settings = await api('GET', '/settings');
    settingsSaved = JSON.stringify(settings);
  }

  // ================================================================ tasarımcı: genel

  function renderAll() {
    renderPages();
    renderPalette();
    renderGridControls();
    renderTheme();
    renderPage();
    renderInspector();
    markDirty();
  }

  function renderPages() {
    const list = $('#page-list');
    list.innerHTML = '';
    layout.pages.forEach((p, i) => {
      const move = (delta) => (e) => {
        e.stopPropagation();
        const j = i + delta;
        if (j < 0 || j >= layout.pages.length) return;
        [layout.pages[i], layout.pages[j]] = [layout.pages[j], layout.pages[i]];
        if (pageIndex === i) pageIndex = j; else if (pageIndex === j) pageIndex = i;
        markDirty();
        renderPages();
      };
      list.appendChild(h('li', {
        class: (i === pageIndex ? 'is-active' : '') + (p.hidden ? ' is-hidden' : ''),
        onclick: async () => { pageIndex = i; selectedId = null; renderPages(); renderPage(); renderInspector(); }
      },
      h('label', {
        class: 'ad-page-toggle', title: p.hidden ? 'Kapalı: tablette görünmüyor' : 'Açık: tablette görünüyor',
        onclick: (e) => e.stopPropagation()
      }, h('input', {
        type: 'checkbox', checked: !p.hidden,
        onchange: (e) => {
          if (e.target.checked) delete p.hidden; else p.hidden = true;
          markDirty();
          renderPages();
        }
      })),
      h('span', { class: 'ad-page-name', title: p.name }, p.name || ('Sayfa ' + (i + 1))),
      h('span', { class: 'ad-page-count', title: p.widgets.length + ' widget' }, String(p.widgets.length)),
      h('span', { class: 'ad-page-actions' },
      h('button', { class: 'ad-icon-btn', title: 'Yukarı taşı', disabled: i === 0, onclick: move(-1), html: GLYPH.up }),
      h('button', { class: 'ad-icon-btn', title: 'Aşağı taşı', disabled: i === layout.pages.length - 1, onclick: move(1), html: GLYPH.down }),
      h('button', {
        class: 'ad-icon-btn', title: 'Yeniden adlandır', html: GLYPH.edit,
        onclick: async (e) => {
          e.stopPropagation();
          const name = await askText('Sayfa adı', p.name || '');
          if (name && name.trim()) { p.name = name.trim(); markDirty(); renderPages(); }
        }
      }),
      h('button', {
        class: 'ad-icon-btn ad-icon-danger', title: 'Sayfayı sil', html: GLYPH.trash,
        onclick: async (e) => {
          e.stopPropagation();
          if (layout.pages.length <= 1) { toast('En az bir sayfa kalmalı', 'err'); return; }
          if (!await askYes(`"${p.name}" sayfası ve içindeki ${p.widgets.length} widget silinsin mi?`)) return;
          const removed = layout.pages.splice(i, 1)[0];
          for (const w of removed.widgets) dropWidgetShortcuts(w.props);
          pageIndex = clamp(pageIndex, 0, layout.pages.length - 1);
          selectedId = null;
          markDirty();
          renderAll();
        }
      }))));
    });
  }

  $('#page-add').addEventListener('click', async () => {
    const name = await askText('Yeni sayfanın adı', 'Yeni sayfa');
    if (!name || !name.trim()) return;
    layout.pages.push({ id: uniqueId(slug(name) || 'sayfa', layout.pages.map((p) => p.id)), name: name.trim(), widgets: [] });
    pageIndex = layout.pages.length - 1;
    selectedId = null;
    markDirty();
    renderAll();
  });

  for (const btn of document.querySelectorAll('#side-tabs button')) {
    btn.addEventListener('click', () => {
      for (const b of document.querySelectorAll('#side-tabs button')) b.classList.toggle('is-active', b === btn);
      for (const pane of document.querySelectorAll('.ad-side-pane')) pane.classList.toggle('is-active', pane.dataset.pane === btn.dataset.tab);
    });
  }

  function slug(text) {
    const map = { ç: 'c', ğ: 'g', ı: 'i', İ: 'i', ö: 'o', ş: 's', ü: 'u' };
    return text.toLowerCase().replace(/[çğıİöşü]/g, (c) => map[c] || c).replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 24);
  }

  function uniqueId(base, taken) {
    let id = base;
    for (let n = 2; taken.includes(id); n++) id = base + '-' + n;
    return id;
  }

  function allWidgetIds() {
    return layout.pages.flatMap((p) => p.widgets.map((w) => w.id));
  }

  function renderPalette() {
    const box = $('#palette');
    if (box.childNodes.length) return;
    for (const [type, meta] of Object.entries(TYPES)) {
      box.appendChild(h('button', { title: `${meta.w}×${meta.h} olarak eklenir`, onclick: () => addWidget(type) },
        h('span', { class: 'ad-pal-icon', html: PC.icons.ui(meta.icon) || '' }),
        h('span', { class: 'ad-pal-text' }, h('b', null, meta.name), h('small', null, meta.desc)),
        h('span', { class: 'ad-pal-size' }, `${meta.w}×${meta.h}`)));
    }
  }

  function addWidget(type, base) {
    const meta = TYPES[type];
    const w = base ? base.w : Math.min(meta.w, grid().cols);
    const h0 = base ? base.h : Math.min(meta.h, grid().rows);
    const spot = findFreeSpot(w, h0) || (base ? null : findFreeSpot(1, 1));
    if (!spot) { toast('Bu sayfada boş yer yok. Önce bir widget\'ı küçült ya da sil.', 'err'); return; }
    const size = findFreeSpot(w, h0) ? { w, h: h0 } : { w: 1, h: 1 };
    const def = {
      id: uniqueId(base ? base.id : type, allWidgetIds()),
      type,
      x: spot.x, y: spot.y, w: size.w, h: size.h,
      props: base ? clone(base.props || {}) : meta.props()
    };
    if (base) for (const t of actionTargets(def.props)) cloneOwnedShortcut(t);
    page().widgets.push(def);
    selectedId = def.id;
    markDirty();
    renderPages();
    renderPage();
    renderInspector();
    if (size.w !== w || size.h !== h0) toast(`${w}×${h0} için yer yoktu, 1×1 eklendi`);
  }

  function overlaps(a, b) {
    return a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
  }

  function collides(rect, exceptId) {
    return page().widgets.some((w) => w.id !== exceptId && overlaps(rect, w));
  }

  function inBounds(r) {
    return r.x >= 0 && r.y >= 0 && r.w >= 1 && r.h >= 1 && r.x + r.w <= grid().cols && r.y + r.h <= grid().rows;
  }

  function findFreeSpot(w, h0, exceptId) {
    for (let y = 0; y + h0 <= grid().rows; y++) {
      for (let x = 0; x + w <= grid().cols; x++) {
        if (!collides({ x, y, w, h: h0 }, exceptId)) return { x, y };
      }
    }
    return null;
  }

  function renderTheme() {
    const theme = layout.theme || 'classic';
    for (const b of document.querySelectorAll('#theme-seg button')) b.classList.toggle('is-active', b.dataset.theme === theme);
    PC.Layout.applyTheme(canvas, theme);
  }

  for (const btn of document.querySelectorAll('#theme-seg button')) {
    btn.addEventListener('click', () => {
      if (btn.dataset.theme === 'classic') delete layout.theme; else layout.theme = btn.dataset.theme;
      markDirty();
      renderTheme();
      renderPage();
    });
  }

  function renderGridControls() {
    $('#grid-cols').value = grid().cols;
    $('#grid-rows').value = grid().rows;
    $('#auto-rotate').checked = layout.autoRotate !== false;
    $('#keep-awake').checked = layout.keepAwake !== false;
  }

  function changeGrid() {
    const cols = parseInt($('#grid-cols').value, 10);
    const rows = parseInt($('#grid-rows').value, 10);
    if (!(cols >= 1 && cols <= 12 && rows >= 1 && rows <= 12)) { renderGridControls(); return; }
    const outside = layout.pages.flatMap((p) => p.widgets.filter((w) => w.x + w.w > cols || w.y + w.h > rows).map((w) => `${p.name}: ${w.id}`));
    if (outside.length) {
      toast('Izgara küçülemez, dışarıda kalan: ' + outside.slice(0, 3).join(', ') + (outside.length > 3 ? '…' : ''), 'err');
      renderGridControls();
      return;
    }
    layout.grid = { cols, rows };
    markDirty();
    renderPage();
    renderInspector();
  }

  $('#grid-cols').addEventListener('change', changeGrid);
  $('#grid-rows').addEventListener('change', changeGrid);
  $('#auto-rotate').addEventListener('change', (e) => {
    if (e.target.checked) delete layout.autoRotate; else layout.autoRotate = false;
    markDirty();
  });
  // ---------------------------------------------------------------- yedek
  $('#backup-download').addEventListener('click', async () => {
    try {
      const res = await fetch('/api/admin/backup', { headers: { 'X-DeckOS': 'admin' } });
      if (!res.ok) throw new Error('HTTP ' + res.status);
      const url = URL.createObjectURL(await res.blob());
      const d = new Date();
      const a = h('a', { href: url, download: `deckos-yedek-${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}.json` });
      document.body.appendChild(a);
      a.click();
      a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 5000);
      toast('Yedek indirildi', 'ok');
    } catch (e) {
      toast('Yedek alınamadı: ' + e.message, 'err');
    }
  });

  $('#backup-restore').addEventListener('click', () => {
    const input = $('#backup-file');
    input.value = '';
    input.onchange = async () => {
      const file = input.files[0];
      if (!file) return;
      let data;
      try { data = JSON.parse(await file.text()); } catch { toast('Dosya okunamadı (JSON değil)', 'err'); return; }
      if (!data || !data.deckosBackup) { toast('Bu bir DeckOS yedeği değil', 'err'); return; }
      const when = data.created ? new Date(data.created).toLocaleString('tr-TR') : 'bilinmeyen tarih';
      const pages = data.layout && data.layout.pages ? data.layout.pages.length : 0;
      if (!await askYes(`${when} tarihli yedek (${pages} sayfa) geri yüklensin mi? Şu anki düzen ve ayarların yerine geçer; kaydedilmemiş değişiklikler kaybolur.`)) return;
      try {
        const res = await fetch('/api/admin/restore', { method: 'POST', headers: { 'X-DeckOS': 'admin', 'Content-Type': 'application/json' }, body: JSON.stringify(data) });
        const out = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(out.error || out.message || ('HTTP ' + res.status));
        toast('Yedek geri yüklendi, sayfa yenileniyor…', 'ok');
        setTimeout(() => location.reload(), 900);
      } catch (e) {
        toast('Geri yüklenemedi: ' + e.message, 'err');
      }
    };
    input.click();
  });

  $('#keep-awake').addEventListener('change', (e) => {
    if (e.target.checked) delete layout.keepAwake; else layout.keepAwake = false;
    markDirty();
  });

  for (const btn of document.querySelectorAll('#device-seg button')) {
    btn.addEventListener('click', async () => {
      for (const b of document.querySelectorAll('#device-seg button')) b.classList.toggle('is-active', b === btn);
      ratio = parseFloat(btn.dataset.ratio);
      renderPage();
    });
  }

  // ================================================================ tasarımcı: tuval

  const canvas = $('#canvas');

  function destroyFrames() {
    for (const f of frames) {
      try { if (f.instance) f.instance.destroy(); } catch { /* yok say */ }
    }
    frames = [];
    canvas.innerHTML = '';
  }

  function fitCanvas() {
    const area = $('#stage-area');
    const pad = 24;
    const availW = area.clientWidth - pad * 2;
    const availH = area.clientHeight - pad * 2;
    let width = availW;
    let height = width / ratio;
    if (height > availH) { height = availH; width = height * ratio; }
    width = Math.max(200, Math.floor(width));
    height = Math.max(150, Math.floor(height));
    Object.assign(canvas.style, {
      width: width + 'px',
      height: height + 'px',
      left: Math.round((area.clientWidth - width) / 2) + 'px',
      top: Math.round((area.clientHeight - height) / 2) + 'px'
    });
    cell = { w: width / grid().cols, h: height / grid().rows };
    canvas.style.setProperty('--cw', cell.w + 'px');
    canvas.style.setProperty('--ch', cell.h + 'px');
    // Paneldeki (layout.js) yazı boyutu formülünün aynısı: önizleme orantılı görünür.
    const base = Math.max(9, Math.min(30, Math.min(cell.w, cell.h * 1.15) * 0.13));
    canvas.style.fontSize = base.toFixed(2) + 'px';
  }

  function place(frame, r) {
    const g = grid();
    frame.style.left = (r.x / g.cols * 100) + '%';
    frame.style.top = (r.y / g.rows * 100) + '%';
    frame.style.width = (r.w / g.cols * 100) + '%';
    frame.style.height = (r.h / g.rows * 100) + '%';
  }

  function frameClass(def, extra) {
    return 'w-frame w-w' + def.w + ' w-h' + def.h + ' w-type-' + def.type + (def.id === selectedId ? ' is-selected' : '') + (extra || '');
  }

  function renderPage() {
    if (!layout || !$('#view-designer').classList.contains('is-active')) return;
    destroyFrames();
    fitCanvas();
    if (!layout.pages.length) {
      canvas.appendChild(h('div', { class: 'ad-empty-note' }, 'Sayfa yok — soldan "Sayfa ekle"'));
      return;
    }
    if (!page().widgets.length) {
      canvas.appendChild(h('div', { class: 'ad-empty-note' }, 'Boş sayfa — soldan bir widget ekle'));
    }
    const topics = [];
    for (const def of page().widgets) {
      const item = makeFrame(def);
      frames.push(item);
      if (item.instance) topics.push(...item.instance.topics);
    }
    if (topics.length) conn.subscribe(topics);
    for (const f of frames) {
      try { if (f.instance) f.instance.resize(); } catch { /* yok say */ }
    }
  }

  function makeFrame(def) {
    const frame = h('div', { class: frameClass(def) });
    canvas.appendChild(frame);
    place(frame, def);
    let instance = null;
    try {
      instance = PC.widgets.create(def.type, {
        frame, def, props: def.props || {}, store, conn, isVisible: () => true
      });
    } catch (e) {
      console.error('Önizleme oluşturulamadı', def.id, e);
      frame.appendChild(h('div', { class: 'w-card' }, h('div', { class: 'w-note' }, def.type + ' (önizleme yok)')));
    }
    const tag = h('span', { class: 'ad-size-tag' }, `${def.w}×${def.h}`);
    const handle = h('span', { class: 'ad-handle', title: 'Boyutlandır' });
    const hit = h('div', { class: 'ad-hit', title: TYPES[def.type] ? TYPES[def.type].name : def.type }, tag, handle);
    frame.appendChild(hit);
    hit.addEventListener('pointerdown', (e) => startDrag(e, def, frame, hit, tag, e.target === handle));
    return { def, frame, instance };
  }

  function startDrag(e, def, frame, hit, tag, resizing) {
    if (e.button !== 0) return;
    e.preventDefault();
    if (selectedId !== def.id) select(def.id);
    const start = { x: e.clientX, y: e.clientY, r: { x: def.x, y: def.y, w: def.w, h: def.h } };
    let current = start.r;
    let moved = false;
    hit.setPointerCapture(e.pointerId);
    frame.classList.add('is-dragging');
    const g = grid();

    const onMove = (ev) => {
      const dx = Math.round((ev.clientX - start.x) / cell.w);
      const dy = Math.round((ev.clientY - start.y) / cell.h);
      const s = start.r;
      current = resizing
        ? { x: s.x, y: s.y, w: clamp(s.w + dx, 1, g.cols - s.x), h: clamp(s.h + dy, 1, g.rows - s.y) }
        : { x: clamp(s.x + dx, 0, g.cols - s.w), y: clamp(s.y + dy, 0, g.rows - s.h), w: s.w, h: s.h };
      moved = moved || dx !== 0 || dy !== 0;
      place(frame, current);
      tag.textContent = `${current.w}×${current.h}`;
      frame.classList.toggle('is-invalid', collides(current, def.id));
    };

    const onUp = () => {
      hit.removeEventListener('pointermove', onMove);
      hit.removeEventListener('pointerup', onUp);
      hit.removeEventListener('pointercancel', onUp);
      frame.classList.remove('is-dragging', 'is-invalid');
      const changed = current.x !== def.x || current.y !== def.y || current.w !== def.w || current.h !== def.h;
      if (!moved || !changed) { place(frame, def); tag.textContent = `${def.w}×${def.h}`; return; }
      if (collides(current, def.id)) {
        place(frame, def);
        tag.textContent = `${def.w}×${def.h}`;
        toast('Orada başka bir widget var', 'err');
        return;
      }
      const resized = current.w !== def.w || current.h !== def.h;
      Object.assign(def, current);
      markDirty();
      if (resized) renderPage(); else frame.className = frameClass(def);
      renderInspector();
    };

    hit.addEventListener('pointermove', onMove);
    hit.addEventListener('pointerup', onUp);
    hit.addEventListener('pointercancel', onUp);
  }

  canvas.addEventListener('pointerdown', (e) => {
    if (e.target === canvas) select(null);
  });

  function select(id) {
    selectedId = id;
    for (const f of frames) f.frame.classList.toggle('is-selected', f.def.id === id);
    renderInspector();
  }

  /** Widget'ı yeniden çiz (props değişti). Yazarken her tuşta değil, kısa bir beklemeden sonra. */
  let rebuildTimer = null;
  function scheduleRebuild() {
    markDirty();
    clearTimeout(rebuildTimer);
    rebuildTimer = setTimeout(renderPage, 180);
  }

  window.addEventListener('resize', () => { clearTimeout(rebuildTimer); rebuildTimer = setTimeout(renderPage, 120); });

  document.addEventListener('keydown', (e) => {
    if (!$('#view-designer').classList.contains('is-active') || !selectedId) return;
    const tag = (e.target.tagName || '').toLowerCase();
    if (tag === 'input' || tag === 'textarea' || tag === 'select') return;
    const def = widgetById(selectedId);
    if (!def) return;
    if (e.key === 'Delete' || e.key === 'Backspace') { e.preventDefault(); removeWidget(def); return; }
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'd') { e.preventDefault(); addWidget(def.type, def); return; }
    const arrows = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
    if (arrows[e.key]) {
      e.preventDefault();
      const [dx, dy] = arrows[e.key];
      const r = e.shiftKey
        ? { x: def.x, y: def.y, w: def.w + dx, h: def.h + dy }
        : { x: def.x + dx, y: def.y + dy, w: def.w, h: def.h };
      setRect(def, r);
    }
  });

  document.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
      e.preventDefault();
      saveAll();
    }
  });

  function setRect(def, r, quiet) {
    if (!inBounds(r)) { if (!quiet) toast('Izgaranın dışına taşıyor', 'err'); return false; }
    if (collides(r, def.id)) { if (!quiet) toast('Orada başka bir widget var', 'err'); return false; }
    const resized = r.w !== def.w || r.h !== def.h;
    Object.assign(def, { x: r.x, y: r.y, w: r.w, h: r.h });
    markDirty();
    if (resized) renderPage();
    else {
      const f = frames.find((x) => x.def === def);
      if (f) place(f.frame, def);
    }
    renderInspector();
    return true;
  }

  function removeWidget(def) {
    const list = page().widgets;
    list.splice(list.indexOf(def), 1);
    dropWidgetShortcuts(def.props);
    selectedId = null;
    markDirty();
    renderPages();
    renderPage();
    renderInspector();
  }

  function onCatalog() {
    // Sensör seçici katalog gelince dolsun.
    const def = selectedId && layout && widgetById(selectedId);
    if (def && def.type === 'sensor') renderInspector();
  }

  // ================================================================ denetçi (seçili widget'ın ayarları)

  /**
   * Seçili sayfanın ayarı: "Bu program açılınca bu sayfaya geç" (page.autoApps, işlem adları).
   * Tablet program açılınca bu sayfaya geçer, kapanınca önceki sayfaya döner.
   */
  function pageSettings(p) {
    const wrap = h('div', { class: 'ad-insp-body ad-page-set' },
      h('div', { class: 'ad-section-title' }, `Sayfa: ${p.name || 'Sayfa'}`),
      h('p', { class: 'ad-help', style: 'margin:-4px 0 10px' }, 'Bu programlardan biri açılınca tablet bu sayfaya kendiliğinden geçer; kapanınca önceki sayfaya döner. Ör. oyun sayfası için oyunun kendisi.'));
    const apps = Array.isArray(p.autoApps) ? p.autoApps : [];
    const setApps = (list) => {
      if (list.length) p.autoApps = list; else delete p.autoApps;
      markDirty();
      renderInspector();
    };
    const add = (name) => {
      const n = String(name || '').trim().toLowerCase().replace(/\.exe$/, '');
      if (!n) return;
      if (apps.includes(n)) { toast('Zaten listede', 'err'); return; }
      setApps([...apps, n]);
    };
    const chips = h('div', { class: 'ad-chips' });
    for (const a of apps) {
      chips.appendChild(h('span', { class: 'ad-app-chip' }, a + '.exe',
        h('button', { type: 'button', title: 'Kaldır', html: GLYPH.close, onclick: () => setApps(apps.filter((x) => x !== a)) })));
    }
    if (!apps.length) chips.appendChild(h('span', { class: 'ad-help' }, 'Henüz program yok.'));
    wrap.appendChild(chips);

    const running = h('select', { onchange: (e) => { if (e.target.value) add(e.target.value); } },
      h('option', { value: '' }, 'Çalışan programlardan seç…'));
    api('GET', '/running').then((list) => {
      for (const r of list) running.appendChild(h('option', { value: r.name }, `${r.title} (${r.name}.exe)`));
    }).catch(() => {});
    wrap.appendChild(h('label', { class: 'ad-field' }, h('span', null, 'Program ekle'), running,
      h('small', null, 'Önce oyunu / programı aç, sonra listeden seç.')));

    const manual = h('input', { type: 'text', placeholder: 'ör. League of Legends.exe' });
    wrap.appendChild(h('div', { class: 'ad-field ad-inline' }, manual,
      h('button', { class: 'ad-btn', type: 'button', onclick: () => add(manual.value) }, 'Ekle')));
    return wrap;
  }

  function renderInspector() {
    const box = $('#inspector');
    box.innerHTML = '';
    const def = selectedId && layout && layout.pages.length ? widgetById(selectedId) : null;
    if (!def) {
      box.appendChild(h('div', { class: 'ad-insp-empty' },
        h('div', { style: 'font-size:28px;margin-bottom:10px' }, '⬚'),
        'Ayarlamak için tuvalde bir widget seç', h('br'), 'ya da soldan yeni bir tane ekle.'));
      if (layout && layout.pages.length) box.appendChild(pageSettings(page()));
      return;
    }
    def.props = def.props || {};
    const meta = TYPES[def.type] || { name: def.type };
    box.appendChild(h('div', { class: 'ad-insp-head' },
      h('h3', null, def.props.label || def.props.text || meta.name),
      h('span', { class: 'ad-type-tag' }, meta.name)));
    const body = h('div', { class: 'ad-insp-body' });
    box.appendChild(body);

    body.appendChild(h('div', { class: 'ad-section-title' }, 'Konum ve boyut'));
    body.appendChild(sizeEditor(def));

    const editor = TYPE_EDITORS[def.type];
    if (editor) editor(body, def, def.props);

    // Ham JSON çoğu kullanıcıya gerekmez: kapalı başlar, açık kaldıysa widget değişince de açık kalsın.
    const adv = h('details', { class: 'ad-adv', ontoggle: (e) => { advOpen = e.currentTarget.open; } },
      h('summary', null, 'Gelişmiş (JSON)'), jsonEditor(def));
    adv.open = advOpen;
    body.appendChild(adv);

    body.appendChild(h('div', { class: 'ad-actions' },
      h('button', { class: 'ad-btn', onclick: () => addWidget(def.type, def) }, 'Çoğalt'),
      h('button', { class: 'ad-btn ad-btn-danger', onclick: () => removeWidget(def) }, 'Sil')));
  }

  function sizeEditor(def) {
    const wrap = h('div');
    const g = grid();
    const presets = [[1, 1], [2, 1], [1, 2], [2, 2], [3, 1], [3, 2], [2, 3], [3, 3], [4, 2], [4, 4], [6, 2], [6, 4]];
    const sizes = h('div', { class: 'ad-sizes' });
    for (const [w, h0] of presets) {
      if (w > g.cols || h0 > g.rows) continue;
      const fitsHere = inBounds({ x: def.x, y: def.y, w, h: h0 }) && !collides({ x: def.x, y: def.y, w, h: h0 }, def.id);
      const fitsSomewhere = fitsHere || findFreeSpot(w, h0, def.id);
      sizes.appendChild(h('button', {
        class: def.w === w && def.h === h0 ? 'is-active' : '',
        disabled: !fitsSomewhere,
        title: fitsHere ? '' : 'Burada sığmıyor; boş bir yere taşınır',
        onclick: async () => {
          if (fitsHere) { setRect(def, { x: def.x, y: def.y, w, h: h0 }); return; }
          const spot = findFreeSpot(w, h0, def.id);
          if (spot) setRect(def, { x: spot.x, y: spot.y, w, h: h0 });
        }
      }, `${w}×${h0}`));
    }
    wrap.appendChild(sizes);

    const num = (key, label, max) => h('label', null, label, h('input', {
      type: 'number', min: key === 'w' || key === 'h' ? 1 : 0, max, value: def[key],
      onchange: (e) => {
        const r = { x: def.x, y: def.y, w: def.w, h: def.h };
        r[key] = parseInt(e.target.value, 10);
        if (!setRect(def, r)) e.target.value = def[key];
      }
    }));
    wrap.appendChild(h('div', { class: 'ad-row' },
      num('x', 'Sütun', g.cols - 1), num('y', 'Satır', g.rows - 1), num('w', 'Genişlik', g.cols), num('h', 'Yükseklik', g.rows)));
    wrap.appendChild(h('small', { class: 'ad-help' }, 'Klavye: oklar taşır, Shift + oklar boyutlandırır.'));
    return wrap;
  }

  function jsonEditor(def) {
    const area = h('textarea', { spellcheck: 'false' });
    area.value = JSON.stringify(def.props || {}, null, 2);
    return h('div', null,
      h('label', { class: 'ad-field' }, h('span', null, 'Özellikler (JSON)'), area,
        h('small', null, 'Formda olmayan her şey burada (sensör seçicileri, alt değerler…). Biçim: docs/layout.md')),
      h('button', {
        class: 'ad-btn',
        onclick: async () => {
          try {
            const value = JSON.parse(area.value || '{}');
            if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('nesne olmalı');
            def.props = value;
            markDirty();
            renderPage();
            renderInspector();
            toast('Uygulandı', 'ok');
          } catch (e) {
            toast('JSON hatalı: ' + e.message, 'err');
          }
        }
      }, 'JSON\'u uygula'));
  }

  // ---------------------------------------------------------------- alan yardımcıları

  /** props[key]'i ayarlar; boş değer anahtarı siler (widget varsayılanı kullanır). */
  function setProp(props, key, value, rerenderInspector) {
    if (value === '' || value === undefined || value === null) delete props[key];
    else props[key] = value;
    scheduleRebuild();
    if (rerenderInspector) renderInspector();
  }

  function textField(props, key, label, help, placeholder) {
    return h('label', { class: 'ad-field' }, h('span', null, label),
      h('input', { type: 'text', value: props[key] || '', placeholder, oninput: (e) => setProp(props, key, e.target.value) }),
      help ? h('small', null, help) : null);
  }

  function numberField(props, key, label, help) {
    return h('label', { class: 'ad-field' }, h('span', null, label),
      h('input', {
        type: 'number', value: props[key] ?? '',
        oninput: (e) => setProp(props, key, e.target.value === '' ? null : Number(e.target.value))
      }),
      help ? h('small', null, help) : null);
  }

  /** Varsayılanı "açık" olan seçenek: kapatınca false yazılır, açınca anahtar silinir. */
  function checkField(props, key, label, defaultOn = true) {
    const on = defaultOn ? props[key] !== false : props[key] === true;
    return h('label', { class: 'ad-check' },
      h('input', {
        type: 'checkbox', checked: on,
        onchange: (e) => setProp(props, key, e.target.checked === defaultOn ? null : e.target.checked)
      }), label);
  }

  function segField(props, key, label, options, fallback) {
    const current = props[key] || fallback;
    const seg = h('div', { class: 'ad-seg' });
    for (const [value, text] of options) {
      seg.appendChild(h('button', {
        class: value === current ? 'is-active' : '',
        onclick: () => setProp(props, key, value === fallback ? null : value, true)
      }, text));
    }
    return h('div', { class: 'ad-field' }, h('span', { class: 'ad-label' }, label), seg);
  }

  function selectField(props, key, label, options, help) {
    const sel = h('select', { onchange: (e) => setProp(props, key, e.target.value, true) });
    for (const [value, text] of options) sel.appendChild(h('option', { value }, text));
    sel.value = props[key] ?? options[0][0];
    return h('label', { class: 'ad-field' }, h('span', null, label), sel, help ? h('small', null, help) : null);
  }

  function colorField(props, key, label, fallback = '#4f8cff') {
    const current = (props[key] || fallback).toLowerCase();
    const input = h('input', { type: 'color', value: current, oninput: (e) => setProp(props, key, e.target.value) });
    const row = h('div', { class: 'ad-swatches' }, input);
    for (const c of COLORS) {
      row.appendChild(h('span', {
        class: 'ad-swatch' + (c === current ? ' is-active' : ''), style: 'background:' + c, title: c,
        onclick: () => setProp(props, key, c, true)
      }));
    }
    return h('div', { class: 'ad-field' }, h('span', { class: 'ad-label' }, label), row);
  }

  // ---------------------------------------------------------------- ikon seçici

  function iconHtml(name) {
    if (!name) return '';
    if (name.startsWith('/icons/')) return `<img src="${name}" alt="">`;
    return PC.icons.ui(name) || '';
  }

  function iconField(props, key, label) {
    const value = props[key] || '';
    const preview = h('div', { class: 'ad-icon-preview' });
    const paint = (v) => {
      const html = iconHtml(v);
      if (html) preview.innerHTML = html; else preview.textContent = v || '—';
    };
    paint(value);

    const text = h('input', {
      type: 'text', value: value.startsWith('/icons/') ? '' : value, placeholder: 'ikon adı, emoji ya da metin',
      oninput: (e) => { paint(e.target.value); setProp(props, key, e.target.value.trim()); markActive(e.target.value.trim()); }
    });

    const gridEl = h('div', { class: 'ad-icon-grid' });
    const cells = [];
    const markActive = (v) => { for (const c of cells) c.el.classList.toggle('is-active', c.value === v); };
    const pick = (v) => { setProp(props, key, v); paint(v); text.value = v.startsWith('/icons/') ? '' : v; markActive(v); };

    gridEl.appendChild(h('div', { class: 'ad-icon-sep' }, 'Yüklenenler'));
    gridEl.appendChild(h('button', {
      class: 'ad-icon-cell', title: 'Resim yükle (PNG, JPG, GIF, SVG · en fazla 512 KB)',
      onclick: () => uploadIcon((url) => { pick(url); renderInspector(); })
    }, '＋'));
    for (const icon of uploadedIcons) {
      const cellEl = h('button', { class: 'ad-icon-cell', title: icon.name, onclick: () => pick(icon.url), html: iconHtml(icon.url) });
      cellEl.appendChild(h('span', {
        class: 'ad-icon-del', title: 'Sil',
        onclick: async (e) => {
          e.stopPropagation();
          if (!await askYes('Bu resim silinsin mi? Kullanan butonlar ikonsuz kalır.')) return;
          try {
            await api('DELETE', '/icons/' + icon.name);
            await loadIcons();
            renderInspector();
          } catch (err) { toast('Silinemedi: ' + err.message, 'err'); }
        }
      }, '×'));
      cells.push({ value: icon.url, el: cellEl });
      gridEl.appendChild(cellEl);
    }
    gridEl.appendChild(h('div', { class: 'ad-icon-sep' }, 'Hazır ikonlar'));
    for (const name of PC.icons.uiNames()) {
      const cellEl = h('button', { class: 'ad-icon-cell', title: name, onclick: () => pick(name), html: PC.icons.ui(name) });
      cells.push({ value: name, el: cellEl });
      gridEl.appendChild(cellEl);
    }
    markActive(value);

    return h('div', { class: 'ad-field' }, h('span', { class: 'ad-label' }, label),
      h('div', { class: 'ad-icon-current' }, preview, text),
      gridEl);
  }

  function uploadIcon(done) {
    const input = $('#icon-file');
    input.value = '';
    input.onchange = async () => {
      const file = input.files[0];
      if (!file) return;
      if (file.size > 512 * 1024) { toast('Dosya 512 KB\'tan büyük', 'err'); return; }
      try {
        const res = await api('POST', '/icons', file, file.type || 'application/octet-stream');
        await loadIcons();
        toast('Resim yüklendi', 'ok');
        done(res.url);
      } catch (e) {
        toast('Yüklenemedi: ' + e.message, 'err');
      }
    };
    input.click();
  }

  // ---------------------------------------------------------------- tipe özel formlar

  // ---------------------------------------------------------------- butonun kendi kısayolu
  // "Program aç", "Web sitesi aç" gibi eylemler settings.json → shortcuts'a butona ait bir kayıt
  // ("btn-" ile başlayan kimlik) yazar. Kullanıcı Ayarlar'a gitmeden butonun içinde düzenler.

  const OWN_PREFIX = 'btn-';
  const shortcutList = () => (settings ? (settings.shortcuts = settings.shortcuts || []) : []);
  const findShortcut = (id) => shortcutList().find((x) => x.id === id);
  const ownedShortcut = (props) => (props.shortcut && props.shortcut.startsWith(OWN_PREFIX) ? findShortcut(props.shortcut) : null);
  /** Bir butonun eylem taşıyan tüm parçaları: dokunma (props), uzun basma (props.hold) ve makro adımları. */
  function actionTargets(props) {
    if (!props) return [];
    const out = [props];
    const steps = (t) => (Array.isArray(t.steps) ? t.steps.filter((x) => x && typeof x === 'object') : []);
    out.push(...steps(props));
    if (props.hold && typeof props.hold === 'object') out.push(props.hold, ...steps(props.hold));
    return out;
  }
  const shortcutUsers = (id) => layout.pages.reduce((n, p) => n + p.widgets.reduce((m, w) =>
    m + actionTargets(w.props).filter((t) => t.shortcut === id).length, 0), 0);
  /** Widget silinince: ona ait kısayollar (başka buton kullanmıyorsa) da gider. */
  const dropWidgetShortcuts = (props) => { for (const t of actionTargets(props)) if (t.shortcut) dropOwnedShortcut(t.shortcut); };

  /** Butona ait kısayolu, onu kullanan başka buton kalmadıysa siler. */
  function dropOwnedShortcut(id, allowedUses = 0) {
    if (!id || !id.startsWith(OWN_PREFIX) || !settings) return;
    if (shortcutUsers(id) > allowedUses) return;
    const list = shortcutList();
    const i = list.findIndex((x) => x.id === id);
    if (i >= 0) { list.splice(i, 1); settingsDirty(); }
  }

  /** Çoğaltılan butonun kendi kısayolunun kopyası olsun (ikisi aynı kaydı değiştirmesin). */
  function cloneOwnedShortcut(props) {
    const sc = ownedShortcut(props);
    if (!sc) return;
    const copy = clone(sc);
    copy.id = uniqueId(sc.id.replace(/-\d+$/, ''), shortcutList().map((x) => x.id));
    shortcutList().push(copy);
    props.shortcut = copy.id;
    settingsDirty();
  }

  function currentAction(props) {
    if (typeof props.wait === 'number') return ACTIONS.find((a) => a.key === 'wait');
    if (props.shortcut) {
      const own = ownedShortcut(props);
      if (own) return ACTIONS.find((a) => a.shortcutType === (own.type || 'app')) || ACTIONS.find((a) => a.key === 'shortcut');
      return ACTIONS.find((a) => a.key === 'shortcut');
    }
    if (!props.action) return ACTIONS[0];
    if (props.action === 'audio.stepVolume') {
      return ACTIONS.find((a) => a.key === ((props.args && props.args.delta) < 0 ? 'volume.down' : 'volume.up'));
    }
    return ACTIONS.find((a) => (a.action || a.key) === props.action && a.key !== 'custom') || ACTIONS.find((a) => a.key === 'custom');
  }

  /**
   * nested: uzun basma ya da makro adımı (kendi etiketi/ikonu/durumu yok; yalnız ne yapacağı).
   */
  function applyAction(props, next, nested) {
    const prev = currentAction(props);
    const prevOwned = ownedShortcut(props);
    if (next.shortcutType && !settings) { toast('Ayarlar okunamadı; sayfayı yenileyip tekrar dene', 'err'); renderInspector(); return; }
    // Makrodan çıkılıyorsa adımlarının kendi kısayolları da gitsin.
    const oldSteps = Array.isArray(props.steps) ? props.steps : [];
    for (const k of ['action', 'args', 'shortcut', 'state', 'activeLabel', 'activeIcon', 'activeColor', 'steps', 'wait', 'liveLabel']) delete props[k];
    for (const st of oldSteps) if (st && st.shortcut) dropOwnedShortcut(st.shortcut);
    if (next.shortcutType) {
      let sc = prevOwned;
      if (sc) {
        delete sc.target; delete sc.keys; delete sc.text; delete sc.args;
      } else {
        const base = OWN_PREFIX + (slug(selectedId || 'buton') || 'buton');
        sc = { id: uniqueId(base, shortcutList().map((x) => x.id)) };
        shortcutList().push(sc);
      }
      sc.type = next.shortcutType;
      sc.name = props.label || next.name;
      if (sc.type === 'keys') sc.keys = ''; else if (sc.type === 'text') sc.text = ''; else sc.target = '';
      props.shortcut = sc.id;
      settingsDirty();
    } else {
      if (prevOwned) dropOwnedShortcut(prevOwned.id);
      if (next.key === 'shortcut') {
        const first = shortcutList().find((x) => !x.id.startsWith(OWN_PREFIX));
        if (first) props.shortcut = first.id;
      } else if (next.key === 'macro') {
        props.action = 'macro';
        props.steps = [];
      } else if (next.key === 'wait') {
        props.wait = 500;
      } else if (next.key === 'custom') {
        props.action = prev && prev.key !== 'none' && !prev.shortcutType && prev.key !== 'shortcut' ? (prev.action || prev.key) : 'server.info';
      } else if (next.key !== 'none') {
        props.action = next.action || next.key;
        if (next.args) props.args = clone(next.args);
        if (next.liveLabel && !nested) props.liveLabel = clone(next.liveLabel);
        if (next.confirm && !nested) props.confirm = true;
        if (next.state && !nested) {
          props.state = clone(next.state);
          if (next.activeIcon) props.activeIcon = next.activeIcon;
          if (next.activeLabel) props.activeLabel = next.activeLabel;
          props.activeColor = '#ff5c6c';
        }
      }
    }
    if (nested) { scheduleRebuild(); renderInspector(); return; }
    // İkon / etiket hâlâ önceki eylemin varsayılanıysa yenisininkini al.
    if (next.icon !== undefined && (!props.icon || (prev && props.icon === prev.icon) || props.icon === 'star')) props.icon = next.icon;
    if (next.label !== undefined && (!props.label || (prev && props.label === prev.label) || props.label === 'Yeni buton')) {
      if (next.label) props.label = next.label; else delete props.label;
    }
    scheduleRebuild();
    renderInspector();
  }

  /** Kaydetmeden önce: butona ait kısayolların adı butonun etiketini izlesin (Ayarlar'daki listede tanınsın). */
  function syncOwnedShortcutNames() {
    if (!settings || !layout) return;
    for (const p of layout.pages) {
      for (const w of p.widgets) {
        const sc = w.props && ownedShortcut(w.props);
        if (sc && w.props.label && sc.name !== w.props.label) sc.name = w.props.label;
      }
    }
  }

  /**
   * Programın ikonu, <img> için. /api/admin "X-DeckOS" başlığı ister, <img> başlık gönderemez:
   * fetch ile alınır, blob adresi olarak (bir kez) saklanır.
   */
  const appIconCache = new Map();
  function loadAppIcon(img, path, onFail) {
    if (!appIconCache.has(path)) {
      appIconCache.set(path, fetch('/api/admin/apps/icon?path=' + encodeURIComponent(path), { headers: { 'X-DeckOS': 'admin' } })
        .then((r) => (r.ok ? r.blob() : null)).then((b) => (b ? URL.createObjectURL(b) : null)).catch(() => null));
    }
    appIconCache.get(path).then((url) => { if (url) img.src = url; else if (onFail) onFail(); });
  }

  /** Programın ikonunu (Başlat menüsü kısayolu ya da exe) yüklenmiş ikon olarak kaydeder; adresini döndürür. */
  async function importAppIcon(path) {
    try {
      const res = await fetch('/api/admin/apps/icon?path=' + encodeURIComponent(path), { headers: { 'X-DeckOS': 'admin' } });
      if (!res.ok) return null;
      const saved = await api('POST', '/icons', await res.blob(), 'image/png');
      await loadIcons();
      return saved.url;
    } catch { return null; }
  }

  const fileTitle = (path) => (path || '').split(/[\\/]/).pop().replace(/\.(exe|lnk|url|bat|cmd|ps1)$/i, '');

  /** Program seçilince: hedef, (varsayılansa) etiket ve programın kendi ikonu. */
  async function setProgram(props, sc, path, name) {
    const oldName = sc.name;
    sc.target = path;
    settingsDirty();
    const title = name || fileTitle(path);
    if (!props.label || props.label === 'Yeni buton' || props.label === oldName || props.label === 'Program aç') props.label = title;
    sc.name = props.label;
    const icon = await importAppIcon(path);
    if (icon) props.icon = icon;
    scheduleRebuild();
    renderInspector();
    markDirty();
    toast(title + ' seçildi', 'ok');
  }

  /** Kurulu programlar: aranabilir liste (Başlat menüsündeki her şey). */
  async function pickInstalledApp(onPick) {
    let apps;
    try { apps = await api('GET', '/apps'); } catch (e) { toast('Program listesi alınamadı: ' + e.message, 'err'); return; }
    const search = h('input', { type: 'search', placeholder: 'Program ara… (ör. Spotify, Chrome, Steam)', autocomplete: 'off' });
    const list = h('div', { class: 'ad-app-list' });
    const iconObserver = new IntersectionObserver((entries) => {
      for (const en of entries) {
        if (!en.isIntersecting) continue;
        loadAppIcon(en.target, en.target.dataset.path, () => { en.target.style.visibility = 'hidden'; });
        iconObserver.unobserve(en.target);
      }
    }, { root: list });
    const close = () => { document.removeEventListener('keydown', onKey, true); iconObserver.disconnect(); overlay.remove(); };
    const onKey = (e) => {
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(); }
      else if (e.key === 'Enter') { const first = list.querySelector('.ad-app-row'); if (first) { e.preventDefault(); first.click(); } }
    };
    const draw = () => {
      const q = search.value.trim().toLocaleLowerCase('tr');
      list.innerHTML = '';
      const shown = apps.filter((a) => !q || a.name.toLocaleLowerCase('tr').includes(q) || a.folder.toLocaleLowerCase('tr').includes(q)).slice(0, 300);
      if (!shown.length) list.appendChild(h('p', { class: 'ad-muted', style: 'padding:14px' }, 'Bulunamadı. "Gözat…" ile dosyayı kendin seçebilirsin.'));
      for (const a of shown) {
        const img = h('img', { alt: '', 'data-path': a.path });
        list.appendChild(h('button', { class: 'ad-app-row', onclick: () => { close(); onPick(a); } },
          h('span', { class: 'ad-app-icon' }, img),
          h('span', { class: 'ad-app-text' }, h('b', null, a.name), a.folder ? h('small', null, a.folder) : null)));
        iconObserver.observe(img);
      }
    };
    search.addEventListener('input', draw);
    const overlay = h('div', { class: 'ad-modal', onpointerdown: (e) => { if (e.target === overlay) close(); } },
      h('div', { class: 'ad-modal-box ad-app-box' },
        h('div', { class: 'ad-app-head' }, h('h3', null, 'Program seç'), h('button', { class: 'ad-icon-btn', title: 'Kapat', html: GLYPH.close, onclick: close })),
        search, list));
    document.body.appendChild(overlay);
    document.addEventListener('keydown', onKey, true);
    draw();
    search.focus();
  }

  /** Tuş kaydedici: kutuya tıkla, kombinasyona bas. Sunucunun anladığı adlarla yazar (KeySender). */
  const KEY_NAMES = {
    Escape: 'Esc', Space: 'Space', Enter: 'Enter', NumpadEnter: 'Enter', Tab: 'Tab', Backspace: 'Backspace', Delete: 'Delete',
    Insert: 'Insert', Home: 'Home', End: 'End', PageUp: 'PageUp', PageDown: 'PageDown', ArrowUp: 'Up', ArrowDown: 'Down',
    ArrowLeft: 'Left', ArrowRight: 'Right', PrintScreen: 'PrintScreen', Pause: 'Pause', CapsLock: 'CapsLock',
    ContextMenu: 'Apps', Minus: 'Minus', Equal: 'Plus', NumpadAdd: 'Plus', NumpadSubtract: 'Minus', Comma: 'Comma', Period: 'Period',
    MediaPlayPause: 'MediaPlayPause', MediaTrackNext: 'MediaNext', MediaTrackPrevious: 'MediaPrevious', MediaStop: 'MediaStop',
    AudioVolumeUp: 'VolumeUp', AudioVolumeDown: 'VolumeDown', AudioVolumeMute: 'VolumeMute'
  };

  function comboFromEvent(e) {
    const code = e.code || '';
    let key = null;
    if (/^Key[A-Z]$/.test(code)) key = code.slice(3);
    else if (/^Digit\d$/.test(code)) key = code.slice(5);
    else if (/^F\d{1,2}$/.test(code)) key = code;
    else if (/^Numpad\d$/.test(code)) key = code;
    else if (KEY_NAMES[code]) key = KEY_NAMES[code];
    if (!key) return null;
    const parts = [];
    if (e.ctrlKey) parts.push('Ctrl');
    if (e.altKey) parts.push('Alt');
    if (e.shiftKey) parts.push('Shift');
    if (e.metaKey) parts.push('Win');
    parts.push(key);
    return parts.join('+');
  }

  function keyRecorder(sc) {
    const current = typeof sc.keys === 'string' ? sc.keys : sc.keys ? JSON.stringify(sc.keys) : '';
    const idle = () => (typeof sc.keys === 'string' && sc.keys ? sc.keys : 'Buraya tıkla, sonra tuşlara bas');
    const text = h('input', {
      type: 'text', value: current, placeholder: 'ör. Ctrl+Shift+Esc',
      oninput: (e) => {
        const v = e.target.value;
        if (v.trim().startsWith('[')) { try { sc.keys = JSON.parse(v); } catch { sc.keys = v; } } else sc.keys = v;
        box.textContent = idle();
        settingsDirty();
      }
    });
    const box = h('button', { class: 'ad-keyrec', type: 'button' }, idle());
    let listening = false;
    const stop = () => { listening = false; box.classList.remove('is-on'); box.textContent = idle(); };
    box.addEventListener('click', () => { listening = true; box.classList.add('is-on'); box.textContent = 'Tuşlara bas…'; });
    box.addEventListener('blur', () => { if (listening) stop(); });
    box.addEventListener('keydown', (e) => {
      if (!listening) return;
      e.preventDefault();
      e.stopPropagation();
      const combo = comboFromEvent(e);
      if (!combo) return;  // yalnız Ctrl/Shift/Alt: asıl tuşu bekle
      sc.keys = combo;
      text.value = combo;
      settingsDirty();
      stop();
    });
    return h('div', { class: 'ad-field' }, box,
      h('small', null, 'Windows tuşlu kombinasyonları (Win+D gibi) tarayıcı yakalayamaz; aşağıya elle yaz.'),
      h('div', { style: 'margin-top:8px' }, text),
      h('small', null, 'Makro da olur: ["Ctrl+C", {"delay": 100}, "Ctrl+V"]'));
  }

  /** "Program aç" / "Web sitesi aç" … eylemlerinin butonun içindeki ayarı. */
  function ownedShortcutEditor(body, props, sc) {
    const set = (key, value) => { if (value) sc[key] = value; else delete sc[key]; settingsDirty(); };
    if (sc.type === 'app') {
      const has = !!sc.target;
      const icon = h('span', { class: 'ad-prog-icon' });
      if (has) {
        const img = h('img', { alt: '' });
        loadAppIcon(img, sc.target, () => { icon.innerHTML = PC.icons.ui('desktop'); });
        icon.appendChild(img);
      } else icon.innerHTML = PC.icons.ui('desktop');
      body.appendChild(h('div', { class: 'ad-prog' + (has ? '' : ' is-empty') }, icon,
        h('span', { class: 'ad-prog-text' }, h('b', null, has ? fileTitle(sc.target) : 'Program seçilmedi'),
          h('small', { title: sc.target || '' }, has ? sc.target : 'Listeden seç ya da dosyayı göster'))));
      body.appendChild(h('div', { class: 'ad-prog-actions' },
        h('button', { class: 'ad-btn ad-btn-primary', onclick: () => pickInstalledApp((a) => setProgram(props, sc, a.path, a.name)) }, 'Kurulu programlardan seç'),
        h('button', {
          class: 'ad-btn', title: 'Windows\x27un dosya seçme penceresi açılır',
          onclick: async (e) => {
            const btn = e.currentTarget;
            btn.disabled = true;
            btn.textContent = 'Pencere açık…';
            try {
              const res = await api('POST', '/pick-file');
              if (res.path) await setProgram(props, sc, res.path);
            } catch (err) { toast('Pencere açılamadı: ' + err.message, 'err'); }
            finally { btn.disabled = false; btn.textContent = 'Gözat…'; }
          }
        }, 'Gözat…')));
      body.appendChild(h('details', { class: 'ad-adv' }, h('summary', null, 'Yol ve argüman'),
        h('label', { class: 'ad-field' }, h('span', null, 'Yol'),
          h('input', { type: 'text', value: sc.target || '', placeholder: 'C:\\...\\program.exe', onchange: (e) => { set('target', e.target.value.trim()); renderInspector(); } })),
        h('label', { class: 'ad-field' }, h('span', null, 'Argüman'),
          h('input', { type: 'text', value: sc.args || '', placeholder: 'isteğe bağlı', oninput: (e) => set('args', e.target.value) }))));
    } else if (sc.type === 'url') {
      body.appendChild(h('label', { class: 'ad-field' }, h('span', null, 'Adres'),
        h('input', {
          type: 'text', value: sc.target || '', placeholder: 'youtube.com',
          onchange: (e) => {
            let v = e.target.value.trim();
            if (v && !/^[a-z][a-z0-9+.-]*:/i.test(v)) { v = 'https://' + v; e.target.value = v; }
            set('target', v);
            if (v && (!props.label || props.label === 'Web sitesi aç' || props.label === 'Yeni buton')) {
              try { props.label = new URL(v).hostname.replace(/^www\./, ''); markDirty(); scheduleRebuild(); renderInspector(); } catch { /* geçersiz adres */ }
            }
          }
        }), h('small', null, 'https:// yazmana gerek yok.')));
    } else if (sc.type === 'uri') {
      body.appendChild(h('label', { class: 'ad-field' }, h('span', null, 'Bağlantı'),
        h('input', { type: 'text', value: sc.target || '', placeholder: 'steam://open/main', oninput: (e) => set('target', e.target.value.trim()) }),
        h('small', null, 'ör. steam://open/main, spotify:, ms-settings:display')));
    } else if (sc.type === 'keys') {
      body.appendChild(keyRecorder(sc));
    } else if (sc.type === 'text') {
      const area = h('textarea', { spellcheck: 'false', style: 'min-height:70px;font-family:inherit;font-size:13px', placeholder: 'Butona basınca yazılacak metin' });
      area.value = sc.text || '';
      area.addEventListener('input', () => set('text', area.value));
      body.appendChild(h('label', { class: 'ad-field' }, h('span', null, 'Metin'), area,
        h('small', null, 'O an hangi pencere öndeyse oraya yazılır.')));
    }
  }

  /** − %100 + : bir ölçeği (iconScale, labelScale) %10 adımlarla %50–%200 arası değiştirir; yüzdeye tıklamak %100 yapar. */
  function scaleControl(props, key, what) {
    const scale = typeof props[key] === 'number' ? props[key] : 1;
    const step = (d) => {
      const next = Math.round(clamp(scale + d, 0.5, 2) * 10) / 10;
      setProp(props, key, next === 1 ? null : next, true);
    };
    return h('div', { class: 'ad-tool-group' },
      h('button', { class: 'ad-tool', title: what + ' küçült', html: GLYPH.minus, disabled: scale <= 0.5, onclick: () => step(-0.1) }),
      h('button', {
        class: 'ad-tool ad-tool-value', title: scale === 1 ? what + ' boyutu' : '%100\x27e döndür',
        onclick: () => setProp(props, key, null, true)
      }, Math.round(scale * 100) + '%'),
      h('button', { class: 'ad-tool', title: what + ' büyüt', html: GLYPH.plus, disabled: scale >= 2, onclick: () => step(0.1) }));
  }

  /**
   * Boyut + yatay hiza + dikey hiza + sıfırla. İkon ve yazı için ayrı ayrı:
   * keys = { scale, h, v, extra } (extra: sıfırlanınca silinecek başka anahtarlar).
   */
  function placementField(props, title, what, keys, help) {
    const choice = (key, value, tip, glyph) => h('button', {
      class: 'ad-tool' + ((props[key] || '') === value ? ' is-active' : ''), title: tip,
      html: GLYPH[glyph], onclick: () => setProp(props, key, (props[key] || '') === value ? null : value, true)
    });
    const all = [keys.scale, keys.h, keys.v, ...(keys.extra || [])];
    const custom = all.some((k) => props[k] !== undefined && !(k === 'iconSize' && props[k] === 'm'));
    return h('div', { class: 'ad-field' },
      h('span', { class: 'ad-label' }, title),
      h('div', { class: 'ad-tools' },
        scaleControl(props, keys.scale, what),
        h('div', { class: 'ad-tool-group' },
          choice(keys.h, 'left', 'Sola yasla', 'alignLeft'),
          choice(keys.h, 'center', 'Ortala (yatay)', 'alignCenter'),
          choice(keys.h, 'right', 'Sağa yasla', 'alignRight')),
        h('div', { class: 'ad-tool-group' },
          choice(keys.v, 'top', 'Üste yasla', 'alignTop'),
          choice(keys.v, 'middle', 'Ortala (dikey)', 'alignMiddle'),
          choice(keys.v, 'bottom', 'Alta yasla', 'alignBottom')),
        h('button', {
          class: 'ad-btn ad-btn-ghost ad-tool-reset', disabled: !custom, title: 'Boyut ve konumu varsayılana döndür',
          onclick: () => { for (const k of all) delete props[k]; markDirty(); scheduleRebuild(); renderInspector(); }
        }, h('span', { html: GLYPH.reset }), 'Sıfırla')),
      help ? h('small', null, help) : null);
  }

  const labelPlacementField = (props) => placementField(props, 'Yazı boyutu ve konumu', 'Yazıyı',
    { scale: 'labelScale', h: 'labelAlign', v: 'labelValign' },
    'Yazının yeri ikondan bağımsızdır: ikonu taşımak yazıyı oynatmaz. En fazla iki satır gösterilir.');

  const iconPlacementField = (props) => placementField(props, 'İkon boyutu ve konumu', 'İkonu',
    { scale: 'iconScale', h: 'align', v: 'valign', extra: ['iconSize'] },
    'Konum seçilmezse temanın kendi düzeni kullanılır.');

  /**
   * Eylem seçici: liste + seçilen eylemin ayarları. target: butonun props'u, props.hold ya da bir makro adımı.
   * opts: { macro: makro seçilebilir mi, nested: uzun basma/adım (etiket-ikon dokunulmaz), step: bekle seçilebilir, noneLabel }
   */
  function actionEditor(body, target, opts = {}) {
    const action = currentAction(target);
    const sel = h('select', {
      onchange: (e) => {
        if (opts.attach) opts.attach();
        applyAction(target, ACTIONS.find((a) => a.key === e.target.value), !!opts.nested);
      }
    });
    const groups = new Map();
    for (const a of ACTIONS) {
      if (a.key === 'macro' && !opts.macro) continue;
      if (a.stepOnly && !opts.step) continue;
      const option = h('option', { value: a.key }, a.key === 'none' && opts.noneLabel ? opts.noneLabel : a.name);
      if (!a.group) { sel.appendChild(option); continue; }
      if (!groups.has(a.group)) { groups.set(a.group, h('optgroup', { label: a.group })); sel.appendChild(groups.get(a.group)); }
      groups.get(a.group).appendChild(option);
    }
    sel.value = action.key;
    body.appendChild(h('label', { class: 'ad-field' }, sel));

    const own = ownedShortcut(target);
    if (own) ownedShortcutEditor(body, target, own);

    if (action.key === 'shortcut') {
      const list = shortcutList().filter((x) => !x.id.startsWith(OWN_PREFIX));
      if (!list.length) {
        body.appendChild(h('p', { class: 'ad-help' }, 'Kayıtlı kısayol yok. Yukarıdan "Program aç" ya da "Web sitesi aç"ı seçmek daha kolay.'));
      } else {
        const ssel = h('select', { onchange: (e) => setProp(target, 'shortcut', e.target.value, true) });
        for (const x of list) ssel.appendChild(h('option', { value: x.id }, `${x.name || x.id} · ${x.type}`));
        ssel.value = target.shortcut;
        body.appendChild(h('label', { class: 'ad-field' }, h('span', null, 'Kısayol'), ssel,
          h('small', null, 'Birden çok butonun ortak kullandığı kısayollar Ayarlar → Kısayollar\x27da.')));
      }
    }
    if (action.choice) {
      target.args = target.args || {};
      const csel = h('select', {
        onchange: (e) => { target.args[action.choice.key] = e.target.value; scheduleRebuild(); }
      });
      for (const [v, t] of action.choice.options) csel.appendChild(h('option', { value: v }, t));
      csel.value = target.args[action.choice.key];
      body.appendChild(h('label', { class: 'ad-field' }, h('span', null, action.choice.label), csel));
    }
    if (action.colorArg) {
      target.args = target.args || {};
      body.appendChild(colorField(target.args, action.colorArg, 'Işık rengi'));
    }
    if (action.textArg) {
      target.args = target.args || {};
      const ta = action.textArg;
      body.appendChild(h('label', { class: 'ad-field' }, h('span', null, ta.label),
        h('input', { type: 'text', value: target.args[ta.key] || '', oninput: (e) => { target.args[ta.key] = e.target.value; scheduleRebuild(); } }),
        ta.help ? h('small', null, ta.help) : null));
    }
    if (action.outputs) {
      // Hangi cihazlar arasında geçilsin: işaretlenenler; hiçbiri işaretli değilse bağlı olan hepsi.
      target.args = target.args || {};
      const names = Array.isArray(target.args.names) ? target.args.names : (target.args.names = []);
      const list = h('div', { class: 'ad-field' }, h('span', null, 'Geçilecek cihazlar'), h('small', { class: 'ad-help' }, 'Cihazlar yükleniyor…'));
      body.appendChild(list);
      fetch('/api/topics/audio').then((r) => r.json()).then((audio) => {
        list.lastChild.remove();
        const all = [...new Set([...(audio.outputs || []), ...names])];
        for (const name of all) {
          list.appendChild(h('label', { class: 'ad-check', style: 'margin:4px 0' },
            h('input', {
              type: 'checkbox', checked: names.includes(name),
              onchange: (e) => {
                const i = names.indexOf(name);
                if (e.target.checked && i < 0) names.push(name);
                if (!e.target.checked && i >= 0) names.splice(i, 1);
                scheduleRebuild();
              }
            }), h('span', null, name, audio.outputs && !audio.outputs.includes(name) ? h('small', { class: 'ad-help' }, 'Şu an bağlı değil') : null)));
        }
        list.appendChild(h('small', null, 'Her dokunuşta sıradakine geçer. Hiçbirini işaretlemezsen bağlı tüm cihazlar arasında döner. Butonun yazısı o anki cihazı gösterir.'));
      }).catch(() => { list.lastChild.textContent = 'Cihaz listesi alınamadı.'; });
    }
    if (action.key === 'wait') {
      body.appendChild(h('label', { class: 'ad-field' }, h('span', null, 'Süre (saniye)'),
        h('input', {
          type: 'number', min: '0.1', max: '30', step: '0.1', value: (target.wait || 500) / 1000,
          oninput: (e) => { const v = Number(e.target.value); if (v > 0) { target.wait = Math.round(Math.min(30, v) * 1000); scheduleRebuild(); } }
        })));
    }
    if (action.key === 'custom') {
      body.appendChild(textField(target, 'action', 'Komut', 'ör. media.next, rgb.color, fan.preset — liste: docs/protocol.md'));
      const area = h('textarea', { spellcheck: 'false', style: 'min-height:70px' });
      area.value = JSON.stringify(target.args || {}, null, 1);
      area.addEventListener('change', () => {
        try { const v = JSON.parse(area.value || '{}'); setProp(target, 'args', Object.keys(v).length ? v : null); }
        catch { toast('Argümanlar geçerli JSON değil', 'err'); }
      });
      body.appendChild(h('label', { class: 'ad-field' }, h('span', null, 'Argümanlar (JSON)'), area));
    }
    if (action.key === 'macro') macroEditor(body, target);
  }

  /** Makro: sırayla çalışan adımlar. Her adım kendi eylem seçicisiyle; arada "Bekle" kullanılabilir. */
  function macroEditor(body, target) {
    target.steps = Array.isArray(target.steps) ? target.steps : [];
    const steps = target.steps;
    const box = h('div', { class: 'ad-macro' });
    if (!steps.length) {
      box.appendChild(h('p', { class: 'ad-help', style: 'margin:0 0 8px' }, 'Adımlar sırayla çalışır. Ör. Discord\x27u sessize al → müziği duraklat → ışıkları kırmızı yap.'));
    }
    steps.forEach((step, i) => {
      const head = h('div', { class: 'ad-macro-head' },
        h('span', { class: 'ad-macro-num' }, String(i + 1)),
        h('span', { class: 'ad-macro-title' }, (currentAction(step).name || 'Adım').replace(/^— | —$/g, '')),
        h('button', {
          class: 'ad-icon-btn', type: 'button', title: 'Yukarı taşı', html: GLYPH.up, disabled: i === 0,
          onclick: () => { steps.splice(i - 1, 0, steps.splice(i, 1)[0]); scheduleRebuild(); renderInspector(); }
        }),
        h('button', {
          class: 'ad-icon-btn', type: 'button', title: 'Aşağı taşı', html: GLYPH.down, disabled: i === steps.length - 1,
          onclick: () => { steps.splice(i + 1, 0, steps.splice(i, 1)[0]); scheduleRebuild(); renderInspector(); }
        }),
        h('button', {
          class: 'ad-icon-btn ad-icon-danger', type: 'button', title: 'Adımı sil', html: GLYPH.trash,
          onclick: () => {
            const [gone] = steps.splice(i, 1);
            if (gone && gone.shortcut) dropOwnedShortcut(gone.shortcut);
            scheduleRebuild(); renderInspector();
          }
        }));
      const stepBody = h('div', { class: 'ad-macro-step' }, head);
      actionEditor(stepBody, step, { nested: true, step: true, noneLabel: '— Bir iş seç —' });
      box.appendChild(stepBody);
    });
    box.appendChild(h('button', {
      class: 'ad-btn ad-macro-add', type: 'button',
      onclick: () => { steps.push({}); scheduleRebuild(); renderInspector(); }
    }, '+ Adım ekle'));
    body.appendChild(box);
  }

  const TYPE_EDITORS = {
    button(body, def, props) {
      // Önce ne yapacağı: buton bir iş için eklenir; görünüm ondan sonra gelir.
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Dokununca'));
      actionEditor(body, props, { macro: true });
      body.appendChild(checkField(props, 'confirm', 'Önce onay iste (yanlışlıkla basılmasın: iki kez dokun)', false));

      // Uzun basınca: ikinci bir iş (ör. dokununca müzik duraklat, uzun basınca sonraki parça).
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Uzun basınca'));
      const hasHold = !!(props.hold && (props.hold.action || props.hold.shortcut));
      if (!hasHold) {
        body.appendChild(h('p', { class: 'ad-help', style: 'margin:-4px 0 8px' }, 'Butona yarım saniye basılı tutunca başka bir iş yapsın (isteğe bağlı).'));
      }
      // Boş uzun basma kaydı düzende tutulmaz; bir eylem seçilince props.hold'a bağlanır.
      const hold = props.hold && typeof props.hold === 'object' ? props.hold : {};
      if (!hold.action && !hold.shortcut) delete props.hold;
      actionEditor(body, hold, { macro: true, nested: true, noneLabel: '— Uzun basma yok —', attach: () => { props.hold = hold; } });

      body.appendChild(h('div', { class: 'ad-section-title' }, 'Görünüm'));
      const shortcutName = props.shortcut && findShortcut(props.shortcut);
      body.appendChild(textField(props, 'label', 'Etiket', null, shortcutName ? shortcutName.name : 'Buton'));
      const showLabel = checkField(props, 'showLabel', 'Etiketi göster');
      showLabel.querySelector('input').addEventListener('change', () => renderInspector());
      body.appendChild(showLabel);
      if (props.showLabel !== false) body.appendChild(labelPlacementField(props));
      body.appendChild(iconField(props, 'icon', 'İkon'));
      body.appendChild(segField(props, 'iconSize', 'İkon boyutu', [['s', 'Küçük'], ['m', 'Orta'], ['l', 'Büyük'], ['xl', 'Dev']], 'm'));
      body.appendChild(iconPlacementField(props));
      body.appendChild(colorField(props, 'color', 'Renk'));

      if (props.state) {
        body.appendChild(h('div', { class: 'ad-section-title' }, 'Aktif görünüm'));
        body.appendChild(h('p', { class: 'ad-help', style: 'margin:-4px 0 10px' }, 'Durum açıkken (ör. mikrofon kapalı) buton böyle görünür.'));
        body.appendChild(textField(props, 'activeLabel', 'Aktif etiket'));
        body.appendChild(iconField(props, 'activeIcon', 'Aktif ikon'));
        body.appendChild(colorField(props, 'activeColor', 'Aktif renk', '#ff5c6c'));
      }
    },

    sensor(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Sensör'));
      body.appendChild(textField(props, 'label', 'Başlık'));
      body.appendChild(sensorPicker(props, 'sensor'));
      body.appendChild(colorField(props, 'color', 'Renk'));
      body.appendChild(checkField(props, 'model', 'Donanım adını başlıkta göster', false));
      body.appendChild(checkField(props, 'history', 'Grafik çiz'));
      body.appendChild(h('div', { class: 'ad-row' }, numberField(props, 'warn', 'Uyarı'), numberField(props, 'crit', 'Kritik'), numberField(props, 'max', 'Ölçek üst')));
      body.appendChild(h('small', { class: 'ad-help' }, 'Alt değerler şeridi (stats) için Gelişmiş JSON\'u kullan.'));
    },

    pair(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Görünüm'));
      body.appendChild(textField(props, 'label', 'Başlık'));
      body.appendChild(colorField(props, 'color', 'Renk'));
    },

    list(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Görünüm'));
      body.appendChild(textField(props, 'label', 'Başlık'));
      body.appendChild(colorField(props, 'color', 'Renk'));
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Satırlar'));
      props.items = props.items || [];
      props.items.forEach((item, i) => {
        body.appendChild(h('div', { class: 'ad-row', style: 'align-items:end' },
          textField(item, 'label', `${i + 1}. satır`),
          h('button', {
            class: 'ad-icon-btn', style: 'margin-bottom:14px', title: 'Satırı sil',
            onclick: async () => { props.items.splice(i, 1); scheduleRebuild(); renderInspector(); }
          }, '✕')));
        body.appendChild(sensorPicker(item, 'sensor', true));
      });
      body.appendChild(h('button', {
        class: 'ad-btn ad-btn-ghost ad-wide',
        onclick: async () => { props.items.push({ label: 'Yeni', sensor: { hw: ['Cpu'], type: 'Load', name: ['CPU Total'] } }); scheduleRebuild(); renderInspector(); }
      }, '+ Satır ekle'));
    },

    clock(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Saat'));
      body.appendChild(textField(props, 'label', 'Başlık', 'Boşsa hava durumu konumu yazar'));
      body.appendChild(checkField(props, 'seconds', 'Saniyeyi göster'));
      body.appendChild(checkField(props, 'weather', 'Hava durumunu göster'));
    },

    media(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Medya'));
      body.appendChild(checkField(props, 'volume', 'Ses kaydırıcısını göster'));
      body.appendChild(checkField(props, 'muteAll', 'Ses kaydırıcısı ve ikonu bilgisayarın tüm sesini değiştirsin', false));
      body.appendChild(h('small', { class: 'ad-help' }, 'Kapalıyken kaydırıcı ve ikon yalnız videoyu / müziği çalan programın (ör. YouTube açık Chrome) sesini kısar ve susturur; oyun ve Discord aynı seste kalır. Program o an ses çalmıyorsa genel ses değişir. En az 3×2 önerilir.'));
    },

    fans(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Fanlar'));
      body.appendChild(textField(props, 'label', 'Başlık', 'Fan sınırları: Ayarlar → Fanlar'));
    },

    rgb(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Işıklar'));
      body.appendChild(textField(props, 'label', 'Başlık'));
    },

    ai(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'AI kota'));
      body.appendChild(selectField(props, 'provider', 'Sağlayıcı', [['claude', 'Claude'], ['codex', 'Codex']]));
    },

    games(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Oyunlar'));
      body.appendChild(textField(props, 'label', 'Başlık'));
      body.appendChild(selectField(props, 'source', 'Kaynak', [['', 'Hepsi'], ['steam', 'Yalnız Steam'], ['riot', 'Yalnız Riot'], ['custom', 'Yalnız elle eklenenler']]));
      body.appendChild(numberField(props, 'columns', 'Sütun sayısı', 'Boşsa genişliğe göre. Tek satır yüksekliğinde yatay şerit olur.'));
      body.appendChild(h('small', { class: 'ad-help' }, 'Oyun gizleme ve elle ekleme: Ayarlar → Oyunlar.'));
    },

    programs(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Programlar'));
      body.appendChild(textField(props, 'label', 'Başlık'));
      body.appendChild(numberField(props, 'columns', 'Sütun sayısı', 'Boşsa genişliğe göre. Çok geniş ve alçak kartta yatay şerit olur.'));
      const apps = Array.isArray(props.apps) ? props.apps : [];
      const setApps = (next) => setProp(props, 'apps', next.length ? next : null, true);
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Gösterilecek programlar'));
      const chips = h('div', { class: 'ad-chips' });
      apps.forEach((name, i) => {
        chips.appendChild(h('span', { class: 'ad-app-chip' }, name,
          i > 0 ? h('button', { type: 'button', title: 'Öne al', html: GLYPH.up, onclick: () => { const n = apps.slice(); n.splice(i - 1, 0, n.splice(i, 1)[0]); setApps(n); } }) : null,
          h('button', { type: 'button', title: 'Kaldır', html: GLYPH.close, onclick: () => setApps(apps.filter((x) => x !== name)) })));
      });
      if (!apps.length) chips.appendChild(h('span', { class: 'ad-help' }, 'Seçim yok: kurulu programların hepsi görünür.'));
      body.appendChild(chips);
      body.appendChild(h('div', { class: 'ad-inline' },
        h('button', { type: 'button', class: 'ad-btn', onclick: () => pickInstalledApp((a) => {
          if (apps.some((x) => x.toLowerCase() === a.name.toLowerCase())) { toast('Zaten listede', 'err'); return; }
          setApps([...apps, a.name]);
        }) }, '+ Program ekle'),
        apps.length ? h('button', { type: 'button', class: 'ad-btn ad-btn-ghost', onclick: () => setApps([]) }, 'Hepsini göster') : null));
      body.appendChild(h('small', { class: 'ad-help' }, 'Liste Başlat menüsündeki kurulu programlardan gelir. Tablette dokununca program bu bilgisayarda açılır.'));
    },

    fps(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'FPS'));
      body.appendChild(textField(props, 'label', 'Başlık'));
      body.appendChild(numberField(props, 'target', 'Hedef FPS', 'Çubuklarda kesik çizgi; altına düşünce sarı, çok düşünce kırmızı (boşsa 60)'));
      body.appendChild(colorField(props, 'color', 'Renk', '#3ecf8e'));
      body.appendChild(h('small', { class: 'ad-help' }, 'Öndeki oyunun FPS\x27i. DirectX 10/11/12 oyunlarında çalışır (LoL, CS2, Valorant…); Vulkan / OpenGL oyunları ölçülemez. Ölçüm yalnız bu widget ekrandayken açıktır.'));
    },

    obs(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'OBS'));
      body.appendChild(textField(props, 'label', 'Başlık'));
      body.appendChild(checkField(props, 'controls', 'Yayın / kayıt düğmelerini göster'));
      body.appendChild(h('small', { class: 'ad-help' }, 'Sahneye dokununca OBS o sahneye geçer; alttaki düğmeler OBS\x27teki mikrofonu ve masaüstü sesini susturur. OBS\x27te WebSocket sunucusu açık olmalı: Ayarlar → OBS. En az 3×2 önerilir.'));
    },

    timer(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Zamanlayıcı'));
      body.appendChild(textField(props, 'label', 'Başlık', 'Boşsa moda göre "Zamanlayıcı" / "Kronometre"'));
      body.appendChild(segField(props, 'mode', 'Açılışta', [['timer', 'Zamanlayıcı'], ['stopwatch', 'Kronometre']], 'timer'));
      body.appendChild(h('label', { class: 'ad-field' }, h('span', null, 'Hazır süreler (dakika)'),
        h('input', {
          type: 'text', value: (props.presets || [1, 5, 10, 25]).join(', '),
          oninput: (e) => {
            const list = e.target.value.split(',').map((x) => Number(x.trim())).filter((x) => x > 0 && x <= 1440).slice(0, 6);
            setProp(props, 'presets', list.length && list.join(',') !== '1,5,10,25' ? list : null);
          }
        }), h('small', null, 'Virgülle ayır, en çok 6 (ör. 3, 15, 45). Dokununca o süreyle başlar.')));
      body.appendChild(colorField(props, 'color', 'Renk', '#f5c542'));
      body.appendChild(h('small', { class: 'ad-help' }, 'Tablette çalışır; süre bitince kart yanıp söner ve tablet ses çıkarır. Sayfa yenilense de kaldığı yerden devam eder.'));
    },

    mixer(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Ses karıştırıcı'));
      body.appendChild(textField(props, 'label', 'Başlık'));
      body.appendChild(checkField(props, 'master', '"Genel" kanalını göster (bilgisayarın tüm sesi)'));
      body.appendChild(h('small', { class: 'ad-help' }, 'Windows ses karıştırıcısındaki her program için bir kanal: kaydırıcıyla sesini, altındaki düğmeyle sessizini ayarla. Yeşil nokta o an ses çıkaranı gösterir. Çok program varsa kanallar yana kayar. En az 3×2 önerilir.'));
    },

    processes(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'İşlemler'));
      body.appendChild(textField(props, 'label', 'Başlık'));
      body.appendChild(segField(props, 'sort', 'Sıralama', [['cpu', 'CPU'], ['ram', 'RAM'], ['gpu', 'GPU']], 'cpu'));
      body.appendChild(segField(props, 'columns', 'Görünüm', [['1', 'Tek sütun'], ['2', 'Çift sütun']], '1'));
      body.appendChild(h('small', { class: 'ad-help' }, 'Değerler programın tüm işlemlerinin toplamıdır (ör. Chrome\x27un bütün sekmeleri). Panelde CPU / RAM / GPU kutusuna dokununca sıralama, başlıktaki "1 sütun / 2 sütun" düğmesiyle görünüm değişir (çift sütunda iki kat program sığar). Satıra dokununca "Görevi sonlandır" sorulur. Gizlenecek programlar ve sonlandırma izni: Ayarlar → İşlemler.'));
    },

    label(body, def, props) {
      body.appendChild(h('div', { class: 'ad-section-title' }, 'Yazı'));
      body.appendChild(textField(props, 'text', 'Metin'));
      body.appendChild(segField(props, 'size', 'Boyut', [['s', 'Küçük'], ['m', 'Orta'], ['l', 'Büyük']], 'm'));
      body.appendChild(segField(props, 'align', 'Hizalama', [['left', 'Sol'], ['center', 'Orta'], ['right', 'Sağ']], 'left'));
      body.appendChild(colorField(props, 'color', 'Renk', '#eef2f8'));
    }
  };

  /**
   * Katalogdan sensör seçici. Seçilen sensör donanım ADI + tip + sensör adı ile kaydedilir:
   * kimlik (/amdcpu/0/...) PC'den PC'ye değişir, ad değişmez.
   */
  function sensorPicker(props, key, compact) {
    const catalog = store.catalog;
    if (!catalog) return h('p', { class: 'ad-help' }, 'Sensör listesi sunucudan bekleniyor…');
    const sel = h('select');
    sel.appendChild(h('option', { value: '' }, '— Sensör seç —'));
    const byHw = new Map();
    for (const s of catalog.sensors) {
      if (!byHw.has(s.hw)) byHw.set(s.hw, []);
      byHw.get(s.hw).push(s);
    }
    for (const hw of catalog.hardware) {
      const list = byHw.get(hw.id);
      if (!list) continue;
      const group = h('optgroup', { label: hw.name });
      for (const s of list) group.appendChild(h('option', { value: s.id }, `${s.type} · ${s.name}`));
      sel.appendChild(group);
    }
    const index = store.resolve(props[key]);
    sel.value = index >= 0 ? catalog.sensors[index].id : '';
    sel.addEventListener('change', () => {
      const s = catalog.sensors.find((x) => x.id === sel.value);
      if (!s) return;
      const hw = store.hardwareById[s.hw] || {};
      props[key] = { hwName: [hw.name], type: s.type, name: [s.name] };
      scheduleRebuild();
    });
    const note = index < 0 && props[key] ? h('small', { style: 'color:#ff8a4c' }, 'Bu PC\'de karşılığı bulunamadı') : null;
    return h('label', { class: 'ad-field' }, compact ? null : h('span', null, 'Kaynak'), sel, note);
  }

  // ================================================================ ayarlar merkezi

  /** Bilinen bölümler: başlık, açıklama, alanlar [etiket, yardım, tür]. restart: modül yeniden başlatma ister. */
  const SETTINGS_META = {
    weather: {
      group: 'general', icon: 'sun', advanced: ['latitude', 'longitude', 'refreshMinutes'],
      title: 'Hava durumu', desc: 'Saat widget\'ında gösterilir (Open-Meteo, anahtar gerekmez). Kaydedince hemen güncellenir.',
      fields: {
        enabled: ['Hava durumu açık'],
        location: ['Konum', 'İlçe veya şehir, ör. Kadıköy'],
        latitude: ['Enlem', 'İsteğe bağlı; boylamla birlikte', 'number-null'],
        longitude: ['Boylam', 'İsteğe bağlı; enlemle birlikte', 'number-null'],
        refreshMinutes: ['Yenileme (dakika)', 'En az 5']
      }
    },
    security: {
      group: 'general', icon: 'shield',
      title: 'Güvenlik', desc: 'Kaydedince hemen uygulanır.',
      fields: {
        requirePairing: ['Komutlar için eşleştirme şart', 'Kapatırsan ağdaki herkes bu PC\'yi kontrol edebilir'],
        allowGuestView: ['Eşleşmemiş cihazlar izleyebilir', 'Sensör ve medya bilgisini görür, komut gönderemez']
      }
    },
    network: {
      group: 'general', icon: 'wifi',
      title: 'Ağ', desc: 'Tablet ve telefonların bu bilgisayara ulaşması için.',
      fields: {
        firewall: ['Güvenlik duvarı iznini kendiliğinden ekle', 'Yalnız aynı ağdaki cihazlar; açılışta denetlenir'],
        name: ['Yerel ağ adı', 'Tablette http://<ad>.local yazılır. Ağda iki DeckOS varsa farklı ad verin; boş = kapalı']
      }
    },
    discord: {
      // Eski sürümlerden kalan bölüm: artık ayar gerekmiyor.
      hidden: true,
      title: 'Discord', desc: 'Ayar gerekmez. Tabletteki Discord Sessiz / Sağır butonları açık Discord\x27un kendi düğmelerine basar ve durumu Discord\x27dan okur; Discord simge durumunda ya da tepsideyken de çalışır.',
      skip: ['muteHotkey', 'deafenHotkey'],
      extra: () => {}
    },
    obs: {
      group: 'widgets', icon: 'video', advanced: ['host', 'port'],
      title: 'OBS', desc: 'OBS widget\x27ı ve OBS butonları için. OBS\x27te Araçlar → WebSocket Sunucu Ayarları\x27ndan "WebSocket sunucusunu etkinleştir" açık olmalı. OBS bu bilgisayardaysa şifre ve port OBS\x27in kendi ayarından okunur; başka ayar gerekmez.',
      fields: {
        enabled: ['OBS denetimini aç'],
        password: ['Şifre', 'Boş bırak: OBS\x27in kendi ayarındaki şifre kullanılır', 'password'],
        host: ['Adres', 'OBS başka bir bilgisayardaysa onun IP adresi'],
        port: ['Port', '0 = OBS\x27in ayarındaki port (genelde 4455)', 'number']
      }
    },
    shortcuts: { group: 'widgets', icon: 'link', title: 'Kısayollar', desc: 'Butonların çalıştırabileceği programlar, siteler ve tuş kombinasyonları. Kaydedince hemen kullanılabilir.' },
    fans: {
      group: 'hardware', icon: 'fan', advanced: ['shutdownPercent', 'showIdleHeaders'],
      title: 'Fanlar', desc: 'Anakart, ekran kartı ve Lian Li fanları. Kaydedince hemen uygulanır.',
      skip: ['names'],
      extra: (card, section) => card.appendChild(fanNamesEditor(section)),
      fields: {
        enabled: ['Fan kontrolü açık'],
        failsafeTemperature: ['CPU güvenlik ısısı (°C)', 'Bu ısıda elle ayarlı fanlar %100\'e çıkar'],
        failsafeRelease: ['CPU güvenlik bırakma (°C)', 'Bu ısının altında eski ayara döner'],
        minPercent: ['Kasa fanı en az (%)'],
        cpuMinPercent: ['CPU fanı en az (%)'],
        pumpMinPercent: ['Pompa en az (%)'],
        gpuMinPercent: ['Ekran kartı fanı en az (%)'],
        gpuFailsafeTemperature: ['GPU güvenlik ısısı (°C)'],
        gpuFailsafeRelease: ['GPU güvenlik bırakma (°C)'],
        shutdownPercent: ['Kapanışta bırakılacak hız (%)', 'BIOS\'a geri verilemeyen fanlar için'],
        showIdleHeaders: ['Boş fan başlıklarını da göster']
      }
    },
    games: {
      group: 'widgets', icon: 'gamepad', advanced: ['custom'], skip: ['images'],
      extra: (card, section) => card.appendChild(gameImagesEditor(section)),
      title: 'Oyunlar', desc: 'Oyunlar widget\x27ında görünen oyunlar. Steam afişleri bilgisayardaki Steam önbelleğinden gelir; istediğin oyuna kendi resmini koyabilirsin. Kaydedince hemen uygulanır.',
      fields: {
        steam: ['Steam oyunlarını otomatik bul'],
        riot: ['Riot oyunlarını otomatik bul', 'League of Legends, Valorant, TFT'],
        hidden: ['Gizlenecek oyunlar', 'Adın bir parçası yeter, virgülle ayır (ör. Playtest, ROB RUN)', 'list'],
        custom: ['Elle eklenenler', '[{"name": "Oyun", "target": "C:\\...\\oyun.exe", "image": "/icons/…"}]', 'json']
      }
    },
    processes: {
      group: 'widgets', icon: 'cpu',
      title: 'İşlemler', desc: 'İşlemler widget\x27ında görünen programlar. Arka plandaki Windows hizmetleri zaten gösterilmez. Kaydedince hemen uygulanır.',
      fields: {
        allowKill: ['Görevi sonlandırmaya izin ver', 'Satıra dokununca onay sorulur, onaylanınca programın tüm işlemleri kapanır'],
        hidden: ['Gizlenecek programlar', 'Exe adı ya da adın bir parçası, virgülle ayır (ör. Steam, Discord)', 'list']
      }
    },
    lianli: {
      group: 'hardware', icon: 'fan',
      title: 'Lian Li fanları', desc: 'Kablosuz Lian Li fanlarını L-Connect yerine DeckOS yönetir. Lian Li fanın yoksa kapat. Kaydedince hemen uygulanır.',
      fields: {
        enabled: ['Lian Li kontrolü açık'],
        takeOver: ['L-Connect alıcıyı tutuyorsa kapat', 'USB alıcısını aynı anda tek program kullanabilir'],
        defaultSource: ['Yeni grupların izleyeceği ısı', 'Fanlar hangi ısı yükselince hızlansın', 'select', [['cpu', 'İşlemci (CPU)'], ['gpu', 'Ekran kartı (GPU)'], ['both', 'İkisinin yükseği']]],
        lcdBrightness: ['LCD ekran parlaklığı (%)', '0 = LCD ekranlar kapalı, 100 = tam parlak']
      }
    },
    rgb: {
      group: 'hardware', icon: 'sparkle', advanced: ['openRgbPath', 'zoneSizes', 'defaultZoneLeds', 'conflictingApps'],
      title: 'Işıklar (OpenRGB)', desc: 'RGB cihazları OpenRGB üzerinden yönetilir. Cihaz seçimi kaydedince hemen uygulanır.',
      skip: ['excludeDevices'],
      extra: (card, section) => card.appendChild(lightDevicesEditor(section)),
      fields: {
        enabled: ['Işık kontrolü açık'],
        autoStart: ['OpenRGB\'yi otomatik başlat'],
        openRgbPath: ['OpenRGB.exe yolu', 'Boşsa otomatik bulunur', 'text-null'],
        excludeDevices: ['Dokunulmayacak cihazlar', 'Virgülle ayır, ör. G502, G512', 'list'],
        zoneSizes: ['Anakart ARGB LED sayıları', 'ör. {"JARGB 1": 40, "JAF": 24} — çıkışa bağlı şerit/fanın LED sayısı', 'json'],
        defaultZoneLeds: ['Varsayılan ARGB LED sayısı', 'Ayarlanmamış (0 LED) çıkışlara yazılır; 0 = dokunma'],
        stopConflictingApps: ['Işıkları ezen programları kapat', 'MSI Mystic Light ve Logitech G HUB, sunucu çalıştıkça kapatılır'],
        conflictingApps: ['Kapatılacak programlar', 'Süreç adları, virgülle ayır', 'list']
      }
    },
    update: {
      group: 'general', icon: 'download', advanced: ['repository', 'intervalHours'],
      title: 'Güncelleme', desc: 'Yeni sürümler GitHub\'dan denetlenir. Kurulu sürümde indirilip sessizce kurulur; DeckOS birkaç saniye içinde yeniden açılır.',
      fields: {
        check: ['Güncellemeleri denetle', '6 saatte bir'],
        autoInstall: ['Kendiliğinden kur', 'Kapalıysa yalnız bildirir; simgeden "Güncelle" ile kurulur'],
        repository: ['GitHub deposu'],
        intervalHours: ['Denetleme aralığı (saat)']
      }
    },
    takeover: {
      group: 'hardware', icon: 'power', advanced: ['services', 'processes'],
      title: 'Üretici yazılımları', desc: 'MSI Center, Mystic Light, G HUB, L-Connect gibi programlar ışıkları ve fanları geri ezer. DeckOS açıkken durdurulur, saatin yanındaki simgeden "Kapat" deyince geri açılır. Kaydedince hemen uygulanır.',
      fields: {
        enabled: ['DeckOS açıkken durdur'],
        restoreOnExit: ['DeckOS kapanınca geri aç', 'Windows kapanırken açılmaz; açılışta kendileri başlar'],
        services: ['Servisler', 'services.msc\'deki hizmet adı, virgülle ayır', 'list'],
        processes: ['Programlar', 'Süreç adı (.exe\'siz), virgülle ayır', 'list']
      }
    },
    ai: {
      group: 'widgets', icon: 'bolt', advanced: ['claudeDir', 'codexDir', 'refreshSeconds'],
      title: 'AI kota', desc: 'Claude Code ve Codex kullanım bilgisi.', restart: true,
      fields: {
        claudeDir: ['Claude klasörü'],
        codexDir: ['Codex klasörü'],
        claudeBlockTokenLimit: ['Claude 5 saatlik token bütçesi', 'Boş = yüzde gösterilmez', 'number-null'],
        refreshSeconds: ['Yenileme (saniye)']
      }
    }
  };

  const SETTINGS_GROUPS = [['general', 'Genel'], ['widgets', 'Butonlar ve widget\'lar'], ['hardware', 'Donanım'], ['other', 'Diğer']];

  function settingsDirty() { updateSaveBar(); }

  async function saveSettings() {
    try {
      await api('PUT', '/settings', settings);
      const before = JSON.parse(settingsSaved);
      settingsSaved = JSON.stringify(settings);
      updateSaveBar();
      const restart = Object.keys(SETTINGS_META).filter((k) => SETTINGS_META[k].restart
        && JSON.stringify(before[k]) !== JSON.stringify(settings[k]));
      toast(restart.length
        ? 'Kaydedildi · ' + restart.map((k) => SETTINGS_META[k].title).join(', ') + ' için sunucuyu yeniden başlat'
        : 'Kaydedildi', 'ok');
      if (selectedId) renderInspector();
    } catch (e) {
      toast('Kaydedilemedi: ' + e.message, 'err');
    }
  }

  /**
   * Ayarlar: solda gruplu bölüm menüsü ve arama, sağda kartlar. Teknik alanlar ve ham JSON
   * her kartın altındaki kapalı "Gelişmiş" kısmında durur.
   */
  async function renderSettings() {
    const box = $('#settings-form');
    const nav = $('#settings-nav');
    if (!settings) {
      box.textContent = 'Yükleniyor…';
      try { await loadSettings(); } catch (e) { box.textContent = 'Ayarlar okunamadı: ' + e.message; return; }
    }
    const scroller = $('#settings-scroll');
    const keepScroll = scroller.scrollTop;
    box.innerHTML = '';
    nav.innerHTML = '';
    const keys = Object.keys(settings).filter((k) => !(SETTINGS_META[k] && SETTINGS_META[k].hidden));
    for (const [group, groupTitle] of SETTINGS_GROUPS) {
      const inGroup = [...Object.keys(SETTINGS_META), ...keys.filter((k) => !(k in SETTINGS_META))]
        .filter((k) => keys.includes(k) && ((SETTINGS_META[k] && SETTINGS_META[k].group) || 'other') === group);
      if (!inGroup.length) continue;
      nav.appendChild(h('div', { class: 'ad-set-group', 'data-group': group }, groupTitle));
      box.appendChild(h('h4', { class: 'ad-set-group-title', 'data-group': group }, groupTitle));
      for (const key of inGroup) {
        const meta = SETTINGS_META[key] || { title: key, fields: {} };
        nav.appendChild(h('button', {
          class: 'ad-set-link', 'data-key': key, 'data-group': group,
          onclick: (e) => {
            const card = $('#set-' + key);
            if (!card) return;
            scroller.scrollTo({ top: card.offsetTop - 16, behavior: 'smooth' });
            for (const link of document.querySelectorAll('.ad-set-link')) link.classList.toggle('is-active', link === e.currentTarget);
          }
        }, h('span', { class: 'ad-set-icon', html: PC.icons.ui(meta.icon || 'settings') || '' }), meta.title));
        box.appendChild(settingsCard(key, meta, group));
      }
    }
    scroller.scrollTop = keepScroll;
    filterSettings();
    spySettings();
    updateSaveBar();
  }

  function settingsCard(key, meta, group) {
    const card = h('section', { class: 'ad-card ad-set-card', id: 'set-' + key, 'data-group': group },
      h('h3', null, meta.title),
      h('p', null, (meta.desc || '') + (meta.restart ? ' Değişiklik sunucu yeniden başlayınca uygulanır.' : '')));
    const value = settings[key];
    const isObject = value && typeof value === 'object' && !Array.isArray(value);
    const advanced = meta.advanced || [];
    if (key === 'shortcuts') card.appendChild(shortcutsEditor());
    else if (isObject) card.appendChild(sectionFields(value, meta.fields || {}, [...(meta.skip || []), ...advanced]));
    if (meta.extra) meta.extra(card, value);

    // Gelişmiş: teknik alanlar + ham JSON. Kapalı başlar; çoğu kullanıcı hiç açmaz.
    const adv = h('details', { class: 'ad-adv' }, h('summary', null, 'Gelişmiş'));
    if (isObject && advanced.some((k) => k in value)) {
      const only = Object.keys(value).filter((k) => !advanced.includes(k));
      adv.appendChild(sectionFields(value, meta.fields || {}, only));
    }
    if (!meta.extra || key === 'shortcuts') {
      const raw = rawJson(settings, key);
      adv.appendChild(h('div', { class: 'ad-field' }, h('span', null, 'Ham ayar (JSON)'), raw,
        h('small', null, 'Yalnız ne yaptığını biliyorsan düzenle. Kutudan çıkınca uygulanır.')));
      adv.addEventListener('toggle', () => { if (adv.open) raw.value = JSON.stringify(settings[key], null, 2); });
    }
    if (adv.childNodes.length > 1) card.appendChild(adv);
    return card;
  }

  /** Arama: başlık, açıklama ve alan adlarında geçen kelimeye göre kartları süzer. */
  function filterSettings() {
    const q = $('#settings-search').value.trim().toLocaleLowerCase('tr');
    let any = false;
    const groupsShown = new Set();
    for (const card of document.querySelectorAll('.ad-set-card')) {
      const show = !q || card.textContent.toLocaleLowerCase('tr').includes(q);
      card.hidden = !show;
      const link = document.querySelector(`.ad-set-link[data-key="${card.id.slice(4)}"]`);
      if (link) link.hidden = !show;
      if (show) { any = true; groupsShown.add(card.dataset.group); }
    }
    for (const el of document.querySelectorAll('.ad-set-group, .ad-set-group-title')) el.hidden = !groupsShown.has(el.dataset.group);
    $('#settings-none').hidden = any;
  }

  $('#settings-search').addEventListener('input', filterSettings);

  /** Kaydırdıkça menüde o an görünen bölümü vurgula. */
  let spyBound = false;
  function spySettings() {
    const scroller = $('#settings-scroll');
    const update = () => {
      let current = null;
      for (const card of document.querySelectorAll('.ad-set-card')) {
        if (card.hidden) continue;
        if (card.offsetTop - scroller.scrollTop <= 80) current = card.id.slice(4);
        else if (!current) current = card.id.slice(4);
      }
      if (scroller.scrollTop + scroller.clientHeight >= scroller.scrollHeight - 4) {
        const visible = [...document.querySelectorAll('.ad-set-card')].filter((c) => !c.hidden);
        if (visible.length) current = visible[visible.length - 1].id.slice(4);
      }
      for (const link of document.querySelectorAll('.ad-set-link')) link.classList.toggle('is-active', link.dataset.key === current);
    };
    if (!spyBound) { scroller.addEventListener('scroll', update, { passive: true }); spyBound = true; }
    update();
  }

  function sectionFields(obj, fields, skip = []) {
    const grid2 = h('div', { class: 'ad-grid2' });
    const keys = [...Object.keys(fields).filter((k) => k in obj), ...Object.keys(obj).filter((k) => !(k in fields))]
      .filter((k) => !skip.includes(k));
    for (const k of keys) {
      const [label, help, kindHint, options] = fields[k] || [k];
      const value = obj[k];
      const kind = kindHint || (typeof value === 'boolean' ? 'bool' : typeof value === 'number' ? 'number'
        : typeof value === 'string' ? 'text' : value === null ? 'text-null'
          : Array.isArray(value) && value.every((v) => typeof v !== 'object') ? 'list' : 'json');
      grid2.appendChild(settingInput(obj, k, label, help, kind, options));
    }
    return grid2;
  }

  function settingInput(obj, k, label, help, kind, options) {
    const changed = () => settingsDirty();
    if (kind === 'bool') {
      return h('label', { class: 'ad-check', style: 'margin:6px 0 14px' },
        h('input', { type: 'checkbox', checked: obj[k], onchange: (e) => { obj[k] = e.target.checked; changed(); } }),
        h('span', null, label, help ? h('small', { class: 'ad-help', style: 'margin-top:2px' }, help) : null));
    }
    let input;
    if (kind === 'select') {
      input = h('select', { onchange: (e) => { obj[k] = e.target.value; changed(); } },
        options.map(([v, text]) => h('option', { value: v }, text)));
      input.value = obj[k];
    } else if (kind === 'number' || kind === 'number-null') {
      input = h('input', {
        type: 'number', value: obj[k] ?? '', step: 'any',
        oninput: (e) => { obj[k] = e.target.value === '' ? (kind === 'number' ? 0 : null) : Number(e.target.value); changed(); }
      });
    } else if (kind === 'password') {
      input = h('input', {
        type: 'password', value: obj[k] ?? '', autocomplete: 'new-password',
        oninput: (e) => { obj[k] = e.target.value; changed(); }
      });
    } else if (kind === 'list') {
      input = h('input', {
        type: 'text', value: (obj[k] || []).join(', '),
        oninput: (e) => { obj[k] = e.target.value.split(',').map((s) => s.trim()).filter(Boolean); changed(); }
      });
    } else if (kind === 'json') {
      input = h('textarea', { spellcheck: 'false', style: 'min-height:80px' });
      input.value = JSON.stringify(obj[k], null, 2);
      input.addEventListener('change', () => {
        try { obj[k] = JSON.parse(input.value); changed(); } catch { toast(label + ': geçersiz JSON', 'err'); }
      });
    } else {
      input = h('input', {
        type: 'text', value: obj[k] ?? '',
        oninput: (e) => { obj[k] = kind === 'text-null' && e.target.value.trim() === '' ? null : e.target.value; changed(); }
      });
    }
    return h('label', { class: 'ad-field' }, h('span', null, label), input, help ? h('small', null, help) : null);
  }

  /**
   * Oyun afişleri: bulunan her oyun için küçük resim + "Resim seç" / "Kaldır".
   * Seçilen resim /icons'a yüklenir ve settings.json → games.images[oyun kimliği] olarak saklanır.
   */
  function gameImagesEditor(section) {
    const wrap = h('div', null, h('div', { class: 'ad-section-title', style: 'margin-top:18px' }, 'Oyun resimleri'),
      h('p', { class: 'ad-help', style: 'margin:-4px 0 10px' }, 'Afişi görünmeyen ya da beğenmediğin oyuna kendi resmini koy. Dikey (2:3) resimler en iyi görünür.'));
    const body = h('div', { class: 'ad-game-list' }, h('p', { class: 'ad-help' }, 'Oyun listesi yükleniyor…'));
    wrap.appendChild(body);
    const thumbOf = (game) => {
      const own = section.images && section.images[game.id];
      if (own) return own;
      // Kaydedilmiş özel resim kaldırıldıysa eski afiş ancak kaydedince geri gelir; o zamana kadar ikon.
      if (game.cover && (game.source === 'custom' || game.cover.indexOf('/icons/') !== 0)) return game.cover;
      return game.icon || null;
    };
    const row = (game) => {
      const thumb = thumbOf(game);
      const own = section.images && section.images[game.id];
      const el = h('div', { class: 'ad-game-row' },
        h('div', { class: 'ad-game-thumb' + (thumb && thumb === game.icon ? ' is-icon' : '') },
          thumb ? h('img', { src: thumb, alt: '' }) : h('span', null, game.name.charAt(0).toUpperCase())),
        h('div', { class: 'ad-game-info' },
          h('strong', null, game.name),
          h('small', null, own ? 'Kendi resmin' : game.cover ? 'Otomatik afiş' : game.icon ? 'Afiş yok, oyunun ikonu gösteriliyor' : 'Afiş yok')),
        h('button', {
          class: 'ad-btn', type: 'button',
          onclick: () => uploadIcon((url) => {
            section.images = section.images || {};
            section.images[game.id] = url;
            settingsDirty();
            el.replaceWith(row(game));
          })
        }, own ? 'Değiştir' : 'Resim seç'),
        own ? h('button', {
          class: 'ad-btn ad-btn-ghost', type: 'button', title: 'Otomatik afişe dön',
          onclick: () => { delete section.images[game.id]; settingsDirty(); el.replaceWith(row(game)); }
        }, 'Kaldır') : null);
      return el;
    };
    fetch('/api/topics/games').then((r) => r.json()).then((games) => {
      body.innerHTML = '';
      for (const game of games || []) body.appendChild(row(game));
      if (!(games || []).length) body.appendChild(h('p', { class: 'ad-help' }, 'Şu an listelenen oyun yok.'));
    }).catch(() => { body.innerHTML = ''; body.appendChild(h('p', { class: 'ad-help' }, 'Oyun listesi alınamadı.')); });
    return wrap;
  }

  /** Fan adları: her fan için bir kutu; boş bırakılan fan donanımın kendi adını kullanır. */
  function fanNamesEditor(section) {
    const GROUPS = { board: 'Anakart', gpu: 'Ekran kartı', lianli: 'Lian Li' };
    const wrap = h('div', null, h('div', { class: 'ad-section-title', style: 'margin-top:18px' }, 'Fan adları'));
    const body = h('div', { class: 'ad-grid2' }, h('p', { class: 'ad-help' }, 'Fan listesi yükleniyor…'));
    wrap.appendChild(body);
    fetch('/api/topics/fans').then((r) => r.json()).then((data) => {
      body.innerHTML = '';
      section.names = section.names || {};
      for (const fan of data.fans || []) {
        const original = fan.defaultName || fan.name;
        body.appendChild(h('label', { class: 'ad-field' },
          h('span', null, `${GROUPS[fan.group] || fan.group} · ${original}`),
          h('input', {
            type: 'text', value: section.names[fan.id] || '', placeholder: original,
            oninput: (e) => {
              const v = e.target.value.trim();
              if (v) section.names[fan.id] = v; else delete section.names[fan.id];
              settingsDirty();
            }
          })));
      }
      if (!(data.fans || []).length) body.appendChild(h('p', { class: 'ad-help' }, 'Şu an listelenen fan yok.'));
    }).catch(() => { body.innerHTML = ''; body.appendChild(h('p', { class: 'ad-help' }, 'Fan listesi alınamadı.')); });
    return wrap;
  }

  /**
   * Hangi ışıklı cihazı DeckOS yönetsin: işareti kaldırılan cihaz (ör. MSI kullanmayan biri için anakart)
   * Işıklar sayfasında görünmez ve ona hiç komut gitmez (settings.json → rgb.excludeDevices, tam ad).
   */
  function lightDevicesEditor(section) {
    const TYPES = { Dram: 'RAM', Gpu: 'Ekran kartı', Mouse: 'Fare', Keyboard: 'Klavye', Motherboard: 'Anakart', LedStrip: 'Şerit', Cooler: 'Soğutucu', Headset: 'Kulaklık' };
    const wrap = h('div', null, h('div', { class: 'ad-section-title', style: 'margin-top:18px' }, 'Yönetilen cihazlar'));
    const body = h('div', { class: 'ad-grid2' }, h('p', { class: 'ad-help' }, 'Cihaz listesi yükleniyor…'));
    wrap.appendChild(body);
    fetch('/api/topics/rgb').then((r) => r.json()).then((data) => {
      body.innerHTML = '';
      section.excludeDevices = section.excludeDevices || [];
      const all = [...(data.devices || []).map((d) => ({ name: d.name, type: d.type })),
        ...(data.hidden || []).map((name) => ({ name, type: null }))];
      for (const d of all) {
        body.appendChild(h('label', { class: 'ad-check' },
          h('input', {
            type: 'checkbox', checked: !section.excludeDevices.includes(d.name),
            onchange: (e) => {
              const list = section.excludeDevices.filter((x) => x !== d.name);
              if (!e.target.checked) list.push(d.name);
              section.excludeDevices = list;
              settingsDirty();
            }
          }),
          h('span', null, d.name, d.type ? h('small', { class: 'ad-help', style: 'margin-top:2px' }, TYPES[d.type] || d.type) : null)));
      }
      // Ada göre kısmi eşleşmeyle eklenmiş eski kayıtlar (ör. "G502") listede görünmez ama korunur.
      if (!all.length) body.appendChild(h('p', { class: 'ad-help' }, data.connected ? 'Işıklı cihaz bulunamadı.' : 'OpenRGB bağlı değil.'));
    }).catch(() => { body.innerHTML = ''; body.appendChild(h('p', { class: 'ad-help' }, 'Cihaz listesi alınamadı.')); });
    return wrap;
  }

  function rawJson(parent, key) {
    const area = h('textarea', { spellcheck: 'false' });
    area.value = JSON.stringify(parent[key], null, 2);
    area.addEventListener('change', () => {
      try { parent[key] = JSON.parse(area.value); renderSettings(); } catch { toast(key + ': geçersiz JSON', 'err'); }
    });
    return area;
  }

  const SHORTCUT_TYPES = [['app', 'Program'], ['uri', 'Uygulama bağlantısı'], ['url', 'Web sitesi'], ['keys', 'Tuş / makro'], ['text', 'Metin yaz']];
  const TARGET_HINT = {
    app: 'C:\\...\\program.exe ya da explorer.exe',
    uri: 'steam://open/main, spotify:',
    url: 'https://…',
    keys: 'Ctrl+Shift+Esc  ·  makro: ["Ctrl+C", {"delay":100}, "Ctrl+V"]',
    text: 'Yazılacak metin'
  };

  function shortcutsEditor() {
    settings.shortcuts = settings.shortcuts || [];
    const list = settings.shortcuts;
    const wrap = h('div');
    const table = h('table', { class: 'ad-table' },
      h('thead', null, h('tr', null,
        h('th', { style: 'width:44px' }, 'İkon'), h('th', null, 'Ad'), h('th', { style: 'width:150px' }, 'Tür'),
        h('th', null, 'Hedef / tuşlar'), h('th', { style: 'width:150px' }, 'Argüman'), h('th', { style: 'width:30px' }))));
    const tbody = h('tbody');
    table.appendChild(tbody);

    const valueKey = (s) => (s.type === 'keys' ? 'keys' : s.type === 'text' ? 'text' : 'target');

    list.forEach((s, i) => {
      const iconPreview = h('div', { class: 'ad-icon-preview', style: 'width:34px;height:34px;font-size:16px;cursor:pointer', title: 'İkon: ' + (s.icon || 'yok') });
      const paint = () => { const html = iconHtml(s.icon); if (html) iconPreview.innerHTML = html; else iconPreview.textContent = s.icon || '·'; };
      paint();
      iconPreview.addEventListener('click', async () => {
        const name = await askText('İkon adı (ör. ' + PC.icons.uiNames().slice(0, 6).join(', ') + '…) ya da emoji', s.icon || '');
        if (name === null) return;
        if (name.trim()) s.icon = name.trim(); else delete s.icon;
        paint();
        settingsDirty();
      });

      const vk = valueKey(s);
      const current = vk === 'keys' && typeof s.keys !== 'string' ? JSON.stringify(s.keys ?? '') : (s[vk] ?? '');
      const typeSel = h('select', {
        onchange: (e) => {
          const old = valueKey(s);
          const value = s[old];
          delete s.target; delete s.keys; delete s.text; delete s.args;
          s.type = e.target.value;
          s[valueKey(s)] = typeof value === 'string' ? value : '';
          settingsDirty();
          renderSettings();
        }
      });
      for (const [v, t] of SHORTCUT_TYPES) typeSel.appendChild(h('option', { value: v }, t));
      typeSel.value = s.type || 'app';

      tbody.appendChild(h('tr', null,
        h('td', null, iconPreview),
        h('td', null, h('input', { type: 'text', value: s.name || '', oninput: (e) => { s.name = e.target.value; settingsDirty(); } })),
        h('td', null, typeSel),
        h('td', null, h('input', {
          type: 'text', value: current, placeholder: TARGET_HINT[s.type] || '',
          oninput: (e) => {
            const v = e.target.value;
            if (vk === 'keys' && v.trim().startsWith('[')) {
              try { s.keys = JSON.parse(v); } catch { s.keys = v; }
            } else s[vk] = v;
            settingsDirty();
          }
        })),
        h('td', null, s.type === 'app'
          ? h('input', { type: 'text', value: s.args || '', placeholder: 'isteğe bağlı', oninput: (e) => { if (e.target.value) s.args = e.target.value; else delete s.args; settingsDirty(); } })
          : h('span', { class: 'ad-help' }, '—')),
        h('td', null, h('button', {
          class: 'ad-icon-btn', title: 'Sil',
          onclick: async () => {
            const used = layout && layout.pages.some((p) => p.widgets.some((w) => w.props && w.props.shortcut === s.id));
            if (!await askYes(`"${s.name || s.id}" silinsin mi?` + (used ? ' Bu kısayolu kullanan butonlar çalışmaz hâle gelir.' : ''))) return;
            list.splice(i, 1);
            settingsDirty();
            renderSettings();
          }
        }, '✕'))));
    });

    wrap.appendChild(table);
    wrap.appendChild(h('button', {
      class: 'ad-btn ad-btn-ghost', style: 'margin-top:10px',
      onclick: async () => {
        const name = await askText('Kısayolun adı', 'Yeni kısayol');
        if (!name || !name.trim()) return;
        list.push({ id: uniqueId(slug(name) || 'kisayol', list.map((s) => s.id)), name: name.trim(), icon: 'link', type: 'app', target: '' });
        settingsDirty();
        renderSettings();
      }
    }, '+ Kısayol ekle'));
    return wrap;
  }

  // ================================================================ cihazlar

  // ================================================================ bağlan

  async function loadConnect() {
    const urlsBox = $('#connect-urls');
    const statusBox = $('#connect-status');
    let info;
    try { info = await api('GET', '/info'); } catch (e) { urlsBox.textContent = 'Okunamadı: ' + e.message; return; }
    urlsBox.innerHTML = '';
    if (!info.urls.length && !info.nameUrl) {
      urlsBox.appendChild(h('div', { class: 'ad-connect-url is-none' }, 'Ağ bağlantısı yok'));
    }
    const urls = (info.nameUrl ? [info.nameUrl] : []).concat(info.urls);
    urls.forEach((url, i) => {
      const text = url.replace(/\/$/, '');
      const copy = h('button', { class: 'ad-btn ' + (i === 0 ? 'ad-btn-primary' : 'ad-btn-ghost') }, 'Kopyala');
      copy.addEventListener('click', async () => {
        try { await navigator.clipboard.writeText(text); toast('Adres kopyalandı', 'ok'); } catch { toast(text); }
      });
      urlsBox.appendChild(h('div', { class: 'ad-connect-url' + (i === 0 ? ' is-main' : '') },
        h('span', { class: 'ad-connect-addr' }, text), copy));
    });
    statusBox.innerHTML = '';
    const chip = (label, kind) => statusBox.appendChild(h('span', { class: 'ad-chip' + (kind ? ' is-' + kind : '') }, label));
    chip(info.clients ? 'Bağlı cihaz: ' + info.clients : 'Bağlı cihaz yok', info.clients ? 'ok' : '');
    chip(info.elevated ? 'Yönetici olarak çalışıyor' : 'Yönetici değil: sensörler eksik olabilir', info.elevated ? 'ok' : 'warn');
    const stopped = info.stopped.services + info.stopped.apps;
    if (stopped) chip('Durdurulan üretici yazılımı: ' + stopped + ' (kapanışta geri açılır)');
    chip('DeckOS ' + info.version);
  }

  // ================================================================ güncellemeler

  let update = null;
  let updating = false;

  async function refreshUpdate(check) {
    try { update = await api(check ? 'POST' : 'GET', check ? '/update/check' : '/update'); } catch (e) { if (check) toast(e.message, 'err'); }
    renderTopUpdate();
    return update;
  }

  // Üst çubuk: yeni sürüm varken her sekmede görünen "Güncelle" düğmesi.
  function renderTopUpdate() {
    const btn = $('#top-update');
    const show = !!(update && update.available && update.canInstall);
    btn.hidden = !show;
    $('#nav-update-dot').hidden = !(update && update.available);
    if (show && !updating) btn.textContent = 'Güncelle → ' + update.latest;
  }

  $('#top-update').addEventListener('click', () => { showView('updates'); installUpdate(); });

  async function loadUpdates() {
    renderUpdateHero();
    renderNotes();
    if (!update || !update.checkedAt) await refreshUpdate(true);
    renderUpdateHero();
    renderNotes();
  }

  function renderUpdateHero() {
    const box = $('#upd-hero');
    box.innerHTML = '';
    const u = update;
    if (!u) { box.appendChild(h('div', { class: 'ad-muted' }, 'Yükleniyor…')); return; }
    const info = h('div', { class: 'ad-upd-info' });
    const actions = h('div', { class: 'ad-upd-actions' });
    box.appendChild(info);
    box.appendChild(actions);

    if (updating) {
      info.appendChild(h('div', { class: 'ad-upd-kicker' }, 'Güncelleniyor'));
      info.appendChild(h('div', { class: 'ad-upd-title' }, 'DeckOS ' + u.latest + ' kuruluyor'));
      info.appendChild(h('p', { class: 'ad-upd-sub' }, u.mode === 'source'
        ? 'Kaynak güncelleniyor ve derleniyor. Bitince DeckOS kendiliğinden açılır, bu sayfa yenilenir (1-2 dakika).'
        : 'İndirilip doğrulandı, sessizce kuruluyor. DeckOS birkaç saniye içinde yeniden açılır, bu sayfa yenilenir.'));
      actions.appendChild(h('div', { class: 'ad-upd-spinner' }));
      return;
    }

    if (u.available) {
      info.appendChild(h('div', { class: 'ad-upd-kicker is-new' }, 'Yeni sürüm hazır'));
      info.appendChild(h('div', { class: 'ad-upd-title' }, 'DeckOS ' + u.latest));
      info.appendChild(h('p', { class: 'ad-upd-sub' }, 'Şu an ' + u.current + '. ' + (u.mode === 'source'
        ? 'Kaynaktan çalışıyor: güncelleme git pull + derleme ile yapılır.'
        : u.mode === 'installer' ? 'İndirilir, SHA-256 ile doğrulanır ve sessizce kurulur. Ayarlar ve düzen korunur.'
          : 'Bu kopya kendini güncelleyemiyor; kurulumu GitHub\'dan indirin.')));
      if (u.canInstall) {
        const go = h('button', { class: 'ad-btn ad-btn-primary ad-upd-go' }, 'Şimdi güncelle');
        go.addEventListener('click', installUpdate);
        actions.appendChild(go);
      } else if (u.releaseUrl) {
        actions.appendChild(h('a', { class: 'ad-btn ad-btn-primary ad-upd-go', href: u.releaseUrl, target: '_blank', rel: 'noopener' }, 'GitHub\'dan indir'));
      }
    } else {
      info.appendChild(h('div', { class: 'ad-upd-kicker' + (u.error ? ' is-err' : ' is-ok') }, u.error ? 'Denetlenemedi' : 'Güncel'));
      info.appendChild(h('div', { class: 'ad-upd-title' }, 'DeckOS ' + u.current));
      info.appendChild(h('p', { class: 'ad-upd-sub' }, u.error ? u.error
        : u.checkedAt ? 'Son denetim: ' + new Date(u.checkedAt).toLocaleString('tr-TR', { dateStyle: 'medium', timeStyle: 'short' }) : 'Henüz denetlenmedi'));
    }

    const check = h('button', { class: 'ad-btn ad-btn-ghost' }, 'Denetle');
    check.addEventListener('click', async () => {
      check.disabled = true; check.textContent = 'Denetleniyor…';
      await refreshUpdate(true);
      renderUpdateHero();
      renderNotes();
    });
    actions.appendChild(check);
  }

  function renderNotes() {
    const box = $('#upd-notes');
    box.innerHTML = '';
    const notes = (update && update.notes) || [];
    if (!notes.length) {
      box.appendChild(h('div', { class: 'ad-muted' }, update && update.checkedAt ? 'Sürüm notu bulunamadı.' : 'Sürüm notları GitHub\'dan alınıyor…'));
      return;
    }
    for (const n of notes) {
      const current = update && n.version === update.current;
      const title = n.title.replace(/^DeckOS\s*/i, '').replace(/^v?[\d.]+\s*[:·-]?\s*/, '');
      const head = h('div', { class: 'ad-note-head' },
        h('span', { class: 'ad-note-ver' }, n.version),
        title && title !== n.version ? h('span', { class: 'ad-note-title' }, title) : null,
        n.isNew ? h('span', { class: 'ad-chip is-new' }, 'Yeni') : null,
        current ? h('span', { class: 'ad-chip is-ok' }, 'Kurulu') : null,
        h('span', { class: 'ad-note-date' }, n.publishedAt ? new Date(n.publishedAt).toLocaleDateString('tr-TR', { dateStyle: 'medium' }) : ''),
        n.url ? h('a', { class: 'ad-note-link', href: n.url, target: '_blank', rel: 'noopener' }, 'GitHub ↗') : null);
      const body = h('div', { class: 'ad-note-body' });
      body.innerHTML = markdown(n.body);
      box.appendChild(h('article', { class: 'ad-note' + (n.isNew ? ' is-new' : '') + (current ? ' is-current' : '') }, head, body));
    }
  }

  // Sürüm notları için küçük Markdown: başlık, madde, kalın, kod, bağlantı. Önce HTML kaçırılır.
  function markdown(text) {
    const esc = (t) => t.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
    const inline = (t) => esc(t)
      .replace(/`([^`]+)`/g, '<code>$1</code>')
      .replace(/\*\*([^*]+)\*\*/g, '<b>$1</b>')
      .replace(/!\[([^\]]*)\]\((https:\/\/[^)\s]+)\)/g, '<img src="$2" alt="$1" loading="lazy">')
      .replace(/\[([^\]]+)\]\((https:\/\/[^)\s]+)\)/g, '<a href="$2" target="_blank" rel="noopener">$1</a>');
    const out = [];
    let list = false;
    for (const raw of (text || '').replace(/\r/g, '').split('\n')) {
      const line = raw.trim();
      const item = /^[-*]\s+(.*)$/.exec(line);
      if (item) {
        if (!list) { out.push('<ul>'); list = true; }
        out.push('<li>' + inline(item[1]) + '</li>');
        continue;
      }
      if (list && raw.startsWith('  ') && line) { out[out.length - 1] = out[out.length - 1].replace(/<\/li>$/, ' ' + inline(line) + '</li>'); continue; }
      if (list) { out.push('</ul>'); list = false; }
      const head = /^#{1,6}\s+(.*)$/.exec(line);
      if (head) out.push('<h4>' + inline(head[1]) + '</h4>');
      else if (line) out.push('<p>' + inline(line) + '</p>');
    }
    if (list) out.push('</ul>');
    return out.join('');
  }

  async function installUpdate() {
    if (updating || !update || !update.available) return;
    updating = true;
    const old = update.current;
    $('#top-update').disabled = true;
    $('#top-update').textContent = 'Güncelleniyor…';
    renderUpdateHero();
    try {
      await api('POST', '/update/install');
    } catch (e) {
      updating = false;
      $('#top-update').disabled = false;
      renderTopUpdate();
      renderUpdateHero();
      toast('Güncellenemedi: ' + e.message, 'err');
      return;
    }
    // Sunucu kapanıp yeni sürümle açılınca sayfayı yenile (en çok 5 dakika bekle).
    const started = Date.now();
    const poll = async () => {
      try {
        const r = await fetch('/api/health', { cache: 'no-store' });
        const health = await r.json();
        if (health.version && health.version !== old) { location.hash = 'updates'; location.reload(); return; }
      } catch { /* sunucu kapalı: bekle */ }
      if (Date.now() - started < 300000) setTimeout(poll, 3000);
      else { updating = false; renderUpdateHero(); toast('DeckOS yeniden açılmadı: günlük klasörüne bakın', 'err'); }
    };
    setTimeout(poll, 5000);
  }

  async function loadDevices() {
    const box = $('#device-list');
    box.textContent = 'Yükleniyor…';
    let devices;
    try { devices = await api('GET', '/devices'); } catch (e) { box.textContent = 'Okunamadı: ' + e.message; return; }
    box.innerHTML = '';
    if (!devices.length) {
      box.appendChild(h('p', { class: 'ad-muted' }, 'Henüz eşleştirilmiş cihaz yok. Tabletten paneli açıp bir komut dene: 6 haneli kod bu PC\'nin ekranında görünür.'));
      return;
    }
    const fmt = (t) => new Date(t).toLocaleString('tr-TR', { dateStyle: 'medium', timeStyle: 'short' });
    const table = h('table', { class: 'ad-table', style: 'max-width:980px' },
      h('thead', null, h('tr', null, h('th', null, 'Cihaz'), h('th', null, 'Son adres'), h('th', null, 'Son görülme'), h('th', null, 'Eşleşme'), h('th'))));
    const tbody = h('tbody');
    for (const d of devices) {
      tbody.appendChild(h('tr', { class: 'ad-device-row' },
        h('td', null, h('b', null, d.name)),
        h('td', null, d.lastRemote),
        h('td', null, fmt(d.lastSeen)),
        h('td', null, fmt(d.createdAt)),
        h('td', { style: 'text-align:right' }, h('button', {
          class: 'ad-btn ad-btn-danger',
          onclick: async () => {
            if (!await askYes(`"${d.name}" eşleştirmesi kaldırılsın mı? Cihaz yeniden kod isteyecek.`)) return;
            try { await api('DELETE', '/devices/' + d.id); toast('Eşleştirme kaldırıldı', 'ok'); loadDevices(); }
            catch (e) { toast('Kaldırılamadı: ' + e.message, 'err'); }
          }
        }, 'Eşleştirmeyi kaldır'))));
    }
    table.appendChild(tbody);
    box.appendChild(table);
  }

  // ================================================================ başlarken

  /**
   * İlk kurulum rehberi: tasarımcının üstünde üç adım. Cihaz eşleşip düzen bir kez kaydedilince
   * ya da kullanıcı kapatınca bir daha görünmez.
   */
  let pairedCount = null;

  async function loadWelcome() {
    try { pairedCount = (await api('GET', '/devices')).length; } catch { pairedCount = 0; }
    renderWelcome();
  }

  function renderWelcome() {
    const box = $('#welcome');
    let dismissed = false;
    let saved = false;
    try {
      dismissed = localStorage.getItem('pc.admin.welcome') === 'done';
      saved = localStorage.getItem('pc.admin.saved') === '1';
    } catch { /* yok say */ }
    const paired = pairedCount > 0;
    if (dismissed || pairedCount === null || (paired && saved)) {
      if (paired && saved) { try { localStorage.setItem('pc.admin.welcome', 'done'); } catch { /* yok say */ } }
      box.hidden = true;
      return;
    }
    const step = (n, done, title, text, action) => h('li', { class: 'ad-step' + (done ? ' is-done' : '') },
      h('span', { class: 'ad-step-num', html: done ? GLYPH.check : String(n) }),
      h('span', { class: 'ad-step-text' }, h('b', null, title), h('small', null, text)),
      action || null);
    box.innerHTML = '';
    box.appendChild(h('div', { class: 'ad-welcome-head' },
      h('div', null, h('h3', null, 'DeckOS\x27a hoş geldin'), h('p', null, 'Üç adımda tablet ya da telefonun hazır.')),
      h('button', {
        class: 'ad-icon-btn', title: 'Kapat', html: GLYPH.close,
        onclick: () => { try { localStorage.setItem('pc.admin.welcome', 'done'); } catch { /* yok say */ } box.hidden = true; }
      })));
    box.appendChild(h('ol', { class: 'ad-steps' },
      step(1, paired, 'Cihazı bağla', 'Tabletin tarayıcısına Bağlan sayfasındaki adresi yaz.',
        paired ? null : h('button', { class: 'ad-btn ad-btn-primary', onclick: () => showView('connect') }, 'Adresi göster')),
      step(2, paired, 'Eşleştir', 'Tablette bir butona bas; bu bilgisayarda çıkan 6 haneli kodu tablete yaz.'),
      step(3, saved, 'Paneli düzenle', 'Soldan widget ekle, sürükleyip yerleştir, alttaki Kaydet\x27e bas.')));
    box.hidden = false;
  }

  // ================================================================ başlat

  (async () => {
    try {
      await Promise.all([loadIcons(), loadSettings().catch(() => {}), loadLayout()]);
    } catch (e) {
      document.body.innerHTML = '';
      document.body.appendChild(h('div', { class: 'ad-insp-empty', style: 'margin:80px auto;max-width:520px' },
        h('h2', { style: 'margin-bottom:12px' }, 'Ayar ekranı açılamadı'), e.message));
      return;
    }
    let view = 'designer';
    try { view = localStorage.getItem('pc.admin.view') || 'designer'; } catch { /* yok say */ }
    // Tepsi menüsü "Tablet / telefon bağla": /admin/#connect
    const hash = location.hash.replace('#', '');
    if (document.getElementById('view-' + hash)) view = hash;
    showView(view);
    loadWelcome();
    refreshUpdate(false);
    setInterval(() => { if (!updating) refreshUpdate(false); }, 5 * 60 * 1000);
    window.addEventListener('hashchange', () => {
      const name = location.hash.replace('#', '');
      if (document.getElementById('view-' + name)) showView(name);
    });
  })();
})();
