/*
 * İşlemler: bu bilgisayarda çalışan programlar, kendi ikonlarıyla; CPU / RAM / GPU kullanımı.
 * Aynı programın işlemleri sunucuda tek satırda toplanır (Chrome ×32). Arka plandaki Windows hizmetleri gösterilmez.
 * Başlıktaki CPU / RAM / GPU'ya dokununca o sütuna göre sıralar. Satıra dokununca "Görevi sonlandır" sorulur.
 * Görünüm: tek sütun (her satırda ad + CPU/RAM/GPU, üstte sütun başlıkları) ya da çift sütun
 * (iki kat program: ilkler solda, sonrakiler sağda; her satırda ad ve altında etiketli değerler).
 * Başlıktaki "1 sütun / 2 sütun" düğmesi değiştirir; seçim bu cihazda saklanır.
 * Değerler programın TÜM işlemlerinin toplamıdır (Chrome'un 100 işlemi → tek toplam RAM).
 * props: label, sort ("cpu" | "ram" | "gpu"), columns ("1" | "2")
 * Topic "processes": { cpu, ram, ramTotal, gpu, cores, allowKill, items: [{ key, name, count, cpu, ram, gpu, icon, kill }] }
 * Komut: process.kill { key }. ES5.
 */
(function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var h = PC.widgets.helpers;
  var ACCENT = '#22d3ee';
  var HUES = ['#4f8cff', '#3ecf8e', '#a78bfa', '#f472b6', '#ff8a5c', '#22d3ee', '#f5c542'];
  var COLUMNS = [
    { key: 'cpu', label: 'CPU' },
    { key: 'ram', label: 'RAM' },
    { key: 'gpu', label: 'GPU' }
  ];

  function tr(text) { return String(text).replace('.', ','); }

  function percent(v) {
    if (v === null || v === undefined) { return '—'; }
    if (v < 0.1) { return '0'; }
    return tr(v < 10 ? v.toFixed(1) : Math.round(v));
  }

  /** MB → "812 MB" / "1,4 GB". */
  function memory(mb) {
    if (mb === null || mb === undefined) { return { text: '—', unit: '' }; }
    if (mb < 1000) { return { text: String(Math.round(mb)), unit: 'MB' }; }
    var gb = mb / 1024;
    return { text: tr(gb.toFixed(gb < 10 ? 1 : 0)), unit: 'GB' };
  }

  function tone(v, warn, crit) {
    return v >= crit ? 'crit' : (v >= warn ? 'warn' : 'ok');
  }

  PC.widgets.register('processes', function (ctx) {
    var store = ctx.store;
    var conn = ctx.conn;
    var props = ctx.props;
    var sort = props.sort === 'ram' || props.sort === 'gpu' ? props.sort : 'cpu';
    var root = h.card(ctx, 'w-procs');
    var parts = h.header(root, ACCENT);
    util.setText(parts.label, props.label || 'İşlemler');
    var count = el('span', 'w-sub', parts.head);
    var defaultMode = String(props.columns) === '2' ? 'double' : 'single';
    var modeKey = 'deckos.procs.cols.' + (ctx.def.id || 'w') + '.' + defaultMode;
    var mode = util.storageGet(modeKey) || defaultMode;
    var modeBtn = el('span', 'w-procs-mode no-swipe', parts.head);
    util.onTap(modeBtn, function () {
      mode = mode === 'double' ? 'single' : 'double';
      util.storageSet(modeKey, mode);
      applyMode();
    });

    // Özet: üç sütun başlığı aynı zamanda sıralama düğmesi.
    var summary = el('div', 'w-procs-sum', root);
    var heads = {};
    for (var c = 0; c < COLUMNS.length; c++) {
      (function (col) {
        var cell = el('div', 'w-procs-stat', summary);
        var top = el('div', 'w-procs-stat-top', cell);
        el('span', 'w-procs-stat-label', top, col.label);
        var value = el('span', 'w-procs-stat-value', top, '—');
        var unit = el('span', 'w-procs-stat-unit', top);
        var meter = el('div', 'w-procs-meter', cell);
        var fill = el('div', 'w-procs-meter-fill', meter);
        heads[col.key] = { cell: cell, value: value, unit: unit, fill: fill };
        util.onTap(cell, function () {
          sort = col.key;
          render();
        });
      })(COLUMNS[c]);
    }

    // Tek satır görünümünde sütun başlıkları (sütunlarla aynı genişlikte).
    var cols = el('div', 'w-procs-cols', root);
    el('span', 'w-procs-cols-name', cols, 'Program');
    el('span', 'w-proc-val w-proc-cpu', cols, 'CPU');
    el('span', 'w-proc-val w-proc-ram', cols, 'RAM');
    el('span', 'w-proc-val w-proc-gpu', cols, 'GPU');

    var list = el('div', 'w-procs-list', root);
    var columns = [el('div', 'w-procs-col', list), el('div', 'w-procs-col w-procs-col-2', list)];
    var empty = el('div', 'w-note', root);
    var pools = [[], []];
    var data = null;
    var capacity = 0;
    var confirmBox = null;
    var confirmTimer = null;

    function makeRow(column) {
      var row = { key: null, item: null, icon: '' };
      row.el = el('div', 'w-proc', columns[column]);
      row.fill = el('div', 'w-proc-fill', row.el);
      var badge = el('div', 'w-proc-icon', row.el);
      row.img = el('img', 'w-proc-img', badge);
      row.img.alt = '';
      row.initial = el('span', 'w-proc-initial', badge);
      row.badge = badge;
      var text = el('div', 'w-proc-text', row.el);
      var line = el('div', 'w-proc-line', text);
      row.name = el('span', 'w-proc-name', line);
      row.count = el('span', 'w-proc-count', line);
      // Çift sütun görünümünde adın altında: etiketli değerler.
      var meta = el('div', 'w-proc-meta', text);
      row.mCpu = metaCell(meta, 'CPU', 'cpu');
      row.mRam = metaCell(meta, 'RAM', 'ram');
      row.mGpu = metaCell(meta, 'GPU', 'gpu');
      row.cpu = el('span', 'w-proc-val w-proc-cpu', row.el);
      row.ram = el('span', 'w-proc-val w-proc-ram', row.el);
      row.gpu = el('span', 'w-proc-val w-proc-gpu', row.el);
      util.on(row.img, 'error', function () { util.toggleClass(row.badge, 'no-icon', true); });
      util.on(row.img, 'load', function () { util.toggleClass(row.badge, 'no-icon', false); });
      util.onTap(row.el, function () { if (row.item) { ask(row.item); } });
      return row;
    }

    function metaCell(parent, label, key) {
      var cell = el('span', 'w-proc-meta-cell w-proc-meta-' + key, parent);
      el('span', 'w-proc-meta-label', cell, label);
      return el('span', 'w-proc-meta-value', cell);
    }

    function applyMode() {
      util.toggleClass(root, 'is-double', mode === 'double');
      util.setText(modeBtn, mode === 'double' ? '2 sütun' : '1 sütun');
      capacity = 0;
      resize();
      render();
    }

    // Sakin sıralama: değerler her 2 saniyede gelir ama sıra yumuşatılmış değerlere göre ve en sık
    // REORDER_EVERY ölçümde bir değişir. Sıralama sütunu değişince hemen yeniden dizilir.
    var REORDER_EVERY = 3;
    var smooth = {};
    var order = null;
    var orderSort = null;
    var ticks = 0;

    function smoothen(items) {
      var next = {};
      for (var i = 0; i < items.length; i++) {
        var it = items[i];
        var old = smooth[it.key];
        next[it.key] = old ? {
          cpu: old.cpu * 0.6 + (it.cpu || 0) * 0.4,
          gpu: old.gpu * 0.6 + (it.gpu || 0) * 0.4,
          ram: old.ram * 0.6 + (it.ram || 0) * 0.4
        } : { cpu: it.cpu || 0, gpu: it.gpu || 0, ram: it.ram || 0 };
      }
      smooth = next;
      ticks++;
    }

    function sorted(items) {
      var byKey = {};
      for (var i = 0; i < items.length; i++) { byKey[items[i].key] = items[i]; }
      if (!order || orderSort !== sort || ticks % REORDER_EVERY === 0) {
        var copy = items.slice(0);
        copy.sort(function (a, b) {
          var sa = smooth[a.key] || a;
          var sb = smooth[b.key] || b;
          var x = sb[sort] || 0;
          var y = sa[sort] || 0;
          return x !== y ? x - y : (sb.cpu || 0) - (sa.cpu || 0);
        });
        order = [];
        for (var j = 0; j < copy.length; j++) { order.push(copy[j].key); }
        orderSort = sort;
      }
      // Eski sıra korunur; kapanan programlar çıkar, yeni açılanlar sona eklenir (sonraki dizilişte yerini alır).
      var out = [];
      var seen = {};
      for (var k = 0; k < order.length; k++) {
        if (byKey.hasOwnProperty(order[k])) { out.push(byKey[order[k]]); seen[order[k]] = true; }
      }
      for (var n = 0; n < items.length; n++) {
        if (!seen[items[n].key]) { out.push(items[n]); }
      }
      return out;
    }

    function fillRow(row, item, index, maxRam) {
      row.item = item;
      util.toggleClass(row.el, 'is-hidden', false);
      util.toggleClass(row.el, 'can-kill', !!item.kill);
      if (row.key !== item.key) {
        row.key = item.key;
        util.setText(row.name, item.name);
        util.setText(row.initial, item.name.charAt(0).toUpperCase());
        row.badge.style.backgroundColor = HUES[index % HUES.length];
        util.toggleClass(row.badge, 'no-icon', !item.icon);
      }
      var src = item.icon ? conn.httpBase() + item.icon : '';
      if (row.icon !== src) {
        row.icon = src;
        if (src) { row.img.src = src; } else { row.img.removeAttribute('src'); }
      }
      // Birden çok işlem: değerler hepsinin toplamı.
      util.setText(row.count, item.count > 1 ? item.count + ' işlem' : '');
      var cpuText = percent(item.cpu) + '%';
      var m = memory(item.ram);
      var gpuText = item.gpu === null || item.gpu === undefined ? '—' : percent(item.gpu) + '%';
      util.setText(row.cpu, cpuText);
      util.setText(row.ram, m.text + ' ' + m.unit);
      util.setText(row.gpu, gpuText);
      util.setText(row.mCpu, cpuText);
      util.setText(row.mRam, m.text + ' ' + m.unit);
      util.setText(row.mGpu, gpuText);
      row.mCpu.className = 'w-proc-meta-value tone-' + tone(item.cpu, 25, 60);
      row.mGpu.className = 'w-proc-meta-value tone-' + tone(item.gpu || 0, 40, 80);
      row.cpu.className = 'w-proc-val w-proc-cpu tone-' + tone(item.cpu, 25, 60);
      row.gpu.className = 'w-proc-val w-proc-gpu tone-' + tone(item.gpu || 0, 40, 80);
      // Satırın arkasındaki ince doluluk: seçili sütunun oranı (RAM'de listedeki en büyüğe göre).
      var ratio = sort === 'ram' ? (maxRam > 0 ? item.ram / maxRam : 0) : Math.min(1, (item[sort] || 0) / 100);
      row.fill.style.width = Math.round(ratio * 100) + '%';
    }

    function render() {
      for (var k in heads) {
        if (heads.hasOwnProperty(k)) { util.toggleClass(heads[k].cell, 'is-active', k === sort); }
      }
      util.toggleClass(root, 'sort-cpu', sort === 'cpu');
      util.toggleClass(root, 'sort-ram', sort === 'ram');
      util.toggleClass(root, 'sort-gpu', sort === 'gpu');
      if (!data) {
        util.setText(empty, 'Ölçülüyor…');
        return;
      }

      var hasGpu = data.gpu !== null && data.gpu !== undefined;
      util.toggleClass(root, 'no-gpu', !hasGpu);
      if (!hasGpu && sort === 'gpu') { sort = 'cpu'; }

      util.setText(heads.cpu.value, percent(data.cpu));
      util.setText(heads.cpu.unit, '%');
      heads.cpu.fill.style.width = Math.min(100, data.cpu) + '%';
      var used = memory(data.ram);
      var total = memory(data.ramTotal);
      util.setText(heads.ram.value, used.text);
      util.setText(heads.ram.unit, '/ ' + total.text + ' ' + total.unit);
      heads.ram.fill.style.width = (data.ramTotal ? Math.round(data.ram * 100 / data.ramTotal) : 0) + '%';
      util.setText(heads.gpu.value, hasGpu ? percent(data.gpu) : '—');
      util.setText(heads.gpu.unit, hasGpu ? '%' : '');
      heads.gpu.fill.style.width = (hasGpu ? Math.min(100, data.gpu) : 0) + '%';

      var items = sorted(data.items || []);
      util.setText(count, items.length ? items.length + ' program' : '');
      util.setText(empty, items.length ? '' : 'Çalışan program yok');
      var maxRam = 0;
      for (var i = 0; i < items.length; i++) { if (items[i].ram > maxRam) { maxRam = items[i].ram; } }

      // Sütun başına "capacity" satır; çift sütunda sol sütun dolunca sağa geçer.
      var per = capacity || 8;
      var colCount = mode === 'double' ? 2 : 1;
      for (var c = 0; c < 2; c++) {
        var pool = pools[c];
        var shownInCol = c < colCount ? Math.max(0, Math.min(per, items.length - c * per)) : 0;
        while (pool.length < shownInCol) { pool.push(makeRow(c)); }
        for (var j = 0; j < pool.length; j++) {
          if (j < shownInCol) {
            fillRow(pool[j], items[c * per + j], c * per + j, maxRam);
          } else {
            pool[j].item = null;
            util.toggleClass(pool[j].el, 'is-hidden', true);
          }
        }
      }
    }

    // ------------------------------------------------------------ görevi sonlandır

    function closeConfirm() {
      if (confirmTimer) { clearTimeout(confirmTimer); confirmTimer = null; }
      if (confirmBox) {
        root.removeChild(confirmBox);
        confirmBox = null;
      }
    }

    function ask(item) {
      closeConfirm();
      if (!item.kill) {
        if (PC.toast && data && !data.allowKill) { PC.toast('Görevi sonlandırma ayarlardan kapalı'); }
        return;
      }
      if (!conn.canCommand()) {
        if (PC.toast) { PC.toast('Önce bu cihazı eşleştirin'); }
        return;
      }

      confirmBox = el('div', 'w-procs-confirm no-swipe', root);
      var panel = el('div', 'w-procs-confirm-panel', confirmBox);
      var badge = el('div', 'w-proc-icon w-procs-confirm-icon', panel);
      var img = el('img', 'w-proc-img', badge);
      el('span', 'w-proc-initial', badge, item.name.charAt(0).toUpperCase());
      badge.style.backgroundColor = HUES[0];
      if (item.icon) { img.src = conn.httpBase() + item.icon; } else { util.toggleClass(badge, 'no-icon', true); }
      util.on(img, 'error', function () { util.toggleClass(badge, 'no-icon', true); });
      el('div', 'w-procs-confirm-title', panel, item.name);
      el('div', 'w-procs-confirm-text', panel,
        (item.count > 1 ? item.count + ' işlemin tamamı' : 'Program') + ' kapatılacak. Kaydedilmemiş işler kaybolabilir.');
      var buttons = el('div', 'w-procs-confirm-buttons', panel);
      var cancel = el('div', 'w-procs-btn', buttons, 'Vazgeç');
      var kill = el('div', 'w-procs-btn w-procs-btn-danger', buttons, 'Görevi sonlandır');
      util.onTap(cancel, closeConfirm);
      util.on(confirmBox, 'click', function (e) { if (e.target === confirmBox) { closeConfirm(); } });
      util.onTap(kill, function () {
        if (util.hasClass(kill, 'is-busy')) { return; }
        util.toggleClass(kill, 'is-busy', true);
        util.setText(kill, 'Kapatılıyor…');
        conn.command('process.kill', { key: item.key }, function (result) {
          closeConfirm();
          if (!PC.toast) { return; }
          if (result.ok) {
            PC.toast(item.name + ' kapatıldı', 'ok');
          } else {
            PC.toast((result.error && result.error.message) || 'Kapatılamadı', 'error');
          }
        });
      });
      // Unutulan onay penceresi kendiliğinden kapansın.
      confirmTimer = setTimeout(closeConfirm, 8000);
    }

    // ------------------------------------------------------------ boyut

    function resize() {
      var cw = root.offsetWidth;
      util.toggleClass(root, 'is-narrow', cw > 0 && cw < 300);
      util.toggleClass(root, 'is-wide', cw >= 520);
      var available = list.clientHeight;
      if (!available) { return; }
      // Satır yüksekliği yazı boyutuna ve görünüme bağlı: sol sütundaki bir satırla ölç.
      var rows = pools[0];
      if (!rows.length) { rows.push(makeRow(0)); }
      var visible = null;
      for (var i = 0; i < rows.length && !visible; i++) { if (rows[i].el.offsetHeight) { visible = rows[i]; } }
      if (!visible) { util.toggleClass(rows[0].el, 'is-hidden', false); visible = rows[0]; }
      var rowHeight = visible.el.offsetHeight || 32;
      var next = Math.max(1, Math.floor(available / rowHeight));
      if (next !== capacity) {
        capacity = next;
        render();
      }
    }

    function apply(value) {
      data = value || null;
      if (data && data.items) { smoothen(data.items); }
      render();
    }

    var off = store.on('state:processes', apply);
    if (store.states.hasOwnProperty('processes')) { data = store.states.processes || null; }
    applyMode();

    return {
      topics: ['processes'],
      resize: resize,
      setVisible: h.noop,
      destroy: function () { closeConfirm(); off(); }
    };
  });
})();
