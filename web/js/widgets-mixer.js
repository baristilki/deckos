/*
 * Ses karıştırıcı: Windows ses karıştırıcısındaki her program (Chrome, Discord, oyun, Spotify) için dikey bir
 * kanal: ses seviyesi kaydırıcısı, sessize alma, programın ikonu. Başta "Genel" kanal (bilgisayarın sesi).
 * Çok program varsa kanallar yatay kayar.
 * props: label, master (false = "Genel" kanalı gizle)
 * Topic "mixer": { apps: [{ key, name, volume, muted, playing }] }   Topic "audio": { volume, muted, ... }
 * Komutlar: audio.setAppVolume { app, value }, audio.setAppMute { app, muted }, audio.setVolume { value }, audio.setMute { muted }.
 * ES5.
 */
(function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var h = PC.widgets.helpers;
  var ACCENT = '#3ecf8e';
  var HUES = ['#4f8cff', '#a78bfa', '#f472b6', '#ff8a5c', '#22d3ee', '#f5c542', '#3ecf8e'];

  function touchY(e) {
    if (e.changedTouches && e.changedTouches.length) { return e.changedTouches[0].clientY; }
    if (e.touches && e.touches.length) { return e.touches[0].clientY; }
    return e.clientY;
  }

  PC.widgets.register('mixer', function (ctx) {
    var store = ctx.store;
    var conn = ctx.conn;
    var props = ctx.props;
    var root = h.card(ctx, 'w-mixer');
    var parts = h.header(root, ACCENT);
    util.setText(parts.label, props.label || 'Ses karıştırıcı');
    var sub = el('span', 'w-sub', parts.head);
    var list = el('div', 'w-mix-list is-scroll no-swipe', root);
    var empty = el('div', 'w-note w-mix-empty', root);

    var strips = {};        // key → kanal
    var order = '';         // son çizilen kanal sırası
    var audio = null;
    var apps = [];

    function command(action, args, done) {
      conn.command(action, args || {}, function (result) {
        if (!result.ok && result.error && result.error.code !== 'unauthorized' && window.console) {
          console.warn('[pc] ' + action + ': ' + result.error.message);
        }
        if (done) { done(result); }
      });
    }

    /**
     * Bir kanal. send(value, final) ses seviyesini, mute() sessizi gönderir.
     * Sürüklerken ve bıraktıktan sonraki 700 ms sunucudan gelen eski değerler kaydırıcıyı geri çekmez.
     */
    function makeStrip(key, isMaster) {
      var s = { key: key, value: 0, muted: false, dragging: false, holdUntil: 0, lastSent: 0, timer: null, pending: null, icon: '' };
      s.el = el('div', 'w-mix-strip' + (isMaster ? ' is-master' : ''), list);
      s.valueText = el('div', 'w-mix-value', s.el, '—');
      s.track = el('div', 'w-mix-track', s.el);
      s.fill = el('div', 'w-mix-fill', s.track);
      s.knob = el('div', 'w-mix-knob', s.track);
      s.badge = el('div', 'w-mix-icon', s.el);
      if (isMaster) {
        h.setIcon(s.badge, 'volume');
      } else {
        s.img = el('img', 'w-mix-img', s.badge);
        s.img.alt = '';
        s.initial = el('span', 'w-mix-initial', s.badge);
        s.dot = el('span', 'w-mix-playing', s.badge);
      }
      s.name = el('div', 'w-mix-name', s.el, isMaster ? 'Genel' : key);
      s.mute = el('div', 'w-mix-mute', s.el);
      h.setIcon(s.mute, 'volume');

      function show(value, muted) {
        var v = Math.max(0, Math.min(100, Math.round(value)));
        s.fill.style.height = v + '%';
        s.knob.style.bottom = v + '%';
        util.setText(s.valueText, muted ? 'Sessiz' : String(v));
        util.toggleClass(s.el, 'is-muted', !!muted);
        h.setIcon(s.mute, muted || v === 0 ? 'volume-off' : 'volume');
        if (isMaster) { h.setIcon(s.badge, muted || v === 0 ? 'volume-off' : 'volume'); }
      }
      s.show = show;

      s.apply = function (value, muted) {
        s.value = value;
        s.muted = muted;
        if (s.dragging || util.now() < s.holdUntil) { return; }
        show(value, muted);
      };

      function send(value, final) {
        s.pending = value;
        var wait = 100 - (util.now() - s.lastSent);
        function go() {
          s.lastSent = util.now();
          if (isMaster) { command('audio.setVolume', { value: s.pending }); }
          else { command('audio.setAppVolume', { app: key, value: s.pending }); }
        }
        if (final || wait <= 0) {
          if (s.timer) { clearTimeout(s.timer); s.timer = null; }
          go();
        } else if (!s.timer) {
          s.timer = setTimeout(function () { s.timer = null; go(); }, wait);
        }
      }

      function dragTo(y, final) {
        var rect = s.track.getBoundingClientRect();
        var ratio = rect.height ? Math.max(0, Math.min(1, (rect.bottom - y) / rect.height)) : 0;
        var value = Math.round(ratio * 100);
        show(value, false);
        send(value, final);
      }

      function start(y) {
        s.dragging = true;
        util.toggleClass(s.el, 'is-dragging', true);
        dragTo(y, false);
      }
      function end(y) {
        if (!s.dragging) { return; }
        s.dragging = false;
        s.holdUntil = util.now() + 700;
        util.toggleClass(s.el, 'is-dragging', false);
        dragTo(y, true);
      }

      util.on(s.track, 'touchstart', function (e) { start(touchY(e)); }, true);
      util.on(s.track, 'touchmove', function (e) {
        if (!s.dragging) { return; }
        if (e.cancelable) { e.preventDefault(); }
        dragTo(touchY(e), false);
      }, false);
      util.on(s.track, 'touchend', function (e) {
        if (e.cancelable) { e.preventDefault(); }
        end(touchY(e));
      }, false);

      function onMouseMove(e) { if (s.dragging) { dragTo(e.clientY, false); } }
      function onMouseUp(e) {
        end(e.clientY);
        util.off(document, 'mousemove', onMouseMove);
        util.off(document, 'mouseup', onMouseUp);
      }
      util.on(s.track, 'mousedown', function (e) {
        start(e.clientY);
        util.on(document, 'mousemove', onMouseMove);
        util.on(document, 'mouseup', onMouseUp);
      });

      util.onTap(s.mute, function () {
        var target = !s.muted;
        s.muted = target;
        s.holdUntil = util.now() + 1200;
        show(s.value, target);
        if (isMaster) { command('audio.setMute', { muted: target }); }
        else { command('audio.setAppMute', { app: key, muted: target }); }
      });

      return s;
    }

    function setAppIcon(s, app, index) {
      var url = conn.httpBase() + '/api/mixer/icon/' + encodeURIComponent(app.key);
      if (s.icon === url) { return; }
      s.icon = url;
      s.badge.style.backgroundColor = HUES[index % HUES.length];
      util.setText(s.initial, app.name.charAt(0).toUpperCase());
      util.toggleClass(s.badge, 'has-img', false);
      s.img.onload = function () {
        util.toggleClass(s.badge, 'has-img', true);
        s.badge.style.backgroundColor = '';
      };
      s.img.onerror = function () { util.toggleClass(s.badge, 'has-img', false); };
      s.img.src = url;
    }

    function render() {
      var showMaster = props.master !== false;
      var keys = (showMaster ? ['*'] : []).concat(apps.map(function (a) { return a.key; }));
      var next = keys.join('|');
      if (next !== order) {
        // Kanal listesi değişti: kalanları yerinde tut, gidenleri sil, sırayı yeniden kur.
        var keep = {};
        for (var i = 0; i < keys.length; i++) {
          keep[keys[i]] = strips[keys[i]] || makeStrip(keys[i] === '*' ? 'master' : keys[i], keys[i] === '*');
        }
        for (var old in strips) {
          if (strips.hasOwnProperty(old) && !keep.hasOwnProperty(old)) {
            if (strips[old].el.parentNode) { strips[old].el.parentNode.removeChild(strips[old].el); }
          }
        }
        strips = keep;
        for (var j = 0; j < keys.length; j++) { list.appendChild(strips[keys[j]].el); }
        order = next;
      }

      if (showMaster && audio) { strips['*'].apply(audio.volume, audio.muted); }
      for (var k = 0; k < apps.length; k++) {
        var app = apps[k];
        var s = strips[app.key];
        util.setText(s.name, app.name);
        setAppIcon(s, app, k);
        util.toggleClass(s.el, 'is-playing', !!app.playing);
        s.apply(app.volume, app.muted);
      }
      util.setText(sub, apps.length ? apps.length + ' program' : '');
      util.setText(empty, apps.length ? '' : 'Şu an ses çıkaran program yok');
      util.toggleClass(root, 'is-empty', !apps.length);
    }

    function applyMixer(data) {
      apps = (data && data.apps) || [];
      render();
    }

    function applyAudio(data) {
      audio = data;
      if (props.master !== false && strips['*']) { strips['*'].apply(data.volume, data.muted); }
    }

    var offMixer = store.on('state:mixer', applyMixer);
    var offAudio = store.on('state:audio', applyAudio);
    if (store.states.hasOwnProperty('audio')) { audio = store.states.audio; }
    if (store.states.hasOwnProperty('mixer')) { applyMixer(store.states.mixer); } else { render(); }

    return {
      topics: ['mixer', 'audio'],
      resize: h.noop,
      setVisible: h.noop,
      destroy: function () {
        offMixer();
        offAudio();
        for (var key in strips) {
          if (strips.hasOwnProperty(key) && strips[key].timer) { clearTimeout(strips[key].timer); }
        }
      }
    };
  });
})();
