/*
 * Programlar: bilgisayarda kurulu programlar (Başlat menüsü), ikonlarıyla; dokununca program açılır.
 * Oyunlar widget'ının programlar için olanı. Izgara dikey kayar; tek satır yüksekliğinde yatay şerit.
 * props: label, apps (gösterilecek programların adları, bu sırayla; boş = hepsi), columns (sütun; yoksa genişliğe göre)
 * Topic "programs": [{ id, name, folder }]. İkon: /api/programs/icon/<id>. Komut: program.launch { id }. ES5.
 */
(function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var h = PC.widgets.helpers;

  PC.widgets.register('programs', function (ctx) {
    var store = ctx.store;
    var conn = ctx.conn;
    var props = ctx.props;
    var root = h.card(ctx, 'w-programs');
    var parts = h.header(root, '#4f8cff');
    util.setText(parts.label, props.label || 'Programlar');
    var sub = el('span', 'w-sub', parts.head);
    // "no-swipe": listeyi kaydırırken sayfa değişmesin.
    var list = el('div', 'w-prog-list is-scroll no-swipe', root);
    var empty = el('div', 'w-note', root);
    var tiles = [];
    var key = '';

    function launch(app, tile) {
      if (tile.className.indexOf('is-busy') >= 0) { return; }
      util.toggleClass(tile, 'is-busy', true);
      conn.command('program.launch', { id: app.id }, function (result) {
        util.toggleClass(tile, 'is-busy', false);
        if (result.ok) {
          util.toggleClass(tile, 'is-ok', true);
          setTimeout(function () { util.toggleClass(tile, 'is-ok', false); }, 900);
          if (PC.toast) { PC.toast(app.name + ' açılıyor'); }
        } else if (PC.toast && result.error && result.error.code !== 'unauthorized') {
          PC.toast(app.name + ' açılamadı', 'error');
        }
      });
    }

    function build(apps) {
      list.innerHTML = '';
      tiles = [];
      for (var i = 0; i < apps.length; i++) {
        (function (app) {
          var tile = el('div', 'w-prog', list);
          var icon = el('div', 'w-prog-icon', tile);
          icon.style.backgroundImage = 'url("' + conn.httpBase() + '/api/programs/icon/' + app.id + '")';
          el('div', 'w-prog-name', tile, app.name);
          util.onTap(tile, function () { launch(app, tile); });
          tiles.push(tile);
        })(apps[i]);
      }
      resize();
    }

    /** Seçili programlar (props.apps, adla) bu sırayla; seçim yoksa hepsi. */
    function pick(data) {
      var all = data || [];
      if (!props.apps || !props.apps.length) { return all.slice(0); }
      var byName = {};
      for (var i = 0; i < all.length; i++) { byName[all[i].name.toLowerCase()] = all[i]; }
      var out = [];
      for (var j = 0; j < props.apps.length; j++) {
        var hit = byName[String(props.apps[j]).toLowerCase()];
        if (hit) { out.push(hit); }
      }
      return out;
    }

    function apply(data) {
      var apps = pick(data);
      var k = '';
      for (var i = 0; i < apps.length; i++) { k += apps[i].id + ';'; }
      util.setText(sub, apps.length ? apps.length + ' program' : '');
      util.setText(empty, data ? (apps.length ? '' : 'Seçili program bulunamadı') : 'Programlar yükleniyor…');
      if (k !== key) {
        key = k;
        build(apps);
      }
    }

    /**
     * Izgara (dikey kayar); kutular kare, ad ikonun altında. Yalnız ızgaraya iki satır bile sığmıyorsa
     * (ör. 4×1, 6×1) tek satırlık yatay şerit. 6×2 gibi geniş kartlar da ızgaradır: şerit yapınca kutular kart
     * yüksekliğinde büyüyüp ekrana ancak 6 program sığıyordu.
     */
    function resize() {
      if (!root.offsetWidth || !root.offsetHeight) { return; }
      util.toggleClass(root, 'is-strip', false);
      var w = list.clientWidth;
      var hgt = list.clientHeight;
      if (!w || !hgt || !tiles.length) { return; }
      var columns = props.columns || Math.max(3, Math.round(w / 96));
      var size = Math.floor(w / columns);
      if (hgt < size * 1.6) {
        util.toggleClass(root, 'is-strip', true);
        hgt = list.clientHeight;
        size = Math.max(56, Math.min(hgt, 110));
      }
      for (var i = 0; i < tiles.length; i++) {
        tiles[i].style.width = size + 'px';
        tiles[i].style.height = size + 'px';
      }
    }

    var off = store.on('state:programs', apply);
    apply(store.states.hasOwnProperty('programs') ? store.states.programs : null);

    return { topics: ['programs'], resize: resize, setVisible: h.noop, destroy: function () { off(); } };
  });
})();
