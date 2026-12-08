/*
 * Widget'lar. Her widget: create(ctx) → { resize(), setVisible(bool), destroy(), topics: [] }
 * ctx: { frame, def (layout'taki widget), props, store, conn, isVisible() }
 * Yeni widget tipi = PC.widgets.register('tip', fabrika). ES5.
 */
PC.widgets = (function () {
  'use strict';

  var util = PC.util;
  var format = PC.format;
  var el = util.el;
  var registry = {};

  function register(type, factory) {
    registry[type] = factory;
  }

  function has(type) {
    return registry.hasOwnProperty(type);
  }

  function create(type, ctx) {
    var factory = registry[type] || unknownWidget;
    return factory(ctx);
  }

  // ---------------------------------------------------------------- yardımcılar

  /** "#rrggbb", "#rgb" veya "rgb(r,g,b)" → "rgba(r,g,b,alpha)". */
  function hexToRgba(hex, alpha) {
    if (hex.indexOf('rgb(') === 0) {
      return 'rgba(' + hex.slice(4, -1) + ',' + alpha + ')';
    }
    var h = hex.replace('#', '');
    if (h.length === 3) { h = h.charAt(0) + h.charAt(0) + h.charAt(1) + h.charAt(1) + h.charAt(2) + h.charAt(2); }
    var n = parseInt(h, 16);
    if (isNaN(n)) { return 'rgba(79,140,255,' + alpha + ')'; }
    return 'rgba(' + ((n >> 16) & 255) + ',' + ((n >> 8) & 255) + ',' + (n & 255) + ',' + alpha + ')';
  }

  function getPath(obj, path) {
    if (!path) { return obj; }
    var parts = String(path).split('.');
    for (var i = 0; i < parts.length && obj !== null && obj !== undefined; i++) {
      obj = obj[parts[i]];
    }
    return obj;
  }

  function card(ctx, extraClass) {
    return el('div', 'w-card ' + extraClass, ctx.frame);
  }

  function header(parent, color) {
    var head = el('div', 'w-head', parent);
    var dot = el('span', 'w-dot', head);
    var label = el('span', 'w-label', head);
    if (color) { dot.style.backgroundColor = color; }
    return { head: head, dot: dot, label: label };
  }

  function noop() {}

  /** Seçici listesinin değerlerini toplar (ör. RAM kullanılan + boş = toplam). Biri eksikse null. */
  function sumOf(store, selectors) {
    var total = 0;
    for (var i = 0; i < selectors.length; i++) {
      var index = store.resolve(selectors[i]);
      var v = format.clean(store.value(index), store.sensor(index));
      if (v === null) { return null; }
      total += v;
    }
    return total;
  }

  function cleanHistory(store, index, sensor) {
    var raw = store.historyOf(index);
    var out = [];
    for (var i = 0; i < raw.length; i++) { out.push(format.clean(raw[i], sensor)); }
    return out;
  }

  function maxOf(values) {
    var max = null;
    for (var i = 0; i < values.length; i++) {
      if (values[i] !== null && (max === null || values[i] > max)) { max = values[i]; }
    }
    return max;
  }

  /**
   * Kartın altındaki küçük değerler satırı.
   * items: [{ label, sensor, total?: [seçici...], warn?, crit? }]
   * total verilirse "değer / toplam birim" yazılır (ör. 27,0 / 61,5 GB).
   */
  function StatRow(parent, store, items) {
    this.store = store;
    this.el = el('div', 'w-stats', parent);
    this.cells = [];
    for (var i = 0; i < items.length; i++) {
      // "değer / toplam" metni uzun: o hücre daha geniş yer alsın.
      var cell = el('div', items[i].total ? 'w-stat w-stat-wide' : 'w-stat', this.el);
      el('div', 'w-stat-label', cell, items[i].label || '');
      var valueRow = el('div', 'w-stat-value', cell);
      var entry = {
        item: items[i],
        cell: cell,
        num: el('span', 'w-stat-num', valueRow, '—'),
        unit: el('span', 'w-stat-unit', valueRow),
        meter: null,
        meterFill: null,
        index: -1,
        sensor: null,
        tone: 'ok'
      };
      // Sıcaklık hücrelerine ince ısı çubuğu (bind'da tipe göre gösterilir).
      entry.meter = el('div', 'w-stat-meter', cell);
      entry.meterFill = el('div', 'w-stat-meter-fill', entry.meter);
      this.cells.push(entry);
    }
  }

  StatRow.prototype.bind = function () {
    for (var i = 0; i < this.cells.length; i++) {
      var c = this.cells[i];
      c.index = this.store.resolve(c.item.sensor);
      c.sensor = this.store.sensor(c.index);
      util.toggleClass(c.cell, 'is-missing', c.index < 0);
      c.meter.style.display = c.sensor && c.sensor.type === 'Temperature' ? '' : 'none';
    }
  };

  /** Okunamayan hücreler varsa neden + etiketler (ör. "PawnIO gerekli · Isı, Saat, Güç"), yoksa ''. */
  StatRow.prototype.unreadReason = function () {
    var reason = '';
    var labels = [];
    for (var i = 0; i < this.cells.length; i++) {
      var c = this.cells[i];
      if (c.index >= 0 && format.clean(this.store.value(c.index), c.sensor) === null) {
        var r = format.unreadReason(this.store, c.sensor);
        if (r) {
          reason = reason || r;
          labels.push(c.item.label || c.sensor.name);
        }
      }
    }
    return reason ? reason + ' · ' + labels.join(', ') : '';
  };

  StatRow.prototype.update = function () {
    for (var i = 0; i < this.cells.length; i++) {
      var c = this.cells[i];
      var v = format.clean(this.store.value(c.index), c.sensor);
      var text = format.value(v, c.sensor);
      if (c.item.total && v !== null) {
        var total = sumOf(this.store, c.item.total);
        if (total !== null) {
          var t = format.value(total, c.sensor);
          // Birimler aynıysa "27,0 / 61,5 GB"; farklıysa "900 MB / 12,0 GB".
          var used = text.unit === t.unit ? text.text : text.text + ' ' + text.unit;
          text = { text: used + ' / ' + t.text, unit: t.unit };
        }
      }
      util.setText(c.num, text.text);
      util.setText(c.unit, text.unit);

      var tone = format.tone(v, c.sensor, c.item);
      if (tone !== c.tone) {
        util.toggleClass(c.cell, 'tone-' + c.tone, false);
        util.toggleClass(c.cell, 'tone-' + tone, true);
        c.tone = tone;
      }

      // Isı: rakam ve çubuk sıcaklıkla turuncudan kırmızıya döner.
      var heat = format.heat(v, c.sensor);
      c.num.style.color = heat || '';
      if (v !== null && c.sensor && c.sensor.type === 'Temperature') {
        // Normal aralıkta yeşil çubuk, ısındıkça turuncu → kırmızı.
        c.meterFill.style.backgroundColor = heat || format.coolColor;
        c.meterFill.style.width = Math.max(4, Math.min(100, v)).toFixed(0) + '%';
      } else {
        c.meterFill.style.width = '0';
      }
    }
  };

  // ---------------------------------------------------------------- sparkline

  function Sparkline(canvas) {
    this.canvas = canvas;
    this.context = canvas.getContext ? canvas.getContext('2d') : null;
    this.pixelRatio = window.devicePixelRatio || 1;
    this.width = 0;
    this.height = 0;
  }

  Sparkline.prototype.resize = function () {
    var w = this.canvas.offsetWidth;
    var h = this.canvas.offsetHeight;
    if (!w || !h) { return false; }
    if (w !== this.width || h !== this.height) {
      this.width = w;
      this.height = h;
      this.canvas.width = Math.round(w * this.pixelRatio);
      this.canvas.height = Math.round(h * this.pixelRatio);
    }
    return true;
  };

  /** Tek seri: temizler ve çizer. */
  Sparkline.prototype.draw = function (values, color, fixedMin, fixedMax, minSpan) {
    this.clear();
    this.series(values, color, fixedMin, fixedMax, minSpan);
  };

  Sparkline.prototype.clear = function () {
    if (this.context && this.width) {
      this.context.clearRect(0, 0, this.width * this.pixelRatio, this.height * this.pixelRatio);
    }
  };

  /** Temizlemeden bir seri ekler (aynı grafikte birden fazla çizgi için). */
  /**
   * @param minSpan Otomatik ölçekte en küçük aralık: 30↔31 °C gibi küçük oynamalar tüm yüksekliğe yayılıp
   *                testere dişi gibi görünmesin.
   */
  Sparkline.prototype.series = function (values, color, fixedMin, fixedMax, minSpan) {
    var g = this.context;
    if (!g || !this.width) { return; }

    var r = this.pixelRatio;
    var w = this.width * r;
    var h = this.height * r;

    var points = [];
    var min = Infinity;
    var max = -Infinity;
    for (var i = 0; i < values.length; i++) {
      var v = values[i];
      if (v === null || v === undefined) { continue; }
      points.push(i, v);
      if (v < min) { min = v; }
      if (v > max) { max = v; }
    }
    if (points.length < 4) { return; }

    if (fixedMin !== null && fixedMin !== undefined) { min = fixedMin; }
    if (fixedMax !== null && fixedMax !== undefined) { max = fixedMax; }
    if (minSpan && max - min < minSpan) {
      var mid = (max + min) / 2;
      min = mid - minSpan / 2;
      max = mid + minSpan / 2;
    } else if (max - min < 1e-6) {
      max = min + 1;
    } else if (fixedMax === null) {
      // Otomatik ölçekte üstte boşluk: çizgi kartın tepesine yapışmasın.
      max = max + (max - min) * 0.15;
    }

    var slots = Math.max(values.length - 1, 1);
    var pad = 1.5 * r;
    var usable = h - pad * 2;

    g.beginPath();
    for (var p = 0; p < points.length; p += 2) {
      var x = (points[p] / slots) * w;
      var y = pad + usable - ((points[p + 1] - min) / (max - min)) * usable;
      if (p === 0) { g.moveTo(x, y); } else { g.lineTo(x, y); }
    }

    g.lineJoin = 'round';
    g.lineCap = 'round';
    g.lineWidth = 1.75 * r;
    g.strokeStyle = color;
    g.stroke();

    var lastX = (points[points.length - 2] / slots) * w;
    var firstX = (points[0] / slots) * w;
    g.lineTo(lastX, h);
    g.lineTo(firstX, h);
    g.closePath();
    var gradient = g.createLinearGradient(0, 0, 0, h);
    gradient.addColorStop(0, hexToRgba(color, 0.28));
    gradient.addColorStop(1, hexToRgba(color, 0));
    g.fillStyle = gradient;
    g.fill();
  };

  // ---------------------------------------------------------------- kadran

  /**
   * Yay kadran (270°): iz + çentikler + değer yayı. Yalnız kadranı gösteren temalarda görünür
   * (diğerlerinde canvas display:none → ölçü 0 → çizilmez).
   */
  function Gauge(canvas) {
    this.canvas = canvas;
    this.context = canvas.getContext ? canvas.getContext('2d') : null;
    this.pixelRatio = window.devicePixelRatio || 1;
    this.width = 0;
    this.height = 0;
    this.size = 0;
  }

  Gauge.prototype.resize = function () {
    var w = this.canvas.offsetWidth;
    var h = this.canvas.offsetHeight;
    if (!w || !h) { this.size = 0; return false; }
    if (w !== this.width || h !== this.height) {
      this.width = w;
      this.height = h;
      this.canvas.width = Math.round(w * this.pixelRatio);
      this.canvas.height = Math.round(h * this.pixelRatio);
    }
    this.size = Math.min(w, h);
    return true;
  };

  /** @param ratio 0..1 ya da null (ölçeği olmayan / okunamayan değer: yalnız iz). */
  Gauge.prototype.draw = function (ratio, color) {
    var g = this.context;
    if (!g || !this.size) { return; }
    var pr = this.pixelRatio;
    var w = this.width * pr;
    var h = this.height * pr;
    var radius = this.size * pr / 2;
    var line = radius * 0.1;
    var r = radius - line * 0.5 - radius * 0.07;
    var cx = w / 2;
    // Yayın altı açık olduğu için merkezi biraz aşağı al: görsel olarak ortalı dursun.
    var cy = h / 2 + radius * 0.06;
    var start = Math.PI * 0.75;
    var sweep = Math.PI * 1.5;
    var TICKS = 30;

    g.clearRect(0, 0, w, h);

    g.lineCap = 'butt';
    g.lineWidth = Math.max(1, radius * 0.018);
    for (var i = 0; i <= TICKS; i++) {
      var a = start + sweep * i / TICKS;
      var lit = ratio !== null && i / TICKS <= ratio + 0.001;
      var inner = r - line * (i % 5 === 0 ? 1.9 : 1.35);
      var outer = r - line * 0.95;
      g.beginPath();
      g.moveTo(cx + Math.cos(a) * inner, cy + Math.sin(a) * inner);
      g.lineTo(cx + Math.cos(a) * outer, cy + Math.sin(a) * outer);
      g.strokeStyle = lit ? hexToRgba(color, 0.85) : 'rgba(255,255,255,0.13)';
      g.stroke();
    }

    g.lineCap = 'round';
    g.lineWidth = line;
    g.beginPath();
    g.arc(cx, cy, r, start, start + sweep, false);
    g.strokeStyle = 'rgba(255,255,255,0.07)';
    g.stroke();

    if (ratio === null) { return; }
    var end = start + sweep * Math.max(0.004, ratio);
    g.save();
    g.shadowColor = hexToRgba(color, 0.75);
    g.shadowBlur = radius * 0.22;
    g.beginPath();
    g.arc(cx, cy, r, start, end, false);
    g.strokeStyle = color;
    g.stroke();
    g.restore();

    g.beginPath();
    g.arc(cx + Math.cos(end) * r, cy + Math.sin(end) * r, line * 0.28, 0, Math.PI * 2, false);
    g.fillStyle = '#ffffff';
    g.fill();
  };

  // ---------------------------------------------------------------- sensor

  /*
   * props: sensor (seçici), label, color, max, warn, crit, history (false = grafik yok),
   *        model (true = donanım adını başlığa yaz), stats ([{label, sensor, total?}] alt değerler)
   */
  register('sensor', function (ctx) {
    var store = ctx.store;
    var props = ctx.props;
    var def = ctx.def;
    var hasStats = !!(props.stats && props.stats.length);
    var root = card(ctx, 'w-sensor' + (hasStats ? ' has-stats' : ''));
    var parts = header(root, null);
    var model = props.model ? el('span', 'w-sub', parts.head) : null;
    var body = el('div', 'w-body', root);
    // Kadran: 2x2 ve büyük kartlarda (kadranlı temada rakam yayın ortasına oturur).
    var gauge = def.w >= 2 && def.h >= 2 ? new Gauge(el('canvas', 'w-gauge', body)) : null;
    if (gauge) { util.toggleClass(root, 'has-gauge', true); }
    var valueRow = el('div', 'w-value', body);
    var num = el('span', 'w-num', valueRow, '—');
    var unit = el('span', 'w-unit', valueRow);
    var note = el('div', 'w-note', body);
    var useSpark = props.history !== false && (def.w >= 2 || def.h >= 2);
    var bar = null;
    var fill = null;
    var spark = null;
    var stats = null;

    if (useSpark) {
      // Alt değer satırı varsa grafik rakam ile satır arasındaki şeride oturur; yoksa kart arka planı.
      var sparkParent = hasStats ? el('div', 'w-spark-box', root) : root;
      spark = new Sparkline(el('canvas', 'w-spark', sparkParent));
      util.toggleClass(root, 'has-spark', true);
    } else {
      bar = el('div', 'w-bar', body);
      fill = el('div', 'w-bar-fill', bar);
    }

    if (hasStats) {
      stats = new StatRow(root, store, props.stats);
    }

    var index = -1;
    var sensor = null;
    var color = format.color(null, props);
    var lastTone = 'ok';

    function bind() {
      index = store.resolve(props.sensor);
      sensor = store.sensor(index);
      color = format.color(sensor, props);
      parts.dot.style.backgroundColor = color;
      if (fill) { fill.style.backgroundColor = color; }
      util.setText(parts.label, props.label || (sensor ? sensor.name : 'Sensör'));
      if (model) {
        var hw = sensor ? store.hardwareById[sensor.hw] : null;
        util.setText(model, hw ? hw.name : '');
      }
      util.toggleClass(root, 'is-missing', index < 0);
      if (index >= 0 && spark) { store.trackHistory(index); }
      if (stats) { stats.bind(); }
      update();
    }

    function noteText(v) {
      if (!store.catalog) { return ''; }
      if (index < 0) { return 'Sensör bulunamadı'; }
      if (v === null) { return format.unreadReason(store, sensor); }
      return '';
    }

    function update() {
      var v = format.clean(store.value(index), sensor);
      var text = format.value(v, sensor);
      util.setText(num, text.text);
      util.setText(unit, text.unit);
      var noteValue = noteText(v);
      if (!noteValue && stats) { noteValue = stats.unreadReason(); }
      util.setText(note, noteValue);
      util.toggleClass(root, 'is-unread', index >= 0 && v === null);

      var tone = format.tone(v, sensor, props);
      if (tone !== lastTone) {
        util.toggleClass(root, 'tone-' + lastTone, false);
        util.toggleClass(root, 'tone-' + tone, true);
        lastTone = tone;
      }

      // Sıcaklık kartı: vurgu rengi (nokta, rakam, çubuk, grafik) sıcaklıkla turuncudan kırmızıya;
      // soğuyunca temel renge geri döner.
      var heat = props.color ? null : format.heat(v, sensor);
      color = heat || format.color(sensor, props);
      parts.dot.style.backgroundColor = color;
      if (fill) { fill.style.backgroundColor = color; }
      num.style.color = heat || '';

      if (fill) {
        var r = format.ratio(v, sensor, props);
        bar.style.visibility = r === null ? 'hidden' : 'visible';
        fill.style.width = r === null ? '0' : (r * 100).toFixed(1) + '%';
      }

      if (stats) { stats.update(); }
      if (gauge && gauge.size && ctx.isVisible()) { gauge.draw(format.ratio(v, sensor, props), color); }
      if (spark && ctx.isVisible()) { drawSpark(); }
    }

    function resizeGauge() {
      if (!gauge) { return; }
      if (gauge.resize()) {
        // Rakam kadranın çapına göre ölçeklenir.
        valueRow.style.fontSize = (gauge.size * 0.25).toFixed(1) + 'px';
        gauge.draw(format.ratio(format.clean(store.value(index), sensor), sensor, props), color);
      } else {
        valueRow.style.fontSize = '';
      }
    }

    function drawSpark() {
      var values = cleanHistory(store, index, sensor);
      var percent = format.isPercentScale(sensor);
      var max = typeof props.max === 'number' ? props.max : (percent ? 100 : null);
      var minSpan = sensor && sensor.type === 'Temperature' ? 10 : 0;
      spark.draw(values, color, percent || typeof props.max === 'number' ? 0 : null, max, minSpan);
    }

    util.toggleClass(root, 'tone-ok', true);
    var offCatalog = store.on('catalog', bind);
    var offValues = store.on('values', update);
    bind();

    return {
      topics: [],
      resize: function () {
        resizeGauge();
        if (spark && spark.resize()) { drawSpark(); }
      },
      setVisible: noop,
      destroy: function () { offCatalog(); offValues(); }
    };
  });

  // ---------------------------------------------------------------- pair

  /*
   * İki ilişkili değer tek kartta, ortak ölçekli tek grafikte (ör. indirme / yükleme).
   * props: label, items: [{ label, icon, sensor, color }] (2 adet önerilir), history (false = grafik yok)
   */
  register('pair', function (ctx) {
    var store = ctx.store;
    var props = ctx.props;
    var def = ctx.def;
    var root = card(ctx, 'w-pair');
    var parts = header(root, props.color || '#2dd4bf');
    util.setText(parts.label, props.label || '');
    var row = el('div', 'w-pair-row', root);
    var useSpark = props.history !== false && (def.w >= 2 || def.h >= 2);
    var spark = useSpark ? new Sparkline(el('canvas', 'w-spark', el('div', 'w-spark-box', root))) : null;
    var DEFAULT_COLORS = ['#2dd4bf', '#a78bfa'];
    var entries = [];
    var items = props.items || [];

    for (var i = 0; i < items.length; i++) {
      var cell = el('div', 'w-pair-item', row);
      var head = el('div', 'w-pair-head', cell);
      var color = items[i].color || DEFAULT_COLORS[i % DEFAULT_COLORS.length];
      var icon = el('span', 'w-pair-icon', head, items[i].icon || '●');
      icon.style.color = color;
      el('span', 'w-pair-label', head, items[i].label || '');
      var valueRow = el('div', 'w-value', cell);
      entries.push({
        item: items[i],
        color: color,
        num: el('span', 'w-num', valueRow, '—'),
        unit: el('span', 'w-unit', valueRow),
        index: -1,
        sensor: null
      });
    }

    function bind() {
      for (var i = 0; i < entries.length; i++) {
        var e = entries[i];
        e.index = store.resolve(e.item.sensor);
        e.sensor = store.sensor(e.index);
        if (spark && e.index >= 0) { store.trackHistory(e.index); }
      }
      update();
    }

    function update() {
      for (var i = 0; i < entries.length; i++) {
        var e = entries[i];
        var text = format.value(format.clean(store.value(e.index), e.sensor), e.sensor);
        util.setText(e.num, text.text);
        util.setText(e.unit, text.unit);
      }
      if (spark && ctx.isVisible()) { drawSpark(); }
    }

    function drawSpark() {
      // Ortak ölçek: iki çizgi birbirine göre karşılaştırılabilsin.
      var series = [];
      var max = 0;
      for (var i = 0; i < entries.length; i++) {
        if (entries[i].index < 0) { continue; }
        var values = cleanHistory(store, entries[i].index, entries[i].sensor);
        var m = maxOf(values);
        if (m !== null && m > max) { max = m; }
        series.push({ values: values, color: entries[i].color });
      }
      spark.clear();
      var top = max > 0 ? max * 1.15 : 1;
      for (var s = 0; s < series.length; s++) {
        spark.series(series[s].values, series[s].color, 0, top);
      }
    }

    var offCatalog = store.on('catalog', bind);
    var offValues = store.on('values', update);
    bind();

    return {
      topics: [],
      resize: function () {
        if (spark && spark.resize()) { drawSpark(); }
      },
      setVisible: noop,
      destroy: function () { offCatalog(); offValues(); }
    };
  });

  // ---------------------------------------------------------------- list

  register('list', function (ctx) {
    var store = ctx.store;
    var props = ctx.props;
    var root = card(ctx, 'w-list');
    var parts = header(root, props.color || '#8b93a7');
    util.setText(parts.label, props.label || '');
    var rowsEl = el('div', 'w-rows', root);
    var items = props.items || [];
    var rows = [];

    for (var i = 0; i < items.length; i++) {
      var row = el('div', 'w-row', rowsEl);
      rows.push({
        item: items[i],
        row: row,
        label: el('span', 'w-row-label', row, items[i].label || ''),
        value: el('span', 'w-row-value', row, '—'),
        unit: el('span', 'w-row-unit', row),
        index: -1,
        sensor: null,
        tone: 'ok'
      });
    }

    function bind() {
      for (var i = 0; i < rows.length; i++) {
        var r = rows[i];
        r.index = store.resolve(r.item.sensor);
        r.sensor = store.sensor(r.index);
        if (!r.item.label) { util.setText(r.label, r.sensor ? r.sensor.name : '?'); }
        util.toggleClass(r.row, 'is-missing', r.index < 0);
      }
      update();
    }

    function update() {
      for (var i = 0; i < rows.length; i++) {
        var r = rows[i];
        var v = format.clean(store.value(r.index), r.sensor);
        var text = format.value(v, r.sensor);
        util.setText(r.value, text.text);
        util.setText(r.unit, text.unit);
        r.value.style.color = format.heat(v, r.sensor) || '';
        var tone = format.tone(v, r.sensor, r.item);
        if (tone !== r.tone) {
          util.toggleClass(r.row, 'tone-' + r.tone, false);
          util.toggleClass(r.row, 'tone-' + tone, true);
          r.tone = tone;
        }
      }
    }

    var offCatalog = store.on('catalog', bind);
    var offValues = store.on('values', update);
    bind();

    return {
      topics: [],
      resize: noop,
      setVisible: noop,
      destroy: function () { offCatalog(); offValues(); }
    };
  });

  // ---------------------------------------------------------------- clock

  var DAYS = ['Pazar', 'Pazartesi', 'Salı', 'Çarşamba', 'Perşembe', 'Cuma', 'Cumartesi'];
  var MONTHS = ['Ocak', 'Şubat', 'Mart', 'Nisan', 'Mayıs', 'Haziran', 'Temmuz', 'Ağustos', 'Eylül', 'Ekim', 'Kasım', 'Aralık'];
  var clocks = [];
  var clockTimer = null;

  function pad2(n) { return n < 10 ? '0' + n : String(n); }

  function tickClocks() {
    var d = new Date();
    var time = pad2(d.getHours()) + ':' + pad2(d.getMinutes());
    var seconds = pad2(d.getSeconds());
    var date = DAYS[d.getDay()] + ', ' + d.getDate() + ' ' + MONTHS[d.getMonth()];
    for (var i = 0; i < clocks.length; i++) {
      util.setText(clocks[i].time, time);
      util.setText(clocks[i].seconds, seconds);
      util.setText(clocks[i].date, date);
    }
  }

  function degrees(v) {
    return v === null || v === undefined ? '—' : String(Math.round(v)) + '°';
  }

  /*
   * props: label, color, seconds (false = saniyeyi gizle), weather (false = hava durumunu gösterme)
   * Hava durumu sunucudaki "weather" topic'inden gelir; konum config/settings.json → weather.location.
   */
  register('clock', function (ctx) {
    var props = ctx.props;
    var store = ctx.store;
    var showWeather = props.weather !== false;
    var root = card(ctx, 'w-clock');
    var parts = header(root, props.color || '#8b93a7');
    util.setText(parts.label, props.label || 'Saat');
    var body = el('div', 'w-body', root);

    var wx = null;
    if (showWeather) {
      wx = {
        el: el('div', 'w-wx', body),
        iconKey: null
      };
      wx.icon = el('div', 'w-wx-icon', wx.el);
      wx.temp = el('div', 'w-wx-temp', wx.el);
      var meta = el('div', 'w-wx-meta', wx.el);
      wx.cond = el('div', 'w-wx-cond', meta);
      wx.range = el('div', 'w-wx-range', meta);
      wx.feels = el('div', 'w-wx-range', meta);
      wx.el.style.display = 'none';
    }

    var main = el('div', 'w-clock-main', body);
    var row = el('div', 'w-value', main);
    var entry = {
      time: el('span', 'w-time', row),
      seconds: el('span', 'w-seconds', row),
      date: el('div', 'w-date', main)
    };
    if (props.seconds === false) { entry.seconds.style.display = 'none'; }

    function applyWeather(data) {
      var ok = data && data.temperature !== null && data.temperature !== undefined;
      wx.el.style.display = ok ? '' : 'none';
      util.toggleClass(root, 'has-wx', ok);
      if (!props.label) { util.setText(parts.label, data && data.location ? data.location : 'Saat'); }
      if (!ok) { return; }

      if (data.icon !== wx.iconKey) {
        wx.iconKey = data.icon;
        wx.icon.innerHTML = PC.icons.weather(data.icon);
      }
      util.setText(wx.temp, degrees(data.temperature));
      util.setText(wx.cond, data.condition || '');
      util.setText(wx.range, '↑ ' + degrees(data.max) + '   ↓ ' + degrees(data.min));
      util.setText(wx.feels, data.feelsLike !== null && data.feelsLike !== undefined
        ? 'Hissedilen ' + degrees(data.feelsLike)
        : '');
      // Hata varsa son geçerli veri soluk gösterilir.
      util.toggleClass(wx.el, 'is-stale', !!data.error);
    }

    var offWeather = noop;
    var topics = [];
    if (wx) {
      topics.push('weather');
      offWeather = store.on('state:weather', applyWeather);
      if (store.states.hasOwnProperty('weather')) { applyWeather(store.states.weather); }
    }

    clocks.push(entry);
    tickClocks();
    if (!clockTimer) { clockTimer = setInterval(tickClocks, 1000); }

    return {
      topics: topics,
      resize: noop,
      setVisible: noop,
      destroy: function () {
        offWeather();
        var i = util.indexOf(clocks, entry);
        if (i >= 0) { clocks.splice(i, 1); }
        if (!clocks.length && clockTimer) {
          clearInterval(clockTimer);
          clockTimer = null;
        }
      }
    };
  });

  // ---------------------------------------------------------------- button

  /**
   * İkon adı arayüz setindeyse SVG; "/icons/..." ise yüklenmiş resim (PC ayar ekranından);
   * değilse metin/emoji olarak yazar.
   */
  function setIcon(node, name) {
    if (name && name.indexOf('/icons/') === 0) {
      if (node.getAttribute('data-icon') !== name) {
        node.innerHTML = '';
        var img = el('img', 'w-icon-img', node);
        img.src = util.httpBase() + name;
        img.alt = '';
        node.setAttribute('data-icon', name);
      }
      return;
    }
    var svgText = name ? PC.icons.ui(name) : null;
    if (svgText) {
      if (node.getAttribute('data-icon') !== name) {
        node.innerHTML = svgText;
        node.setAttribute('data-icon', name);
      }
    } else {
      node.removeAttribute('data-icon');
      node.innerHTML = '';
      util.setText(el('span', 'w-icon-txt', node), name || '●');
    }
  }

  /*
   * props: label, icon (arayüz ikon adı ya da metin/emoji), color, action, args,
   *        shortcut: "id" → settings.json'daki kısayolu çalıştırır (etiket/ikon oradan gelir),
   *        state: { topic, path, equals? } → durum true ise "aktif" görünüm (ör. mikrofon kapalı),
   *        activeLabel, activeIcon, activeColor,
   *        iconSize: "s" | "m" | "l" | "xl" (varsayılan m), showLabel: false → yalnız ikon,
   *        iconScale: ikonu ince ayar büyüt/küçült (1 = normal, 0.5…2), labelScale: yazıyı ayrıca büyüt/küçült,
   *        align / valign: ikonun yeri ("left" | "center" | "right", "top" | "middle" | "bottom"),
   *        labelAlign / labelValign: yazının yeri (aynı değerler). Biri verilince yazı ikondan bağımsız konumlanır.
   */
  function pickOf(value, allowed) {
    return util.indexOf(allowed, value) >= 0 ? value : null;
  }

  /**
   * Dokunma + uzun basma (550 ms). hold yoksa düz dokunma (util.onTap).
   * Uzun basınca hold çalışır, parmak kalkınca dokunma çalışmaz; 12 px'ten fazla kayarsa ikisi de iptal.
   */
  function onPress(node, tap, hold) {
    if (!hold) { util.onTap(node, tap); return; }
    var timer = null;
    var startX = 0;
    var startY = 0;
    var lastTouchEnd = 0;
    var mouseDown = false;

    function press(isOn) { util.toggleClass(node, 'is-pressed', isOn); }
    function cancel() {
      if (timer) { clearTimeout(timer); timer = null; }
      press(false);
      util.toggleClass(node, 'is-holding', false);
    }
    function begin(x, y) {
      startX = x;
      startY = y;
      press(true);
      util.toggleClass(node, 'is-holding', true);
      if (timer) { clearTimeout(timer); }
      timer = setTimeout(function () {
        timer = null;
        press(false);
        util.toggleClass(node, 'is-holding', false);
        hold();
      }, 550);
    }
    function finish(e) {
      var pending = !!timer;
      cancel();
      if (pending) { tap(e); }
    }

    util.on(node, 'touchstart', function (e) { begin(e.touches[0].clientX, e.touches[0].clientY); }, true);
    util.on(node, 'touchmove', function (e) {
      var t = e.touches[0];
      if (timer && (Math.abs(t.clientX - startX) > 12 || Math.abs(t.clientY - startY) > 12)) { cancel(); }
    }, true);
    util.on(node, 'touchend', function (e) {
      lastTouchEnd = util.now();
      if (e.cancelable) { e.preventDefault(); }
      finish(e);
    }, false);
    util.on(node, 'touchcancel', cancel, true);
    // iOS'un uzun basma menüsü (kopyala / büyüteç) çıkmasın.
    util.on(node, 'contextmenu', function (e) { if (e.cancelable) { e.preventDefault(); } }, false);

    // Fare (PC'de deneme)
    util.on(node, 'mousedown', function (e) {
      if (util.now() - lastTouchEnd < 600 || e.button !== 0) { return; }
      mouseDown = true;
      begin(e.clientX, e.clientY);
    });
    util.on(node, 'mouseup', function (e) {
      if (!mouseDown) { return; }
      mouseDown = false;
      finish(e);
    });
    util.on(node, 'mouseleave', function () { if (mouseDown) { mouseDown = false; cancel(); } });
  }

  /**
   * Bir eylemi çalıştırır: { action, args } | { shortcut } | { action: 'macro', steps: [...] } | { wait: ms }.
   * Makro adımları sırayla gider; biri hata verse de devam eder, sonunda genel sonuç bildirilir.
   */
  function runSpec(conn, spec, done) {
    if (!spec) { done({ ok: true }); return; }
    if (typeof spec.wait === 'number') {
      setTimeout(function () { done({ ok: true }); }, Math.max(0, Math.min(30000, spec.wait)));
      return;
    }
    if (spec.action === 'macro') {
      var steps = spec.steps || [];
      var failed = null;
      var i = 0;
      var next = function () {
        if (i >= steps.length) { done(failed || { ok: true }); return; }
        runSpec(conn, steps[i++], function (result) {
          if (!result.ok && !failed) { failed = result; }
          if (!result.ok && result.error && result.error.code === 'unauthorized') { done(result); return; }
          next();
        });
      };
      next();
      return;
    }
    if (spec.shortcut) { conn.command('shortcut.run', { id: spec.shortcut }, done); return; }
    if (spec.action) { conn.command(spec.action, spec.args || {}, done); return; }
    done({ ok: true });
  }

  register('button', function (ctx) {
    var props = ctx.props;
    var store = ctx.store;
    var color = props.color || '#4f8cff';
    var activeColor = props.activeColor || color;
    var action = props.action || (props.shortcut ? 'shortcut.run' : null);
    var args = props.shortcut ? { id: props.shortcut } : (props.args || {});
    var hAlign = pickOf(props.align, ['left', 'center', 'right']);
    var vAlign = pickOf(props.valign, ['top', 'middle', 'bottom']);
    var labelH = pickOf(props.labelAlign, ['left', 'center', 'right']);
    var labelV = pickOf(props.labelValign, ['top', 'middle', 'bottom']);
    // Bir konum ayarlandıysa yazı ikondan ayrılır: kendi köşesinde durur, ikon kalan alanda yerleşir.
    // Böylece ikonu taşımak yazıyı, yazıyı taşımak ikonu oynatmaz.
    var labelFree = props.showLabel !== false && !!(hAlign || vAlign || labelH || labelV);
    var root = card(ctx, 'w-button w-icon-' + (props.iconSize || 'm') + (props.showLabel === false ? ' no-label' : '')
      + (hAlign ? ' w-ha-' + hAlign : '') + (vAlign ? ' w-va-' + vAlign : '')
      + (labelFree ? ' w-lab-' + (labelV || 'bottom') : ''));
    var scale = typeof props.iconScale === 'number' && props.iconScale > 0 ? Math.max(0.4, Math.min(2.5, props.iconScale)) : 1;
    var icon = el('div', 'w-icon', root);
    var label = el('div', 'w-label' + (labelFree ? ' w-label-abs w-lh-' + (labelH || 'auto') + ' w-lv-' + (labelV || 'bottom') : ''), root);
    // Yazı boyutu ayrı ayarlanır (props.labelScale): metin içteki span'de, temanın boyutuna göre ölçeklenir.
    var labelText = el('span', 'w-label-txt', label);
    var labelScale = typeof props.labelScale === 'number' && props.labelScale > 0 ? Math.max(0.4, Math.min(2.5, props.labelScale)) : 1;
    if (labelScale !== 1) { labelText.style.fontSize = labelScale + 'em'; }
    var flashTimer = null;
    var busy = false;
    var active = false;
    var offState = noop;
    var offShortcuts = noop;
    var offLive = noop;
    // props.liveLabel { topic, path }: yazı canlı değeri gösterir (ör. o anki ses çıkışı).
    var liveText = null;
    // Kısayolun sunucudaki adı/ikonu (layout'ta verilmediyse kullanılır).
    var fallback = { label: null, icon: null };

    root.style.borderColor = hexToRgba(color, 0.22);
    util.toggleClass(root, 'is-disabled', !action);

    function render() {
      var baseLabel = liveText || props.label || fallback.label || props.shortcut || props.action || 'Buton';
      var baseIcon = props.icon || fallback.icon;
      setIcon(icon, active && props.activeIcon ? props.activeIcon : baseIcon);
      // İnce boyut ayarı: ikonun içindeki öğe (SVG, resim, yazı) 1em'e göre ölçeklenir.
      if (icon.firstChild && icon.firstChild.style) { icon.firstChild.style.fontSize = scale === 1 ? '' : scale + 'em'; }
      util.setText(labelText, active && props.activeLabel ? props.activeLabel : baseLabel);
      icon.style.color = active ? activeColor : color;
      root.style.backgroundColor = active ? hexToRgba(activeColor, 0.2) : '';
      root.style.borderColor = hexToRgba(active ? activeColor : color, active ? 0.5 : 0.22);
      util.toggleClass(root, 'is-active', active);
    }

    function flash(kind) {
      util.toggleClass(root, 'is-ok', kind === 'ok');
      util.toggleClass(root, 'is-err', kind === 'err');
      if (flashTimer) { clearTimeout(flashTimer); }
      flashTimer = setTimeout(function () {
        util.toggleClass(root, 'is-ok', false);
        util.toggleClass(root, 'is-err', false);
      }, 700);
    }

    function applyState(data) {
      var value = getPath(data, props.state.path);
      active = props.state.hasOwnProperty('equals') ? value === props.state.equals : !!value;
      render();
    }

    function applyShortcuts(list) {
      for (var i = 0; list && i < list.length; i++) {
        if (list[i].id === props.shortcut) {
          fallback.label = list[i].name;
          fallback.icon = list[i].icon;
        }
      }
      render();
    }

    function run(spec, name) {
      if (busy) { return; }
      busy = true;
      util.toggleClass(root, 'is-busy', true);
      runSpec(ctx.conn, spec, function (result) {
        busy = false;
        util.toggleClass(root, 'is-busy', false);
        // Yetkisizse eşleştirme ekranı açılır (connection 'unauthorized' yayınlar); kırmızı yanıp sönmesin.
        if (!result.ok && result.error && result.error.code === 'unauthorized') { return; }
        flash(result.ok ? 'ok' : 'err');
        if (!result.ok && window.console) {
          console.warn('[pc] ' + name + ': ' + (result.error ? result.error.message : 'hata'));
        }
      });
    }

    // props.confirm: ilk dokunuş "Emin misin?" sorar; 3 sn içinde ikinci dokunuş çalıştırır (kapat, yeniden başlat).
    var confirmUntil = 0;
    var confirmTimer = null;
    function confirmed() {
      if (!props.confirm) { return true; }
      if (util.now() < confirmUntil) {
        confirmUntil = 0;
        if (confirmTimer) { clearTimeout(confirmTimer); confirmTimer = null; }
        util.toggleClass(root, 'is-confirm', false);
        render();
        return true;
      }
      confirmUntil = util.now() + 3000;
      util.toggleClass(root, 'is-confirm', true);
      util.setText(labelText, 'Emin misin? Tekrar dokun');
      if (confirmTimer) { clearTimeout(confirmTimer); }
      confirmTimer = setTimeout(function () {
        confirmTimer = null;
        confirmUntil = 0;
        util.toggleClass(root, 'is-confirm', false);
        render();
      }, 3000);
      return false;
    }

    var hold = props.hold && (props.hold.action || props.hold.shortcut) ? props.hold : null;
    onPress(root, function () {
      if (!action || !confirmed()) { return; }
      run(action === 'macro' ? props : { action: action, args: args }, action);
    }, hold ? function () { run(hold, 'uzun basma'); } : null);
    util.toggleClass(root, 'has-hold', !!hold);
    if (hold) { util.toggleClass(root, 'is-disabled', false); }

    var topics = [];
    if (props.liveLabel && props.liveLabel.topic) {
      topics.push(props.liveLabel.topic);
      var applyLive = function (data) {
        var value = getPath(data, props.liveLabel.path);
        // "Hoparlör (Realtek Audio)" → "Hoparlör": parantezdeki sürücü adı kalabalık eder.
        liveText = value === null || value === undefined || value === '' ? null : String(value).replace(/\s*\(.*\)\s*$/, '');
        render();
      };
      offLive = store.on('state:' + props.liveLabel.topic, applyLive);
      if (store.states.hasOwnProperty(props.liveLabel.topic)) { applyLive(store.states[props.liveLabel.topic]); }
    }
    if (props.state && props.state.topic) {
      topics.push(props.state.topic);
      offState = store.on('state:' + props.state.topic, applyState);
    }
    if (props.shortcut) {
      topics.push('shortcuts');
      offShortcuts = store.on('state:shortcuts', applyShortcuts);
      if (store.states.hasOwnProperty('shortcuts')) { applyShortcuts(store.states.shortcuts); }
    }
    if (props.state && store.states.hasOwnProperty(props.state.topic)) {
      applyState(store.states[props.state.topic]);
    } else {
      render();
    }

    return {
      topics: topics,
      resize: noop,
      setVisible: noop,
      destroy: function () {
        offState();
        offShortcuts();
        offLive();
        if (flashTimer) { clearTimeout(flashTimer); }
        if (confirmTimer) { clearTimeout(confirmTimer); }
      }
    };
  });

  // ---------------------------------------------------------------- label

  register('label', function (ctx) {
    var props = ctx.props;
    var root = el('div', 'w-text w-text-' + (props.size || 'm') + ' w-align-' + (props.align || 'left'), ctx.frame);
    el('div', 'w-text-inner', root, props.text || '');
    if (props.color) { root.style.color = props.color; }
    return { topics: [], resize: noop, setVisible: noop, destroy: noop };
  });

  // ---------------------------------------------------------------- bilinmeyen

  function unknownWidget(ctx) {
    var root = card(ctx, 'w-unknown');
    var parts = header(root, '#ff5c6c');
    util.setText(parts.label, 'Bilinmeyen widget');
    el('div', 'w-note', root, '"' + ctx.def.type + '"');
    return { topics: [], resize: noop, setVisible: noop, destroy: noop };
  }

  return {
    register: register,
    has: has,
    create: create,
    // Diğer widget dosyaları (widgets-control.js) için ortak yardımcılar.
    helpers: {
      card: card,
      header: header,
      hexToRgba: hexToRgba,
      setIcon: setIcon,
      noop: noop,
      Sparkline: Sparkline
    }
  };
})();
