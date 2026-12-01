/*
 * Işıklar kartı (OpenRGB): cihaz bazında aç/kapat, renk, parlaklık, efekt. ES5.
 *
 * Solda cihaz listesi ("Tümü" + her cihaz: ikon, ad, o anki renk, aç/kapat anahtarı).
 * Sağda seçili hedefin ayarları. Hedef "Tümü" ise komutlar tüm cihazlara, bir cihaz seçiliyse
 * yalnız ona gider ("device" alanı). Dar kartta (dikey ekran) liste üstte, ayarlar altta.
 */
(function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var h = PC.widgets.helpers;

  var TARGET_KEY = 'pc.rgbTarget';
  var SWATCHES = ['#ffffff', '#ff3b30', '#ff8a00', '#ffd400', '#34c759', '#00d4ff', '#2f6bff', '#8e44ff', '#ff2d95', '#ffb38a'];

  var TYPES = {
    Dram: ['RAM', 'ram'],
    Gpu: ['Ekran kartı', 'gpu'],
    Mouse: ['Fare', 'mouse'],
    Keyboard: ['Klavye', 'keyboard'],
    Motherboard: ['Anakart', 'board'],
    Ledstrip: ['Şerit', 'link'],
    Cooler: ['Soğutucu', 'activity'],
    Fan: ['Fan', 'fan']
  };

  // OpenRGB mod adları → Türkçe. Listede olmayan ad olduğu gibi gösterilir.
  var EFFECT_NAMES = {
    'static': 'Sabit', 'Breathing': 'Nefes', 'Breath': 'Nefes', 'Spectrum Cycle': 'Spektrum', 'Spectrum': 'Spektrum',
    'Rainbow Wave': 'Gökkuşağı dalgası', 'Rainbow': 'Gökkuşağı', 'Color Cycle': 'Renk geçişi',
    'Color Wave': 'Renk dalgası', 'Wave': 'Dalga', 'Star': 'Yıldız', 'Color Stack': 'Renk yığını',
    'Ripple': 'Dalgalanma', 'Flashing': 'Yanıp sönme', 'Pulse': 'Nabız', 'Color Pulse': 'Renk nabzı',
    'Strobe': 'Flaş', 'Comet': 'Kuyruklu yıldız', 'Marquee': 'Kayan ışık', 'Twinkle': 'Pırıltı', 'Rain': 'Yağmur',
    'Fire': 'Ateş', 'Reactive': 'Tepkili', 'Chase': 'Kovalamaca', 'Gradient': 'Geçiş', 'Dynamic': 'Dinamik',
    'Firework': 'Havai fişek', 'Flame': 'Alev', 'Fury': 'Fury', 'Prism': 'Prizma', 'Rhythm': 'Ritim',
    'Slide': 'Kayma', 'Slither': 'Yılan', 'Teleport': 'Işınlanma', 'Twilight': 'Alacakaranlık',
    'Voltage': 'Voltaj', 'Wind': 'Rüzgâr',
    // Yazılım efektleri (sunucu çizer; anakart ARGB gibi kendi efekti olmayan cihazlarda da çalışır).
    'sw:breathing': 'Nefes ✦', 'sw:spectrum': 'Spektrum ✦', 'sw:rainbow': 'Gökkuşağı ✦', 'sw:wave': 'Dalga ✦'
  };

  function effectName(name) { return EFFECT_NAMES[name] || name; }

  function typeInfo(type) { return TYPES[type] || [type, 'layers']; }

  /** Ton (0–360) → "#rrggbb" (tam doygun, orta parlaklık). */
  function hueToHex(hue) {
    var h6 = (hue % 360) / 60;
    var x = Math.round(255 * (1 - Math.abs(h6 % 2 - 1)));
    var rgb = h6 < 1 ? [255, x, 0] : h6 < 2 ? [x, 255, 0] : h6 < 3 ? [0, 255, x]
      : h6 < 4 ? [0, x, 255] : h6 < 5 ? [x, 0, 255] : [255, 0, x];
    var out = '#';
    for (var i = 0; i < 3; i++) { out += (rgb[i] < 16 ? '0' : '') + rgb[i].toString(16); }
    return out;
  }

  /** "G512 RGB MECHANICAL GAMING KEYBOARD" gibi uzun adları kısalt. */
  function shortModel(name) {
    return name.replace(/\s*(RGB\s+)?MECHANICAL GAMING KEYBOARD/i, '').replace(/\s+DRAM$/i, '')
      .replace(/^EVGA GeForce /i, '').replace(/^NVIDIA GeForce /i, '').replace(/^Lian Li /, '');
  }

  PC.widgets.register('rgb', function (ctx) {
    var store = ctx.store;
    var conn = ctx.conn;
    var root = h.card(ctx, 'w-rgb2');
    var parts = h.header(root, '#ffffff');
    util.setText(parts.label, ctx.props.label || 'Işıklar');
    var sub = el('span', 'w-sub', parts.head);
    var alert = el('div', 'w-fans-alert', root);

    var body = el('div', 'w-rgb2-body', root);
    // Cihaz listesi ve ayarlar sığmazsa dokunarak kaydırılır (app.js "is-scroll" içindeki kaydırmaya izin verir).
    var listCol = el('div', 'w-rgb2-list is-scroll', body);
    var ctrlCol = el('div', 'w-rgb2-controls is-scroll', body);

    // ---- sağ: seçili hedefin ayarları
    var targetHead = el('div', 'w-rgb2-target', ctrlCol);
    var power = el('div', 'w-rgb-power-btn', targetHead);
    h.setIcon(power, 'power');
    var targetText = el('div', 'w-rgb-power-text', targetHead);
    var targetTitle = el('div', 'w-rgb-power-title', targetText);
    var targetSub = el('div', 'w-rgb-power-sub', targetText);

    el('div', 'w-fans-group', ctrlCol, 'Renk');
    var swatchBox = el('div', 'w-rgb-swatches', ctrlCol);
    var swatches = [];
    for (var i = 0; i < SWATCHES.length; i++) {
      (function (hex) {
        var sw = el('div', 'w-rgb-swatch', swatchBox);
        sw.style.backgroundColor = hex;
        swatches.push({ el: sw, hex: hex });
        util.onTap(sw, function () { command('rgb.color', { hex: hex }); });
      })(SWATCHES[i]);
    }
    var hueTrack = el('div', 'w-rgb-hue', ctrlCol);
    var hueKnob = el('div', 'w-fan-knob', hueTrack);

    var brightHead = el('div', 'w-fans-group w-rgb-row-head', ctrlCol, 'Parlaklık');
    var brightValue = el('span', 'w-rgb-value', brightHead);
    var brightTrack = el('div', 'w-fan-track w-rgb-bright', ctrlCol);
    var brightFill = el('div', 'w-fan-fill', brightTrack);
    var brightKnob = el('div', 'w-fan-knob', brightTrack);

    el('div', 'w-fans-group', ctrlCol, 'Efekt');
    var effectBox = el('div', 'w-rgb-effects', ctrlCol);
    var effectNote = el('div', 'w-note', ctrlCol);

    // Yazılım efektlerinin (✦) hızı: tüm cihazlarda birlikte (senkron kalsınlar diye).
    el('div', 'w-fans-group', ctrlCol, 'Efekt hızı');
    var speedBox = el('div', 'w-rgb-effects', ctrlCol);
    var SPEEDS = [[0.5, 'Yavaş'], [1, 'Normal'], [2, 'Hızlı'], [3, 'Çok hızlı']];
    var speedChips = [];
    for (var si = 0; si < SPEEDS.length; si++) {
      (function (sp) {
        var chip = el('div', 'w-chip', speedBox, sp[1]);
        speedChips.push({ el: chip, value: sp[0] });
        util.onTap(chip, function () {
          if (!data || !data.connected) { return; }
          conn.command('rgb.speed', { value: sp[0] }, function () {});
        });
      })(SPEEDS[si]);
    }

    var data = null;
    var target = util.storageGet(TARGET_KEY) || '';   // '' = Tümü, yoksa cihaz adı
    var rows = {};
    var listKey = '';
    var effectKey = '';
    var effectChips = {};
    var showAll = false;

    function command(action, args) {
      if (!data || !data.connected) {
        if (PC.toast) { PC.toast('Işıklar kontrol edilemiyor: ' + ((data && data.reason) || 'OpenRGB bağlı değil'), 'error'); }
        return;
      }
      if (target) { args.device = target; }
      conn.command(action, args, function () { /* sonuç "rgb" topic'inde; hata bildirimi app.js'te */ });
    }

    function deviceByName(name) {
      for (var i = 0; data && i < data.devices.length; i++) {
        if (data.devices[i].name === name) { return data.devices[i]; }
      }
      return null;
    }

    /** Seçili hedefin gösterilecek durumu: cihaz ya da "Tümü" özeti. */
    function targetState() {
      var d = target ? deviceByName(target) : null;
      if (d) { return { on: d.on, color: d.color, brightness: d.brightness, effect: d.effect, effects: d.effects, total: 1 }; }
      var onCount = 0;
      for (var i = 0; i < data.devices.length; i++) { if (data.devices[i].on && data.devices[i].linked !== false) { onCount++; } }
      var first = data.devices[0] || {};
      return {
        on: onCount > 0, onCount: onCount, color: first.color, brightness: first.brightness, effect: first.effect,
        effects: data.effects, total: data.devices.length
      };
    }

    // ---- sol: cihaz listesi

    function selectTarget(name) {
      target = name;
      util.storageSet(TARGET_KEY, name);
      effectKey = '';
      showAll = false;
      render();
    }

    function buildList() {
      var key = '';
      for (var i = 0; i < data.devices.length; i++) { key += data.devices[i].name + ';'; }
      if (key === listKey) { return; }
      listKey = key;
      listCol.innerHTML = '';
      rows = {};
      rows[''] = buildRow('', 'Tümü', data.devices.length + ' cihaz', 'layers');
      for (var j = 0; j < data.devices.length; j++) {
        var d = data.devices[j];
        var info = typeInfo(d.type);
        rows[d.name] = buildRow(d.name, info[0], shortModel(d.name), info[1]);
      }
      // Seçili cihaz artık yoksa "Tümü".
      if (target && !rows[target]) { target = ''; }
    }

    function buildRow(name, title, subtitle, icon) {
      var row = el('div', 'w-rgb2-row', listCol);
      var ic = el('div', 'w-rgb2-icon', row);
      h.setIcon(ic, icon);
      var text = el('div', 'w-rgb2-text', row);
      el('div', 'w-rgb2-title', text, title);
      el('div', 'w-rgb2-subtitle', text, subtitle);
      var dot = el('div', 'w-rgb2-dot', row);
      // Zincir: cihaz "Tümü" komutlarını izlesin mi. Çözülürse yalnız kendisi seçilince değişir.
      var link = name ? el('div', 'w-rgb2-link', row) : null;
      if (link) { h.setIcon(link, 'link'); }
      var sw = el('div', 'w-switch', row);
      el('div', 'w-switch-knob', sw);

      util.onTap(row, function (e) {
        // Anahtara ya da zincire dokunulduysa satırı seçme.
        var t = e && (e.target || e.srcElement);
        while (t && t !== row) {
          if (t === sw || t === link) { return; }
          t = t.parentNode;
        }
        selectTarget(name);
      });
      if (link) {
        util.onTap(link, function () {
          var d = deviceByName(name) || {};
          conn.command('rgb.link', { device: name, linked: d.linked === false }, function () {});
          if (PC.toast) {
            PC.toast(d.linked === false ? 'Tümü\'ne bağlandı' : 'Tümü\'nden ayrıldı: yalnız kendisi seçilince değişir');
          }
        });
      }
      util.onTap(sw, function () {
        if (!data || !data.connected) { command('rgb.power', {}); return; }
        var on = name ? !(deviceByName(name) || {}).on : !targetAllOn();
        var args = { on: on };
        if (name) { args.device = name; }
        conn.command('rgb.power', args, function () {});
      });
      return { row: row, dot: dot, sw: sw, icon: ic, link: link, subtitle: text.lastChild };
    }

    function targetAllOn() {
      // "Tümü" yalnız bağlı (zincirli) cihazlara bakar.
      for (var i = 0; i < data.devices.length; i++) { if (data.devices[i].on && data.devices[i].linked !== false) { return true; } }
      return false;
    }

    function updateList() {
      for (var name in rows) {
        if (!rows.hasOwnProperty(name)) { continue; }
        var r = rows[name];
        var on;
        var color;
        if (name) {
          var d = deviceByName(name) || {};
          on = !!d.on;
          color = d.color;
        } else {
          on = targetAllOn();
          color = (data.devices[0] || {}).color;
        }
        util.toggleClass(r.row, 'is-selected', name === target);
        if (r.link) { util.toggleClass(r.link, 'is-linked', (deviceByName(name) || {}).linked !== false); }
        if (!name) {
          var linked = 0;
          for (var li = 0; li < data.devices.length; li++) { if (data.devices[li].linked !== false) { linked++; } }
          util.setText(r.subtitle, linked === data.devices.length ? data.devices.length + ' cihaz' : linked + '/' + data.devices.length + ' bağlı');
        }
        util.toggleClass(r.sw, 'is-on', on);
        util.toggleClass(r.row, 'is-off', !on);
        r.dot.style.backgroundColor = on ? (color || '#ffffff') : 'transparent';
        r.icon.style.color = on ? (color || '') : '';
      }
    }

    // ---- efektler

    function renderEffects(state) {
      var list = state.effects || [];
      var common = [];
      var rest = [];
      for (var i = 0; i < list.length; i++) {
        var shared = list[i].name === 'static' || list[i].devices >= 2 || state.total <= 1;
        (shared || list[i].name === state.effect ? common : rest).push(list[i]);
      }
      // Tek cihaz seçiliyken hepsi o cihaza ait: hepsini göster.
      var shown = showAll || state.total <= 1 ? common.concat(state.total <= 1 ? [] : rest) : common;

      var key = target + '|' + showAll + '|';
      for (var k = 0; k < shown.length; k++) { key += shown[k].name + ':' + shown[k].devices + ';'; }
      if (key === effectKey) { return; }
      effectKey = key;

      effectBox.innerHTML = '';
      effectChips = {};
      var partial = false;
      for (var j = 0; j < shown.length; j++) {
        (function (effect) {
          var chip = el('div', 'w-chip', effectBox, effectName(effect.name));
          if (effect.devices < state.total) {
            util.toggleClass(chip, 'is-partial', true);
            partial = true;
          }
          effectChips[effect.name] = chip;
          util.onTap(chip, function () { command('rgb.effect', { name: effect.name }); });
        })(shown[j]);
      }
      if (rest.length && state.total > 1) {
        var more = el('div', 'w-chip w-chip-more', effectBox, showAll ? 'Daha az' : 'Tümü (' + rest.length + ')');
        util.onTap(more, function () {
          showAll = !showAll;
          effectKey = '';
          render();
        });
      }
      util.setText(effectNote, partial ? 'Soluk efektler her cihazda yok; o cihazlar seçili renkte sabit kalır.' : '');
    }

    // ---- kaydırıcılar

    var hueSlider = h.slider(hueTrack, {
      onInput: function (v) { hueKnob.style.left = v + '%'; parts.dot.style.backgroundColor = hueToHex(v * 3.6); },
      onChange: function (v) { command('rgb.color', { hex: hueToHex(v * 3.6) }); }
    });

    var brightSlider = h.slider(brightTrack, {
      onInput: function (v) { showBrightness(Math.max(5, v)); },
      onChange: function (v) { command('rgb.brightness', { value: Math.max(5, v) }); }
    });

    function showBrightness(v) {
      brightFill.style.width = v + '%';
      brightKnob.style.left = v + '%';
      util.setText(brightValue, '%' + Math.round(v));
    }

    util.onTap(power, function () {
      var s = data ? targetState() : null;
      command('rgb.power', { on: s ? !s.on : true });
    });

    // ---- çizim

    function render() {
      if (!data) { return; }
      var connected = !!data.connected;
      util.toggleClass(root, 'is-readonly', !connected);
      util.toggleClass(alert, 'is-on', !connected);
      util.setText(alert, connected ? '' : (data.reason || 'OpenRGB bağlı değil'));
      util.setText(sub, connected ? data.devices.length + ' cihaz' : '');

      buildList();
      updateList();
      for (var sc = 0; sc < speedChips.length; sc++) {
        util.toggleClass(speedChips[sc].el, 'is-active', Math.abs((data.speed || 1) - speedChips[sc].value) < 0.01);
      }
      if (!data.devices.length) { return; }

      var s = targetState();
      var d = target ? deviceByName(target) : null;
      var info = d ? typeInfo(d.type) : null;
      util.setText(targetTitle, d ? info[0] + ' · ' + (s.on ? 'Açık' : 'Kapalı') : 'Tüm ışıklar · ' + (s.on ? s.onCount + '/' + s.total + ' açık' : 'Kapalı'));
      util.setText(targetSub, d ? shortModel(d.name) : 'Bir cihaza dokun: ayarlar yalnız ona uygulanır');
      util.toggleClass(power, 'is-on', s.on);
      power.style.color = s.on ? s.color : '';
      power.style.borderColor = s.on ? s.color : '';
      parts.dot.style.backgroundColor = s.on ? s.color : '#3a4150';

      var usesColor = s.effect === 'static';
      for (var e = 0; s.effects && e < s.effects.length; e++) {
        if (s.effects[e].name === s.effect) { usesColor = s.effects[e].usesColor; }
      }
      for (var i = 0; i < swatches.length; i++) {
        util.toggleClass(swatches[i].el, 'is-active', s.on && usesColor && swatches[i].hex === s.color);
      }

      renderEffects(s);
      for (var key in effectChips) {
        if (effectChips.hasOwnProperty(key)) { util.toggleClass(effectChips[key], 'is-active', s.on && s.effect === key); }
      }
      if (!brightSlider.isBusy()) { showBrightness(s.brightness || 100); }
    }

    function resize() {
      // Dar kartta (dikey ekran) liste üstte, ayarlar altta.
      util.toggleClass(root, 'is-narrow', root.offsetWidth < root.offsetHeight * 0.9);
    }

    function apply(value) {
      data = value;
      render();
    }

    var off = store.on('state:rgb', apply);
    if (store.states.hasOwnProperty('rgb')) { apply(store.states.rgb); }

    return {
      topics: ['rgb'],
      resize: resize,
      setVisible: h.noop,
      destroy: function () {
        off();
        hueSlider.release();
        brightSlider.release();
      }
    };
  });
})();
