/*
 * FPS: öndeki oyunun saniyedeki kare sayısı, oyunun adı ve son 30 saniyenin çubuk grafiği.
 * Topic "fps": { fps (sayı ya da null), app, error }. DirectX 10/11/12 oyunlarında ölçülür.
 * props: label, color, target (hedef FPS: çubuklarda çizgi, altı sarı / kırmızı). ES5.
 */
(function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var h = PC.widgets.helpers;
  var BARS = 30;

  PC.widgets.register('fps', function (ctx) {
    var store = ctx.store;
    var props = ctx.props;
    var color = props.color || '#3ecf8e';
    var target = Number(props.target) > 0 ? Number(props.target) : 60;
    var root = h.card(ctx, 'w-fps');
    var parts = h.header(root, color);
    util.setText(parts.label, props.label || 'FPS');
    var app = el('span', 'w-sub', parts.head);
    var main = el('div', 'w-fps-main', root);
    var value = el('span', 'w-fps-value', main, '—');
    el('span', 'w-fps-unit', main, 'FPS');
    var chart = el('div', 'w-fps-chart', root);
    var line = el('div', 'w-fps-target', chart);
    var bars = [];
    for (var i = 0; i < BARS; i++) { bars.push(el('div', 'w-fps-bar', chart)); }
    var history = [];
    var note = el('div', 'w-note w-fps-note', root);

    function tone(fps) {
      return fps >= target * 0.95 ? color : (fps >= target * 0.6 ? '#f5c542' : '#ff5c6c');
    }

    function apply(data) {
      var fps = data && typeof data.fps === 'number' ? data.fps : null;
      util.setText(value, fps === null ? '—' : String(Math.round(fps)));
      value.style.color = fps === null ? '' : tone(fps);
      util.setText(app, data && data.app ? data.app : '');
      util.setText(note, fps === null ? (data && data.error ? data.error : 'Oyun açılınca burada görünür') : '');
      util.toggleClass(root, 'is-idle', fps === null);

      history.push(fps);
      if (history.length > BARS) { history.shift(); }
      var max = target * 1.25;
      for (var k = 0; k < history.length; k++) { if (history[k] > max) { max = history[k]; } }
      var offset = BARS - history.length;
      for (var b = 0; b < BARS; b++) {
        var v = b >= offset ? history[b - offset] : null;
        bars[b].style.height = v ? Math.max(2, v / max * 100).toFixed(1) + '%' : '0';
        bars[b].style.backgroundColor = v ? tone(v) : '';
      }
      line.style.bottom = (target / max * 100).toFixed(1) + '%';
    }

    var off = store.on('state:fps', apply);
    apply(store.states.hasOwnProperty('fps') ? store.states.fps : null);

    return { topics: ['fps'], resize: h.noop, setVisible: h.noop, destroy: function () { off(); } };
  });
})();
