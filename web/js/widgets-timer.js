/*
 * Zamanlayıcı ve kronometre: tablette çalışır, bilgisayara komut göndermez.
 * Başlıktaki "Zamanlayıcı / Kronometre" düğmesiyle mod değişir. Durum bu cihazda saklanır: sayfa yenilense de
 * süre kaldığı yerden devam eder. Zamanlayıcı bitince kart yanıp söner ve (ses açıksa) kısa bir bip çalar.
 * props: label, mode ("timer" | "stopwatch"), presets ([dakika, ...], ör. [1, 5, 10, 25]), color
 * ES5.
 */
(function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var h = PC.widgets.helpers;

  function pad(n) { return n < 10 ? '0' + n : String(n); }

  /** ms → "1:05:09" / "05:09"; kronometrede saniyenin onda biri de. */
  function format(ms, tenths) {
    var total = Math.max(0, Math.floor(ms / 1000));
    var hours = Math.floor(total / 3600);
    var minutes = Math.floor((total % 3600) / 60);
    var seconds = total % 60;
    var text = (hours ? hours + ':' + pad(minutes) : pad(minutes)) + ':' + pad(seconds);
    return tenths ? text + '.' + Math.floor((ms % 1000) / 100) : text;
  }

  var audioCtx = null;
  function beep() {
    try {
      var Ctx = window.AudioContext || window.webkitAudioContext;
      if (!Ctx) { return; }
      audioCtx = audioCtx || new Ctx();
      for (var i = 0; i < 3; i++) {
        var osc = audioCtx.createOscillator();
        var gain = audioCtx.createGain();
        osc.frequency.value = 880;
        osc.connect(gain);
        gain.connect(audioCtx.destination);
        var t = audioCtx.currentTime + i * 0.35;
        gain.gain.setValueAtTime(0.0001, t);
        gain.gain.exponentialRampToValueAtTime(0.4, t + 0.02);
        gain.gain.exponentialRampToValueAtTime(0.0001, t + 0.25);
        osc.start(t);
        osc.stop(t + 0.27);
      }
    } catch (e) { /* ses yok: yalnız yanıp sönme */ }
  }

  /** iOS sesi ancak bir dokunuşla açar: başlat'a basınca sessizce "uyandır". */
  function unlockAudio() {
    try {
      var Ctx = window.AudioContext || window.webkitAudioContext;
      if (!Ctx) { return; }
      audioCtx = audioCtx || new Ctx();
      var src = audioCtx.createBufferSource();
      src.buffer = audioCtx.createBuffer(1, 1, 22050);
      src.connect(audioCtx.destination);
      if (src.start) { src.start(0); } else if (src.noteOn) { src.noteOn(0); }
    } catch (e) { /* yok say */ }
  }

  PC.widgets.register('timer', function (ctx) {
    var props = ctx.props;
    var color = props.color || '#f5c542';
    var root = h.card(ctx, 'w-timer');
    var parts = h.header(root, color);
    var modeBtn = el('span', 'w-timer-mode no-swipe', parts.head);
    var display = el('div', 'w-timer-time', root, '00:00');
    var bar = el('div', 'w-timer-bar', root);
    var barFill = el('div', 'w-timer-fill', bar);
    barFill.style.backgroundColor = color;
    var presetsEl = el('div', 'w-timer-presets', root);
    var controls = el('div', 'w-timer-controls', root);
    var resetBtn = el('div', 'w-timer-btn', controls);
    var mainBtn = el('div', 'w-timer-btn w-timer-main', controls);
    mainBtn.style.backgroundColor = color;
    h.setIcon(resetBtn, 'refresh');

    var key = 'deckos.timer.' + (ctx.def.id || 'w');
    // { mode, running, startedAt, elapsed (biriken ms), duration (zamanlayıcı ms) }
    var state = null;
    try { state = JSON.parse(util.storageGet(key) || 'null'); } catch (e) { state = null; }
    if (!state || (state.mode !== 'timer' && state.mode !== 'stopwatch')) {
      state = { mode: props.mode === 'stopwatch' ? 'stopwatch' : 'timer', running: false, startedAt: 0, elapsed: 0, duration: 5 * 60000 };
    }
    var tick = null;
    var doneTimer = null;

    function save() { util.storageSet(key, JSON.stringify(state)); }
    function elapsed() { return state.elapsed + (state.running ? util.now() - state.startedAt : 0); }

    function presets() {
      var list = props.presets && props.presets.length ? props.presets : [1, 5, 10, 25];
      var out = [];
      for (var i = 0; i < list.length && out.length < 6; i++) {
        var m = Number(list[i]);
        if (m > 0 && m <= 24 * 60) { out.push(m); }
      }
      return out;
    }

    function buildPresets() {
      presetsEl.innerHTML = '';
      if (state.mode !== 'timer') { return; }
      var list = presets();
      for (var i = 0; i < list.length; i++) {
        (function (minutes) {
          var chip = el('div', 'w-timer-chip', presetsEl, minutes >= 60 && minutes % 60 === 0 ? (minutes / 60) + ' sa' : minutes + ' dk');
          util.onTap(chip, function () {
            stopAlarm();
            state.duration = minutes * 60000;
            state.elapsed = 0;
            state.running = true;
            state.startedAt = util.now();
            unlockAudio();
            save();
            update();
          });
        })(list[i]);
      }
    }

    function stopAlarm() {
      util.toggleClass(root, 'is-done', false);
      if (doneTimer) { clearTimeout(doneTimer); doneTimer = null; }
    }

    function finish() {
      state.running = false;
      state.elapsed = state.duration;
      save();
      util.toggleClass(root, 'is-done', true);
      beep();
      doneTimer = setTimeout(stopAlarm, 8000);
    }

    function update() {
      var timer = state.mode === 'timer';
      util.setText(parts.label, props.label || (timer ? 'Zamanlayıcı' : 'Kronometre'));
      util.setText(modeBtn, timer ? 'Kronometre' : 'Zamanlayıcı');
      var ms = elapsed();
      if (timer && state.running && ms >= state.duration) { finish(); ms = state.duration; }
      var shown = timer ? state.duration - ms : ms;
      // Zamanlayıcıda kalan süre yukarı yuvarlanır: "00:01" görünürken bitmesin.
      util.setText(display, format(timer ? Math.ceil(shown / 1000) * 1000 : shown, !timer && shown < 3600000));
      bar.style.display = timer ? '' : 'none';
      barFill.style.width = timer && state.duration ? Math.min(100, ms / state.duration * 100).toFixed(2) + '%' : '0';
      h.setIcon(mainBtn, state.running ? 'pause' : 'play');
      util.toggleClass(root, 'is-running', state.running);
      if (state.running && !tick) {
        tick = setInterval(update, timer ? 250 : 100);
      } else if (!state.running && tick) {
        clearInterval(tick);
        tick = null;
      }
    }

    util.onTap(mainBtn, function () {
      stopAlarm();
      if (state.running) {
        state.elapsed = elapsed();
        state.running = false;
      } else {
        if (state.mode === 'timer' && state.elapsed >= state.duration) { state.elapsed = 0; }
        state.running = true;
        state.startedAt = util.now();
        unlockAudio();
      }
      save();
      update();
    });

    util.onTap(resetBtn, function () {
      stopAlarm();
      state.running = false;
      state.elapsed = 0;
      save();
      update();
    });

    util.onTap(modeBtn, function () {
      stopAlarm();
      state = { mode: state.mode === 'timer' ? 'stopwatch' : 'timer', running: false, startedAt: 0, elapsed: 0, duration: state.duration || 5 * 60000 };
      save();
      buildPresets();
      update();
    });

    buildPresets();
    update();

    return {
      topics: [],
      resize: h.noop,
      setVisible: h.noop,
      destroy: function () {
        if (tick) { clearInterval(tick); }
        if (doneTimer) { clearTimeout(doneTimer); }
      }
    };
  });
})();
