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
    util.toggleClass(progress, 'no-swipe', true);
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
      renderVolume();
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

    /**
     * Ses ikonu varsayılan olarak yalnız medyayı çalan programın sesini (ör. YouTube açık Chrome) kapatır;
     * oyun, Discord vb. duyulmaya devam eder. props.muteAll === true ise eskisi gibi bilgisayarın tüm sesi.
     */
    function mediaApp() {
      return props.muteAll !== true && media && media.active && media.audioApp ? media.audioApp : null;
    }

    var appMuteGuess = null;   // dokununca hemen göster; sunucudan gerçek durum gelince silinir
    function appMuted() {
      var app = mediaApp();
      if (!app) { return false; }
      if (appMuteGuess && appMuteGuess.app === app && util.now() < appMuteGuess.until) { return appMuteGuess.muted; }
      var list = audioState && audioState.mutedApps;
      if (!list) { return false; }
      for (var i = 0; i < list.length; i++) { if (list[i] === app) { return true; } }
      return false;
    }

    /**
     * Çalan programın mikserdeki kaydı (ör. YouTube açık Chrome): varsa ses çubuğu bilgisayarın genel sesini
     * değil yalnız o programın sesini gösterir ve değiştirir. Program o an ses çalmıyorsa (oturumu yoksa)
     * çubuk genel sese döner.
     */
    var mixerState = null;
    function appEntry() {
      var app = mediaApp();
      var apps = mixerState && mixerState.apps;
      if (!app || !apps) { return null; }
      for (var i = 0; i < apps.length; i++) { if (apps[i].key === app) { return apps[i]; } }
      return null;
    }

    function renderVolume() {
      if (!audioState || dragging || util.now() < holdUntil) { return; }
      var entry = appEntry();
      showVolume(entry ? entry.volume : audioState.volume, audioState.muted || appMuted());
    }

    function applyMixer(data) {
      mixerState = data;
      renderVolume();
    }

    function applyAudio(data) {
      audioState = data;
      appMuteGuess = null;
      renderVolume();
    }

    function sendLevel(value) {
      var entry = appEntry();
      if (entry) { command('audio.setAppVolume', { app: entry.key, value: value }); } else { command('audio.setVolume', { value: value }); }
    }

    /** Sürüklerken en fazla 100 ms'de bir gönder; son değer her zaman gider. */
    function sendVolume(value, final) {
      pendingValue = value;
      var wait = 100 - (util.now() - lastSent);
      if (final || wait <= 0) {
        if (sendTimer) { clearTimeout(sendTimer); sendTimer = null; }
        lastSent = util.now();
        sendLevel(pendingValue);
      } else if (!sendTimer) {
        sendTimer = setTimeout(function () {
          sendTimer = null;
          lastSent = util.now();
          sendLevel(pendingValue);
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

    util.onTap(volIcon, function () {
      var app = mediaApp();
      // Bilgisayarın sesi kapalıysa önce onu aç; yoksa kullanıcı ikona bastığı hâlde hiçbir şey duymaz.
      if (!app || (audioState && audioState.muted)) { command('audio.toggleMute'); return; }
      appMuteGuess = { app: app, muted: !appMuted(), until: util.now() + 1500 };
      renderVolume();
      conn.command('audio.toggleAppMute', { app: app }, function (result) {
        // Program o an ses çalmıyorsa (oturumu yok) tüm sese dön.
        if (!result.ok && result.error && result.error.code === 'no_session') {
          appMuteGuess = null;
          command('audio.toggleMute');
        }
      });
    });

    // -------- boyut: kapak kare kalsın; dar/uzun kartta kapak üste geçer

    /** Bilgi sütunu içeriği aşağı taşıyor mu (başlık, ilerleme, düğmeler, ses). */
    function overflows() {
      // Son görünen satırın (ses ya da düğmeler) alt kenarı bilgi sütununun altını aşıyor mu.
      // scrollHeight kullanılmaz: ses ikonunun dokunma payı birkaç piksel taşar ve yanıltır.
      var last = props.volume === false ? controls : volume;
      return last.getBoundingClientRect().bottom > info.getBoundingClientRect().bottom + 2;
    }

    function resize() {
      var w = root.offsetWidth;
      var hgt = root.offsetHeight;
      if (!w || !hgt) { return; }
      var tall = hgt > w * 1.15;
      util.toggleClass(root, 'is-tall', tall);
      util.toggleClass(root, 'is-compact', false);
      util.toggleClass(root, 'is-tiny', false);
      art.style.width = '';
      art.style.height = '';
      if (tall) {
        // Uzun kart: kapak üstte, ama kartın yarısından fazlasını yemesin; denetimlere yer kalsın.
        var side = Math.min(art.offsetWidth, Math.round(hgt * 0.42));
        art.style.width = side + 'px';
        art.style.height = side + 'px';
      } else {
        // Yatay kart: kapak kare, en fazla kartın %42'si; bilgi sütunu dar kalmasın.
        art.style.width = Math.min(art.offsetHeight, Math.round(w * 0.42)) + 'px';
      }
      // Ses/düğmeler sığmıyorsa önce sıkı düzen, o da sığmazsa küçük düzen.
      if (overflows()) {
        util.toggleClass(root, 'is-compact', true);
        if (overflows()) { util.toggleClass(root, 'is-tiny', true); }
      }
      updatePosition();
    }

    var offMedia = store.on('state:media', applyMedia);
    var offAudio = store.on('state:audio', applyAudio);
    // Program sesi için mikser listesi (yalnız "tüm ses" seçilmemişse; mikser yalnız izlenirken çalışır).
    var perApp = props.muteAll !== true && props.volume !== false;
    var offMixer = perApp ? store.on('state:mixer', applyMixer) : h.noop;
    if (store.states.hasOwnProperty('media')) { applyMedia(store.states.media); }
    if (store.states.hasOwnProperty('audio')) { applyAudio(store.states.audio); }
    if (perApp && store.states.hasOwnProperty('mixer')) { applyMixer(store.states.mixer); }

    return {
      topics: perApp ? ['media', 'audio', 'mixer'] : ['media', 'audio'],
      resize: resize,
      setVisible: h.noop,
      destroy: function () {
        offMedia();
        offAudio();
        offMixer();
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

      // Gerçek limitler (Claude Code durum satırından): 5 saatlik ve haftalık yüzde.
      var lim = c.limits;
      if (lim && (lim.fiveHour || lim.week)) {
        var main5 = lim.fiveHour || lim.week;
        var mainColor = usageColor(main5.usedPercent);
        util.setText(num, '%' + Math.round(main5.usedPercent));
        util.setText(unit, 'kullanıldı');
        num.style.color = mainColor || '';
        util.setText(caption, main5.usedPercent >= 100 ? 'Limit doldu'
          : (lim.fiveHour ? 'Saatlik limitin ' : 'Haftalık limitin ') + '%' + Math.round(100 - main5.usedPercent) + '\'i kaldı');

        meter.style.display = lim.fiveHour ? '' : 'none';
        if (lim.fiveHour) {
          util.setText(meterLabel, 'Saatlik (5 sa) · %' + Math.round(lim.fiveHour.usedPercent));
          util.setText(meterValue, lim.fiveHour.resetsAt ? duration(lim.fiveHour.resetsAt - util.serverNow()) + ' sonra sıfırlanır' : 'sıfırlandı');
          setMeter(meterFill, lim.fiveHour.usedPercent, usageColor(lim.fiveHour.usedPercent) || accent);
        }
        meter2.style.display = lim.week ? '' : 'none';
        if (lim.week) {
          util.setText(meter2Label, 'Haftalık · %' + Math.round(lim.week.usedPercent));
          util.setText(meter2Value, lim.week.resetsAt ? clock(lim.week.resetsAt) : 'sıfırlandı');
          setMeter(meter2Fill, lim.week.usedPercent, usageColor(lim.week.usedPercent) || accent);
        }

        var limItems = [];
        if (lim.fiveHour && lim.fiveHour.resetsAt) { limItems.push(['Saatlik sıfırlanma', clock(lim.fiveHour.resetsAt)]); }
        if (lim.week && lim.week.resetsAt) { limItems.push(['Haftalık sıfırlanma', clock(lim.week.resetsAt)]); }
        details.set(limItems);
        return;
      }

      // Gerçek yüzde yok (terminalde Claude Code açık değil): yerel kayıtlardan TAHMİN — açıkça öyle yazılır.
      num.style.color = '';
      if (c.active) {
        var t = tokens(c.tokens).split(' ');
        util.setText(num, t[0]);
        util.setText(unit, (t[1] ? t[1] + ' ' : '') + 'token');
        util.setText(caption, 'Tahmini · ' + c.messages + ' mesaj bu 5 saatte');
        var total = c.resetsAt - c.blockStart;
        var elapsed = Math.max(0, util.serverNow() - c.blockStart);
        meter.style.display = '';
        util.setText(meterLabel, 'Saatlik pencere (tahmini)');
        util.setText(meterValue, duration(c.resetsAt - util.serverNow()) + ' sonra sıfırlanır');
        setMeter(meterFill, elapsed / total * 100, accent);
      } else {
        util.setText(num, '—');
        util.setText(unit, '');
        util.setText(caption, 'Tahmini · aktif saatlik pencere yok');
        meter.style.display = 'none';
      }
      meter2.style.display = 'none';

      var estimate = [];
      if (c.active) { estimate.push(['Sıfırlanma', clock(c.resetsAt)]); }
      estimate.push(['Son 7 gün', tokens(c.weekTokens) + ' · ' + c.weekMessages + ' mesaj']);
      estimate.push(['Gerçek %', 'terminalde Claude Code açıkken']);
      details.set(estimate);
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

  // ---------------------------------------------------------------- kaydırıcı (genel)

  /**
   * Dokunma + fare ile sürüklenen 0–100 kaydırıcı.
   * opts: onInput(value) sürüklerken, onChange(value) bırakınca.
   * Döndürür: { set(value), isBusy() } — isBusy: sürükleniyor ya da yeni bırakıldı (sunucu değeri gelene kadar).
   */
  function touchY(e) {
    if (e.changedTouches && e.changedTouches.length) { return e.changedTouches[0].clientY; }
    if (e.touches && e.touches.length) { return e.touches[0].clientY; }
    return e.clientY;
  }

  /**
   * Yatay kaydırıcı. Dokunuşta yön kilidi: parmak ilk harekette dikey giderse kaydırıcı bırakılır ve
   * içinde bulunduğu liste (fanlar, ışıklar) yukarı-aşağı kayar; yatay giderse değer değişir.
   * Hareketsiz dokunuş (tıklama) değeri o noktaya ayarlar.
   */
  function slider(track, opts) {
    var dragging = false;
    var pending = false;
    var startX = 0;
    var startY = 0;
    var holdUntil = 0;
    // Sürüklerken sayfa kaydırması (layout.js) devreye girmesin.
    util.toggleClass(track, 'no-swipe', true);

    function valueAt(x) { return Math.round(ratioAt(track, x) * 100); }

    function start(x) {
      dragging = true;
      util.toggleClass(track, 'is-dragging', true);
      opts.onInput(valueAt(x));
    }

    function move(x) { if (dragging) { opts.onInput(valueAt(x)); } }

    function end(x) {
      if (!dragging) { return; }
      dragging = false;
      holdUntil = util.now() + 2500; // fan komutu ≈1 sn'de uygulanır; o sürede eski değer kaydırıcıyı çekmesin
      util.toggleClass(track, 'is-dragging', false);
      opts.onChange(valueAt(x));
    }

    util.on(track, 'touchstart', function (e) {
      if (e.touches && e.touches.length > 1) { pending = false; return; }
      pending = true;
      startX = touchX(e);
      startY = touchY(e);
    }, true);
    util.on(track, 'touchmove', function (e) {
      if (pending) {
        pending = false;
        // Dikey hareket: kaydırıcıya dokunma, liste kaysın (preventDefault yok).
        if (Math.abs(touchY(e) - startY) > Math.abs(touchX(e) - startX)) { return; }
        start(startX);
      }
      if (!dragging) { return; }
      if (e.cancelable) { e.preventDefault(); }
      move(touchX(e));
    }, false);
    util.on(track, 'touchend', function (e) {
      if (pending) {
        // Hareketsiz dokunuş: o noktaya ayarla.
        pending = false;
        start(touchX(e));
      }
      if (!dragging) { return; }
      if (e.cancelable) { e.preventDefault(); }
      end(touchX(e));
    }, false);
    util.on(track, 'touchcancel', function () {
      pending = false;
      if (dragging) {
        dragging = false;
        util.toggleClass(track, 'is-dragging', false);
      }
    }, false);

    function onMouseMove(e) { move(e.clientX); }
    function onMouseUp(e) {
      end(e.clientX);
      util.off(document, 'mousemove', onMouseMove);
      util.off(document, 'mouseup', onMouseUp);
    }
    util.on(track, 'mousedown', function (e) {
      start(e.clientX);
      util.on(document, 'mousemove', onMouseMove);
      util.on(document, 'mouseup', onMouseUp);
    });

    return {
      isBusy: function () { return dragging || util.now() < holdUntil; },
      release: function () {
        util.off(document, 'mousemove', onMouseMove);
        util.off(document, 'mouseup', onMouseUp);
      }
    };
  }

  // ---------------------------------------------------------------- fanlar

  var FAN_PRESETS = [
    ['auto', 'Oto'],
    ['quiet', 'Sessiz'],
    ['balanced', 'Dengeli'],
    ['performance', 'Performans'],
    ['max', 'Maks']
  ];

  /*
   * Anakart fan başlıkları: hazır ayarlar, fan başına devir + kaydırıcı + "Oto".
   * Kaydırıcının başındaki gölgeli bölge o fanın alt sınırı (pompa %60, CPU %25, kasa %20).
   */
  register('fans', function (ctx) {
    var store = ctx.store;
    var conn = ctx.conn;
    var root = h.card(ctx, 'w-fans');
    var parts = h.header(root, '#22d3ee');
    util.setText(parts.label, ctx.props.label || 'Fanlar');
    var sub = el('span', 'w-sub', parts.head);

    var alert = el('div', 'w-fans-alert', root);
    var presets = el('div', 'w-fans-presets', root);
    // Fan çoksa liste parmakla yukarı-aşağı kayar (app.js "is-scroll" içindeki kaydırmaya izin verir).
    var list = el('div', 'w-fans-list is-scroll', root);
    var empty = el('div', 'w-note', root);
    var rowsById = {};
    var last = null;
    var groups = ctx.props.groups && ctx.props.groups.length ? ctx.props.groups : null;
    // Yalnız Lian Li kartı: hazır ayarlar (tüm fanları değiştirir) ve anakart "yalnız izleme" uyarısı gizli.
    var lianOnly = !!(groups && groups.length === 1 && groups[0] === 'lianli');
    if (lianOnly && !ctx.props.label) { util.setText(parts.label, 'Lian Li'); }
    // Hazır ayarlar yalnız bu kartın fanlarına: Lian Li kartı → "lianli", anakart kartı → "board".
    var presetGroup = lianOnly ? 'lianli' : (groups ? 'board' : null);

    function command(action, args) {
      conn.command(action, args || {}, function (result) {
        if (!result.ok && result.error && result.error.code !== 'unauthorized' && window.console) {
          console.warn('[pc] ' + action + ': ' + result.error.message);
        }
      });
    }

    // Kontrol edilemiyorsa dokunuşu sessizce yutma: nedenini söyle.
    function blocked(fan) {
      // Lian Li anakarttan bağımsız: kendi engel nedeni var (L-Connect açık, alıcı yok...).
      if (fan ? fan.group === 'lianli' : lianOnly) {
        if (last && last.lianLiReason) {
          if (PC.toast) { PC.toast('Lian Li kontrol edilemiyor: ' + last.lianLiReason, 'error'); }
          return true;
        }
        return false;
      }
      if (last && !last.controllable) {
        if (PC.toast) { PC.toast('Fanlar kontrol edilemiyor: ' + (last.reason || 'bilinmeyen neden'), 'error'); }
        return true;
      }
      return false;
    }

    for (var i = 0; i < FAN_PRESETS.length; i++) {
      (function (preset) {
        var chip = el('div', 'w-chip', presets, preset[1]);
        util.onTap(chip, function () {
          if (!blocked()) {
            var presetArgs = { name: preset[0] };
            if (presetGroup) { presetArgs.group = presetGroup; }
            command('fan.preset', presetArgs);
          }
        });
      })(FAN_PRESETS[i]);
    }

    function shortName(name) {
      return name.replace(/^System Fan\s*#?/, 'Kasa ').replace(/^CPU Fan$/, 'CPU').replace(/^Pump Fan$/, 'Pompa')
        .replace(/^Chipset Fan$/, 'Yonga seti').replace(/^EZ-Connect Fan$/, 'EZ-Connect')
        .replace(/^GPU Fan\s*/, 'Fan ');
    }

    var groupHeads = {};
    var GROUP_NAMES = { board: 'Anakart', gpu: 'Ekran kartı', lianli: 'Lian Li' };
    // Eğri kaynağı düğmeleri (Lian Li): "Oto" seçiliyken fan hangi sıcaklığa göre hızlansın.
    var SOURCES = [['cpu', 'CPU ısısı'], ['gpu', 'GPU ısısı'], ['both', 'İkisi']];
    var SOURCE_NAMES = { cpu: 'CPU', gpu: 'GPU', both: 'CPU+GPU' };

    function buildRow(fan) {
      // Grup başlığı, o grubun ilk satırından hemen önce (sunucu anakartı önce, ekran kartını sonra gönderir).
      // Tek gruplu kartta (yalnız Lian Li) başlık kartın kendi başlığıyla aynı: tekrarlama.
      if (!groupHeads[fan.group] && !(groups && groups.length === 1)) {
        groupHeads[fan.group] = el('div', 'w-fans-group', list, GROUP_NAMES[fan.group] || fan.group);
      }
      var row = el('div', 'w-fan', list);
      var head = el('div', 'w-fan-head', row);
      var name = el('span', 'w-fan-name', head, shortName(fan.name));
      var rpm = el('span', 'w-fan-rpm', head);
      var mode = el('span', 'w-fan-mode', head);
      var line = el('div', 'w-fan-line', row);
      var track = el('div', 'w-fan-track', line);
      var floor = el('div', 'w-fan-floor', track);
      var fill = el('div', 'w-fan-fill', track);
      var knob = el('div', 'w-fan-knob', track);
      var auto = el('div', 'w-chip w-chip-small', line, 'Oto');
      var r = { row: row, name: name, rpm: rpm, mode: mode, track: track, floor: floor, fill: fill, knob: knob, auto: auto, fan: fan };

      r.slider = slider(track, {
        onInput: function (v) { showPercent(r, Math.max(v, r.fan.min), true); },
        onChange: function (v) {
          if (!blocked(r.fan)) { command('fan.set', { id: r.fan.id, percent: Math.max(v, r.fan.min) }); }
        }
      });
      util.onTap(auto, function () {
        if (!blocked(r.fan)) { command('fan.auto', { id: r.fan.id }); }
      });

      if (fan.source !== null && fan.source !== undefined) {
        var sources = el('div', 'w-fan-sources', row);
        r.sourceChips = {};
        for (var s = 0; s < SOURCES.length; s++) {
          (function (src) {
            var chip = el('div', 'w-chip w-chip-small', sources, src[1]);
            r.sourceChips[src[0]] = chip;
            util.onTap(chip, function () {
              if (!blocked(r.fan)) { command('fan.source', { id: r.fan.id, source: src[0] }); }
            });
          })(SOURCES[s]);
        }
      }
      return r;
    }

    function showPercent(r, value, preview) {
      var v = Math.max(0, Math.min(100, value || 0));
      r.fill.style.width = v + '%';
      r.knob.style.left = v + '%';
      if (preview) { util.setText(r.mode, '%' + Math.round(v)); }
    }

    function apply(data) {
      last = data;
      if (!data) { return; }

      var temps = [];
      if (data.cpuTemperature !== null && data.cpuTemperature !== undefined) { temps.push('CPU ' + Math.round(data.cpuTemperature) + ' °C'); }
      if (data.gpuTemperature !== null && data.gpuTemperature !== undefined) { temps.push('GPU ' + Math.round(data.gpuTemperature) + ' °C'); }
      util.setText(sub, temps.join(' · '));
      var readonly = lianOnly ? !!data.lianLiReason : !data.controllable;
      var why = lianOnly ? data.lianLiReason : data.reason;
      util.toggleClass(root, 'is-readonly', readonly);
      util.toggleClass(alert, 'is-on', !!data.failsafe || readonly);
      util.toggleClass(alert, 'is-danger', !!data.failsafe);
      util.setText(alert, data.failsafe
        ? 'Aşırı ısı koruması: fanlar %100'
        : (readonly ? 'Yalnız izleme: ' + (why || 'kontrol kapalı') : ''));

      var seen = {};
      var shown = 0;
      for (var i = 0; i < data.fans.length; i++) {
        var fan = data.fans[i];
        // props.groups: bu kartta gösterilecek gruplar (ör. ["lianli"]); yoksa hepsi.
        if (groups && util.indexOf(groups, fan.group) < 0) { continue; }
        shown++;
        seen[fan.id] = true;
        var r = rowsById[fan.id] || (rowsById[fan.id] = buildRow(fan));
        r.fan = fan;
        // Ad ayar ekranından değişebilir (fans.names).
        util.setText(r.name, shortName(fan.name));
        r.row.style.display = '';
        util.setText(r.rpm, fan.rpm !== null && fan.rpm !== undefined ? fan.rpm + ' RPM' : '—');
        r.floor.style.width = fan.min + '%';
        // "curve": BIOS'a geri bırakılamayan kartta DeckOS'ın sıcaklık eğrisi — kullanıcı için yine "Oto".
        var isAuto = fan.mode === 'auto' || fan.mode === 'curve';
        util.toggleClass(r.row, 'is-auto', isAuto);
        util.toggleClass(r.row, 'is-failsafe', fan.mode === 'failsafe');
        util.toggleClass(r.auto, 'is-active', isAuto);
        if (r.sourceChips) {
          for (var key in r.sourceChips) {
            if (r.sourceChips.hasOwnProperty(key)) {
              util.toggleClass(r.sourceChips[key], 'is-active', isAuto && fan.source === key);
            }
          }
        }
        if (!r.slider.isBusy()) {
          showPercent(r, fan.mode === 'manual' && fan.target !== null ? fan.target : fan.percent, false);
          util.setText(r.mode, fan.mode === 'auto' ? 'Oto · %' + Math.round(fan.percent || 0)
            : fan.mode === 'curve' && fan.source ? 'Oto (' + (SOURCE_NAMES[fan.source] || fan.source) + ') · %' + Math.round(fan.percent || 0)
            : fan.mode === 'curve' ? 'Oto (eğri) · %' + Math.round(fan.percent || 0)
            : fan.mode === 'failsafe' ? 'Koruma %100' : '%' + Math.round(fan.target));
        }
      }
      for (var id in rowsById) {
        if (rowsById.hasOwnProperty(id) && !seen[id]) { rowsById[id].row.style.display = 'none'; }
      }
      util.setText(empty, shown ? '' : (groups && util.indexOf(groups, 'lianli') >= 0 && data.lianLiReason
        ? data.lianLiReason : 'Dönen fan bulunamadı'));
    }

    var off = store.on('state:fans', apply);
    if (store.states.hasOwnProperty('fans')) { apply(store.states.fans); }

    return {
      topics: ['fans'],
      resize: h.noop,
      setVisible: h.noop,
      destroy: function () {
        off();
        for (var id in rowsById) {
          if (rowsById.hasOwnProperty(id)) { rowsById[id].slider.release(); }
        }
      }
    };
  });

  // Işıklar kartı (widgets-rgb.js) da kullanır.
  h.slider = slider;
  h.touchX = touchX;
})();
