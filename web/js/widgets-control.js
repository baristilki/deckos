/*
 * Kontrol widget'ları: medya ("media") ve AI kota ("ai"). ES5.
 * Ortak yardımcılar widgets.js'ten (PC.widgets.helpers).
 */
(function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var h = PC.widgets.helpers;
  var register = PC.widgets.register;

  var MONTHS_SHORT = ['Oca', 'Şub', 'Mar', 'Nis', 'May', 'Haz', 'Tem', 'Ağu', 'Eyl', 'Eki', 'Kas', 'Ara'];

  // ---------------------------------------------------------------- biçimlendirme

  function pad2(n) { return n < 10 ? '0' + n : String(n); }

  /** 1126868 → "1,13 M", 359260 → "359 K". */
  function tokens(n) {
    if (n === null || n === undefined) { return '—'; }
    if (n >= 1e6) { return (n / 1e6).toFixed(n >= 1e7 ? 1 : 2).replace('.', ',') + ' M'; }
    if (n >= 1e3) { return Math.round(n / 1e3) + ' K'; }
    return String(n);
  }

  /** 61 dk → "1 sa 1 dk", 2 gün 3 sa → "2 gün 3 sa". */
  function duration(ms) {
    if (ms <= 0) { return 'şimdi'; }
    var minutes = Math.floor(ms / 60000);
    if (minutes < 1) { return '1 dk\'dan az'; }
    var days = Math.floor(minutes / 1440);
    var hours = Math.floor((minutes % 1440) / 60);
    var mins = minutes % 60;
    if (days > 0) { return days + ' gün' + (hours ? ' ' + hours + ' sa' : ''); }
    if (hours > 0) { return hours + ' sa' + (mins ? ' ' + mins + ' dk' : ''); }
    return mins + ' dk';
  }

  /** Bugünse "18:00", değilse "2 Ara 18:00". */
  function clock(ms) {
    var d = new Date(ms);
    var now = new Date();
    var time = pad2(d.getHours()) + ':' + pad2(d.getMinutes());
    if (d.toDateString() === now.toDateString()) { return time; }
    return d.getDate() + ' ' + MONTHS_SHORT[d.getMonth()] + ' ' + time;
  }

  function ago(ms) {
    var diff = util.serverNow() - ms;
    if (diff < 60000) { return 'az önce'; }
    return duration(diff) + ' önce';
  }

  /** 125.4 sn → "2:05", 3725 → "1:02:05". */
  function mediaTime(seconds) {
    if (seconds === null || seconds === undefined || isNaN(seconds)) { return '--:--'; }
    var s = Math.max(0, Math.floor(seconds));
    var hours = Math.floor(s / 3600);
    var m = Math.floor((s % 3600) / 60);
    var sec = s % 60;
    return (hours ? hours + ':' + pad2(m) : String(m)) + ':' + pad2(sec);
  }

  function touchX(e) {
    if (e.changedTouches && e.changedTouches.length) { return e.changedTouches[0].clientX; }
    if (e.touches && e.touches.length) { return e.touches[0].clientX; }
    return e.clientX;
  }

  function ratioAt(node, x) {
    var rect = node.getBoundingClientRect();
    return rect.width ? Math.max(0, Math.min(1, (x - rect.left) / rect.width)) : 0;
  }

  /** Anahtar/değer satırları (liste widget'ıyla aynı görünüm). */
  function rows(parent) {
    var box = el('div', 'w-rows', parent);
    var cache = {};
    return {
      set: function (items) {
        for (var i = 0; i < items.length; i++) {
          var key = items[i][0];
          var r = cache[key];
          if (!r) {
            var row = el('div', 'w-row', box);
            r = cache[key] = {
              row: row,
              label: el('span', 'w-row-label', row, key),
              value: el('span', 'w-row-value w-row-text', row)
            };
          }
          util.setText(r.value, items[i][1]);
          r.row.style.display = '';
          r.used = true;
        }
        for (var k in cache) {
          if (cache.hasOwnProperty(k)) {
            if (!cache[k].used) { cache[k].row.style.display = 'none'; }
            cache[k].used = false;
          }
        }
      }
    };
  }

  // ---------------------------------------------------------------- medya

  /*
   * Çalan medya: kapak, başlık, sanatçı, ilerleme (dokunarak sar), önceki/oynat/sonraki, ses kaydırıcısı.
   * props: volume (false = ses satırını gizle)
   */
  register('media', function (ctx) {
    var store = ctx.store;
    var conn = ctx.conn;
    var props = ctx.props;
    var root = h.card(ctx, 'w-media is-empty');

    var art = el('div', 'w-media-art', root);
    var artIcon = el('div', 'w-media-art-icon', art);
    h.setIcon(artIcon, 'music');

    var info = el('div', 'w-media-info', root);
    var app = el('div', 'w-media-app', info);
    var appDot = el('span', 'w-dot', app);
    var appName = el('span', 'w-label', app, 'Medya');
    appDot.style.backgroundColor = '#1db954';
    var title = el('div', 'w-media-title', info, 'Çalan bir şey yok');
    var artist = el('div', 'w-media-artist', info);

    var progress = el('div', 'w-media-progress', info);
    var bar = el('div', 'w-media-bar', progress);
    var barFill = el('div', 'w-media-bar-fill', bar);
    var times = el('div', 'w-media-times', progress);
    var timePos = el('span', null, times, '--:--');
    var timeDur = el('span', null, times, '--:--');

    var controls = el('div', 'w-media-controls', info);
    var btnPrev = el('div', 'w-mbtn', controls);
    var btnPlay = el('div', 'w-mbtn w-mbtn-main', controls);
    var btnNext = el('div', 'w-mbtn', controls);
    h.setIcon(btnPrev, 'prev');
    h.setIcon(btnPlay, 'play');
    h.setIcon(btnNext, 'next');

    var volume = el('div', 'w-media-volume', info);
    var volIcon = el('div', 'w-vol-icon', volume);
    var volTrack = el('div', 'w-vol-track', volume);
    var volFill = el('div', 'w-vol-fill', volTrack);
    var volKnob = el('div', 'w-vol-knob', volTrack);
    var volText = el('div', 'w-vol-text', volume, '—');
    h.setIcon(volIcon, 'volume');
    if (props.volume === false) { volume.style.display = 'none'; }

    var media = null;
    var lastCover = null;
    var tickTimer = null;

    function command(action, args) {
      conn.command(action, args || {}, function (result) {
        if (!result.ok && result.error && result.error.code !== 'unauthorized' && window.console) {
          console.warn('[pc] ' + action + ': ' + result.error.message);
        }
      });
    }

    // -------- çalan medya

    function applyMedia(data) {
      media = data;
      var active = !!(data && data.active);
      util.toggleClass(root, 'is-empty', !active);
      util.setText(appName, active && data.app ? data.app : 'Medya');
      util.setText(title, active ? (data.title || 'Bilinmeyen parça') : 'Çalan bir şey yok');
      util.setText(artist, active ? (data.artist || data.album || '') : 'Spotify, YouTube ya da bir oynatıcı başlatın');

      var cover = active && data.cover ? conn.httpBase() + data.cover : null;
      if (cover !== lastCover) {
        lastCover = cover;
        art.style.backgroundImage = cover ? 'url("' + cover + '")' : '';
        util.toggleClass(art, 'has-cover', !!cover);
      }

      var playing = active && data.status === 'playing';
      h.setIcon(btnPlay, playing ? 'pause' : 'play');
      util.toggleClass(btnPrev, 'is-disabled', !(active && data.canPrevious));
      util.toggleClass(btnNext, 'is-disabled', !(active && data.canNext));
      util.toggleClass(btnPlay, 'is-disabled', !(active && data.canPlayPause));
      util.toggleClass(progress, 'can-seek', !!(active && data.canSeek));
      progress.style.visibility = active && data.duration ? 'visible' : 'hidden';

      updatePosition();
      if (tickTimer) { clearInterval(tickTimer); tickTimer = null; }
      if (playing) { tickTimer = setInterval(updatePosition, 500); }
    }

    /** Sunucu konumu ara ara bildirir; çalarken aradaki süre burada ileri sayılır. */
    function currentPosition() {
      if (!media || media.position === null || media.position === undefined) { return null; }
      var pos = media.position;
      if (media.status === 'playing' && media.positionAt) {
        pos += (util.serverNow() - media.positionAt) / 1000;
      }
      return media.duration ? Math.min(pos, media.duration) : pos;
    }

    function updatePosition() {
      if (!ctx.isVisible() && tickTimer) { return; }
      var pos = currentPosition();
      var dur = media ? media.duration : null;
      util.setText(timePos, mediaTime(pos));
      util.setText(timeDur, mediaTime(dur));
      barFill.style.width = pos !== null && dur ? (pos / dur * 100).toFixed(2) + '%' : '0';
    }

    util.onTap(btnPrev, function () { if (media && media.canPrevious) { command('media.previous'); } });
    util.onTap(btnNext, function () { if (media && media.canNext) { command('media.next'); } });
    util.onTap(btnPlay, function () {
      if (!media || !media.canPlayPause) { return; }
      // İyimser: ikon hemen değişsin, gerçek durum sunucudan gelince düzelir.
      h.setIcon(btnPlay, media.status === 'playing' ? 'play' : 'pause');
      command('media.playPause');
    });
    util.onTap(bar, function (e) {
      if (!media || !media.canSeek || !media.duration) { return; }
      var seconds = ratioAt(bar, touchX(e)) * media.duration;
      barFill.style.width = (seconds / media.duration * 100).toFixed(2) + '%';
      command('media.seek', { seconds: Math.round(seconds) });
    });

    // -------- ses kaydırıcısı

    var audioState = null;
    var dragging = false;
    var holdUntil = 0;      // sürükleme bitince sunucudan gelen eski değerler kaydırıcıyı geri çekmesin
    var lastSent = 0;
    var pendingValue = null;
    var sendTimer = null;

    function showVolume(value, muted) {
      var v = Math.max(0, Math.min(100, Math.round(value)));
      volFill.style.width = v + '%';
      volKnob.style.left = v + '%';
      util.setText(volText, muted ? 'Sessiz' : v + '%');
      util.toggleClass(volume, 'is-muted', !!muted);
      h.setIcon(volIcon, muted || v === 0 ? 'volume-off' : 'volume');
    }

    function applyAudio(data) {
      audioState = data;
      if (!data || dragging || util.now() < holdUntil) { return; }
      showVolume(data.volume, data.muted);
    }

    /** Sürüklerken en fazla 100 ms'de bir gönder; son değer her zaman gider. */
    function sendVolume(value, final) {
      pendingValue = value;
      var wait = 100 - (util.now() - lastSent);
      if (final || wait <= 0) {
        if (sendTimer) { clearTimeout(sendTimer); sendTimer = null; }
        lastSent = util.now();
        command('audio.setVolume', { value: pendingValue });
      } else if (!sendTimer) {
        sendTimer = setTimeout(function () {
          sendTimer = null;
          lastSent = util.now();
          command('audio.setVolume', { value: pendingValue });
        }, wait);
      }
    }

    function dragTo(x, final) {
      var value = Math.round(ratioAt(volTrack, x) * 100);
      showVolume(value, false);
      sendVolume(value, final);
    }

    util.on(volTrack, 'touchstart', function (e) {
      dragging = true;
      util.toggleClass(volume, 'is-dragging', true);
      dragTo(touchX(e), false);
    }, true);
    util.on(volTrack, 'touchmove', function (e) {
      if (!dragging) { return; }
      if (e.cancelable) { e.preventDefault(); }
      dragTo(touchX(e), false);
    }, false);
    util.on(volTrack, 'touchend', function (e) {
      if (!dragging) { return; }
      dragging = false;
      holdUntil = util.now() + 700;
      util.toggleClass(volume, 'is-dragging', false);
      dragTo(touchX(e), true);
      if (e.cancelable) { e.preventDefault(); }
    }, false);

    // Fare (PC'de test ve masaüstü tarayıcı)
    function onMouseMove(e) { if (dragging) { dragTo(e.clientX, false); } }
    function onMouseUp(e) {
      if (!dragging) { return; }
      dragging = false;
      holdUntil = util.now() + 700;
      util.toggleClass(volume, 'is-dragging', false);
      dragTo(e.clientX, true);
      util.off(document, 'mousemove', onMouseMove);
      util.off(document, 'mouseup', onMouseUp);
    }
    util.on(volTrack, 'mousedown', function (e) {
      dragging = true;
      util.toggleClass(volume, 'is-dragging', true);
      dragTo(e.clientX, false);
      util.on(document, 'mousemove', onMouseMove);
      util.on(document, 'mouseup', onMouseUp);
    });

    util.onTap(volIcon, function () { command('audio.toggleMute'); });

    // -------- boyut: kapak kare kalsın; dar/uzun kartta kapak üste geçer

    function resize() {
      var tall = root.offsetHeight > root.offsetWidth * 1.15;
      util.toggleClass(root, 'is-tall', tall);
      if (tall) {
        art.style.width = '';
        art.style.height = art.offsetWidth + 'px';
      } else {
        art.style.height = '';
        art.style.width = art.offsetHeight + 'px';
      }
      updatePosition();
    }

    var offMedia = store.on('state:media', applyMedia);
    var offAudio = store.on('state:audio', applyAudio);
    if (store.states.hasOwnProperty('media')) { applyMedia(store.states.media); }
    if (store.states.hasOwnProperty('audio')) { applyAudio(store.states.audio); }

    return {
      topics: ['media', 'audio'],
      resize: resize,
      setVisible: h.noop,
      destroy: function () {
        offMedia();
        offAudio();
        if (tickTimer) { clearInterval(tickTimer); }
        if (sendTimer) { clearTimeout(sendTimer); }
        util.off(document, 'mousemove', onMouseMove);
        util.off(document, 'mouseup', onMouseUp);
      }
    };
  });

  // ---------------------------------------------------------------- AI kota

  var CLAUDE_COLOR = '#e8845c';
  var CODEX_COLOR = '#10b981';

  function usageColor(percent) {
    if (percent >= 90) { return '#ff5c6c'; }
    if (percent >= 70) { return '#ffb547'; }
    return null;
  }

  function windowName(minutes) {
    if (!minutes) { return 'Pencere'; }
    if (minutes === 300) { return '5 saatlik pencere'; }
    if (minutes === 10080) { return 'Haftalık'; }
    if (minutes >= 43000 && minutes <= 44700) { return '30 günlük'; }
    if (minutes % 1440 === 0) { return (minutes / 1440) + ' günlük'; }
    if (minutes % 60 === 0) { return (minutes / 60) + ' saatlik'; }
    return minutes + ' dk';
  }

  function planName(plan) {
    if (!plan) { return ''; }
    return plan.charAt(0).toUpperCase() + plan.slice(1);
  }

  /*
   * props: provider ("claude" | "codex")
   */
  register('ai', function (ctx) {
    var store = ctx.store;
    var provider = ctx.props.provider === 'codex' ? 'codex' : 'claude';
    var accent = provider === 'codex' ? CODEX_COLOR : CLAUDE_COLOR;
    var root = h.card(ctx, 'w-ai w-ai-' + provider);
    var parts = h.header(root, accent);
    util.setText(parts.label, provider === 'codex' ? 'Codex' : 'Claude Code');
    var sub = el('span', 'w-sub', parts.head);

    var main = el('div', 'w-ai-main', root);
    var valueRow = el('div', 'w-value', main);
    var num = el('span', 'w-num', valueRow, '—');
    var unit = el('span', 'w-unit', valueRow);
    var caption = el('div', 'w-ai-caption', main);

    var meter = el('div', 'w-ai-meter', root);
    var meterHead = el('div', 'w-ai-meter-head', meter);
    var meterLabel = el('span', null, meterHead);
    var meterValue = el('span', null, meterHead);
    var meterTrack = el('div', 'w-ai-track', meter);
    var meterFill = el('div', 'w-ai-fill', meterTrack);

    var meter2 = el('div', 'w-ai-meter', root);
    var meter2Head = el('div', 'w-ai-meter-head', meter2);
    var meter2Label = el('span', null, meter2Head);
    var meter2Value = el('span', null, meter2Head);
    var meter2Fill = el('div', 'w-ai-fill', el('div', 'w-ai-track', meter2));

    var details = rows(root);
    var last = null;

    function setMeter(fill, percent, color) {
      fill.style.width = Math.max(0, Math.min(100, percent)).toFixed(1) + '%';
      fill.style.backgroundColor = color;
    }

    function renderClaude(c) {
      if (!c) {
        util.setText(num, '—');
        util.setText(unit, '');
        util.setText(caption, 'Claude Code kayıtları bulunamadı');
        meter.style.display = meter2.style.display = 'none';
        details.set([]);
        return;
      }

      util.setText(sub, c.model ? c.model.replace(/^claude-/, '') : '');
      meter2.style.display = 'none';

      if (c.active) {
        if (c.percent !== null && c.percent !== undefined) {
          util.setText(num, '%' + Math.round(c.percent));
          util.setText(unit, '');
          num.style.color = usageColor(c.percent) || '';
        } else {
          var t = tokens(c.tokens).split(' ');
          util.setText(num, t[0]);
          util.setText(unit, (t[1] ? t[1] + ' ' : '') + 'token');
          num.style.color = '';
        }
        util.setText(caption, c.messages + ' mesaj · bu pencerede');

        // Pencerenin ne kadarı geçti (limit bilinmediği için zaman ilerlemesi gösterilir).
        var total = c.resetsAt - c.blockStart;
        var elapsed = Math.max(0, util.serverNow() - c.blockStart);
        meter.style.display = '';
        util.setText(meterLabel, '5 saatlik pencere');
        util.setText(meterValue, duration(c.resetsAt - util.serverNow()) + ' sonra sıfırlanır');
        setMeter(meterFill, elapsed / total * 100, accent);
      } else {
        util.setText(num, '—');
        util.setText(unit, '');
        num.style.color = '';
        util.setText(caption, 'Aktif pencere yok');
        meter.style.display = 'none';
      }

      var items = [];
      if (c.active) {
        items.push(['Sıfırlanma', clock(c.resetsAt)]);
        items.push(['Çıktı', tokens(c.outputTokens) + ' token']);
      }
      items.push(['Son 7 gün', tokens(c.weekTokens) + ' · ' + c.weekMessages + ' mesaj']);
      if (c.lastActivity) { items.push(['Son etkinlik', ago(c.lastActivity)]); }
      details.set(items);
    }

    function renderCodex(x) {
      if (!x || (!x.primary && !x.secondary)) {
        util.setText(num, '—');
        util.setText(unit, '');
        util.setText(caption, 'Codex kullanım bilgisi bulunamadı');
        meter.style.display = meter2.style.display = 'none';
        details.set([]);
        return;
      }

      util.setText(sub, planName(x.plan));
      var p = x.primary || x.secondary;
      var color = usageColor(p.usedPercent);
      util.setText(num, '%' + Math.round(p.usedPercent));
      util.setText(unit, 'kullanıldı');
      num.style.color = color || '';
      util.setText(caption, p.usedPercent >= 100 ? 'Limit doldu' : '%' + Math.round(100 - p.usedPercent) + ' kaldı');

      meter.style.display = '';
      util.setText(meterLabel, windowName(p.windowMinutes));
      util.setText(meterValue, p.resetsAt ? duration(p.resetsAt - util.serverNow()) + ' sonra sıfırlanır' : '');
      setMeter(meterFill, p.usedPercent, color || accent);

      var s = x.primary && x.secondary ? x.secondary : null;
      if (s) {
        meter2.style.display = '';
        util.setText(meter2Label, windowName(s.windowMinutes));
        util.setText(meter2Value, '%' + Math.round(s.usedPercent));
        setMeter(meter2Fill, s.usedPercent, usageColor(s.usedPercent) || accent);
      } else {
        meter2.style.display = 'none';
      }

      var items = [];
      if (p.resetsAt) { items.push(['Sıfırlanma', clock(p.resetsAt)]); }
      if (x.plan) { items.push(['Plan', planName(x.plan)]); }
      items.push(['Son güncelleme', ago(x.observedAt)]);
      details.set(items);
    }

    function render() {
      if (!last) { return; }
      if (provider === 'codex') { renderCodex(last.codex); } else { renderClaude(last.claude); }
    }

    function apply(data) {
      last = data;
      render();
    }

    // Geri sayımlar dakikada bir tazelensin.
    var timer = setInterval(function () { if (ctx.isVisible()) { render(); } }, 30000);
    var off = store.on('state:ai', apply);
    if (store.states.hasOwnProperty('ai')) { apply(store.states.ai); }

    return {
      topics: ['ai'],
      resize: h.noop,
      setVisible: h.noop,
      destroy: function () {
        off();
        clearInterval(timer);
      }
    };
  });
})();
