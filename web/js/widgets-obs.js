/*
 * OBS: sahneler (dokununca geçer), yayın / kayıt düğmeleri ve OBS'teki mikrofon / masaüstü sesi.
 * Topic "obs": { running, connected, error, streaming, recording, recordPaused, virtualCam, scene, scenes: [..],
 *               inputs: [{ name, kind: "mic" | "desktop", muted }] }
 * Komutlar: obs.scene { name }, obs.toggleStream, obs.toggleRecord, obs.toggleRecordPause, obs.toggleMute { input }.
 * props: label, controls (false = yayın/kayıt satırını gizle). ES5.
 */
(function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var h = PC.widgets.helpers;
  var ACCENT = '#a78bfa';

  PC.widgets.register('obs', function (ctx) {
    var conn = ctx.conn;
    var store = ctx.store;
    var props = ctx.props;
    var root = h.card(ctx, 'w-obs');
    var parts = h.header(root, ACCENT);
    util.setText(parts.label, props.label || 'OBS');
    var status = el('span', 'w-sub', parts.head);

    var bar = el('div', 'w-obs-bar', root);
    var streamBtn = el('div', 'w-obs-pill', bar);
    var recordBtn = el('div', 'w-obs-pill', bar);
    var pauseBtn = el('div', 'w-obs-pill w-obs-pause', bar);
    if (props.controls === false) { bar.style.display = 'none'; }

    var scenesEl = el('div', 'w-obs-scenes is-scroll no-swipe', root);
    var inputsEl = el('div', 'w-obs-inputs', root);
    var note = el('div', 'w-note w-obs-note', root);

    var data = null;
    var sceneKey = '';
    var inputKey = '';
    var pendingScene = null;

    function command(action, args) {
      conn.command(action, args || {}, function (result) {
        if (!result.ok && result.error && result.error.code !== 'unauthorized' && PC.toast) {
          PC.toast(result.error.message, 'error');
        }
      });
    }

    function pill(node, icon, text, on) {
      node.innerHTML = '';
      var i = el('span', 'w-obs-pill-icon', node);
      h.setIcon(i, icon);
      el('span', 'w-obs-pill-text', node, text);
      util.toggleClass(node, 'is-on', !!on);
    }

    util.onTap(streamBtn, function () { if (data && data.connected) { command('obs.toggleStream'); } });
    util.onTap(recordBtn, function () { if (data && data.connected) { command('obs.toggleRecord'); } });
    util.onTap(pauseBtn, function () { if (data && data.recording) { command('obs.toggleRecordPause'); } });

    function buildScenes(scenes) {
      scenesEl.innerHTML = '';
      for (var i = 0; i < scenes.length; i++) {
        (function (name) {
          var tile = el('div', 'w-obs-scene', scenesEl, name);
          tile.setAttribute('data-scene', name);
          util.onTap(tile, function () {
            pendingScene = name;
            markScene(name);
            command('obs.scene', { name: name });
          });
        })(scenes[i]);
      }
    }

    function markScene(current) {
      var tiles = scenesEl.childNodes;
      for (var i = 0; i < tiles.length; i++) {
        util.toggleClass(tiles[i], 'is-active', tiles[i].getAttribute('data-scene') === current);
      }
    }

    function buildInputs(inputs) {
      inputsEl.innerHTML = '';
      for (var i = 0; i < inputs.length; i++) {
        (function (input) {
          var btn = el('div', 'w-obs-input' + (input.muted ? ' is-muted' : ''), inputsEl);
          var icon = el('span', 'w-obs-input-icon', btn);
          var mic = input.kind === 'mic';
          h.setIcon(icon, mic ? (input.muted ? 'mic-off' : 'mic') : (input.muted ? 'volume-off' : 'volume'));
          el('span', 'w-obs-input-name', btn, input.name);
          util.onTap(btn, function () { command('obs.toggleMute', { input: input.name }); });
        })(inputs[i]);
      }
    }

    function apply(d) {
      data = d || {};
      var connected = !!data.connected;
      util.toggleClass(root, 'is-off', !connected);
      util.setText(status, connected ? (data.streaming ? 'Yayında' : data.recording ? (data.recordPaused ? 'Kayıt duraklatıldı' : 'Kayıtta') : 'Bağlı')
        : (data.running ? 'Bağlanıyor…' : 'OBS kapalı'));
      util.toggleClass(status, 'is-live', connected && (data.streaming || data.recording));
      util.setText(note, connected ? '' : (data.error || (data.running ? 'OBS\'e bağlanılıyor…' : 'OBS açık değil. Açınca sahneler burada görünür.')));

      pill(streamBtn, 'video', data.streaming ? 'Yayını bitir' : 'Yayın başlat', data.streaming);
      pill(recordBtn, 'record', data.recording ? 'Kaydı durdur' : 'Kayıt başlat', data.recording);
      pill(pauseBtn, data.recordPaused ? 'play' : 'pause', data.recordPaused ? 'Devam' : 'Duraklat', data.recordPaused);
      pauseBtn.style.display = data.recording ? '' : 'none';

      var scenes = connected ? (data.scenes || []) : [];
      var nextSceneKey = scenes.join('\u0001');
      if (nextSceneKey !== sceneKey) { sceneKey = nextSceneKey; buildScenes(scenes); }
      if (data.scene === pendingScene) { pendingScene = null; }
      markScene(pendingScene || data.scene);

      var inputs = connected ? (data.inputs || []) : [];
      var nextInputKey = '';
      for (var i = 0; i < inputs.length; i++) { nextInputKey += inputs[i].name + (inputs[i].muted ? '1' : '0') + ';'; }
      if (nextInputKey !== inputKey) { inputKey = nextInputKey; buildInputs(inputs); }
    }

    var off = store.on('state:obs', apply);
    if (store.states.hasOwnProperty('obs')) { apply(store.states.obs); } else { apply(null); }

    return { topics: ['obs'], resize: h.noop, setVisible: h.noop, destroy: function () { off(); } };
  });
})();
