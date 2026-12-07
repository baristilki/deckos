/*
 * Oyunlar: kurulu oyunların afişleri (Steam kapakları sunucudan), dokununca oyunu başlatır.
 * Tek satır yüksekliğinde yatay kayan şerit; daha yüksekse dikey kayan ızgara.
 * props: label, columns (ızgarada sütun sayısı; yoksa genişliğe göre), source ("steam" | "riot" | "custom" — süz)
 * Topic "games": [{ id, name, source, cover }]. Komut: game.launch { id }. ES5.
 */
(function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var h = PC.widgets.helpers;
  var HUES = ['#ff8a5c', '#4f8cff', '#3ecf8e', '#a78bfa', '#f472b6', '#22d3ee', '#f5c542'];

  PC.widgets.register('games', function (ctx) {
    var store = ctx.store;
    var conn = ctx.conn;
    var props = ctx.props;
    var root = h.card(ctx, 'w-games');
    var parts = h.header(root, '#ff8a5c');
    util.setText(parts.label, props.label || 'Oyunlar');
    var sub = el('span', 'w-sub', parts.head);
    // "no-swipe": şeridi kaydırırken sayfa değişmesin. "is-scroll": içerik taşarsa parmakla kayar.
    var list = el('div', 'w-games-list is-scroll no-swipe', root);
    var empty = el('div', 'w-note', root);
    var tiles = [];
    var key = '';

    function launch(game, tile) {
      if (util.hasClass && util.hasClass(tile, 'is-busy')) { return; }
      util.toggleClass(tile, 'is-busy', true);
      conn.command('game.launch', { id: game.id }, function (result) {
        util.toggleClass(tile, 'is-busy', false);
        if (result.ok) {
          util.toggleClass(tile, 'is-ok', true);
          setTimeout(function () { util.toggleClass(tile, 'is-ok', false); }, 900);
          if (PC.toast) { PC.toast(game.name + ' açılıyor'); }
        }
      });
    }

    function build(games) {
      list.innerHTML = '';
      tiles = [];
      for (var i = 0; i < games.length; i++) {
        (function (game, index) {
          var tile = el('div', 'w-game', list);
          var art = el('div', 'w-game-art', tile);
          if (game.cover) {
            var url = game.cover.indexOf('/icons/') === 0 ? util.httpBase() + game.cover : conn.httpBase() + game.cover;
            art.style.backgroundImage = 'url("' + url + '")';
          } else {
            // Afişi olmayan oyun: renkli zemin üstünde adı.
            util.toggleClass(tile, 'no-cover', true);
            art.style.backgroundColor = HUES[index % HUES.length];
            if (game.icon) {
              // Oyunun kendi ikonu (ör. Riot oyunları): ortada, adın üstünde.
              var icon = el('div', 'w-game-icon', art);
              icon.style.backgroundImage = 'url("' + conn.httpBase() + game.icon + '")';
            } else {
              el('div', 'w-game-initial', art, game.name.charAt(0).toUpperCase());
            }
          }
          el('div', 'w-game-name', tile, game.name);
          util.onTap(tile, function () { launch(game, tile); });
          tiles.push(tile);
        })(games[i], i);
      }
      resize();
    }

    function apply(data) {
      var games = [];
      for (var i = 0; data && i < data.length; i++) {
        if (!props.source || data[i].source === props.source) { games.push(data[i]); }
      }
      var k = '';
      for (var j = 0; j < games.length; j++) { k += games[j].id + '|' + (games[j].cover || '') + '|' + (games[j].icon || '') + ';'; }
      util.setText(sub, games.length ? games.length + ' oyun' : '');
      util.setText(empty, games.length ? '' : 'Kurulu oyun bulunamadı');
      if (k !== key) {
        key = k;
        build(games);
      }
    }

    /**
     * Kartın gerçek oranına göre (dikey ekranda ızgara çevrilir):
     *   geniş-alçak → yatay kayan şerit, dar-uzun → dikey kayan sütun, diğer → ızgara.
     * Afiş oranı 2:3.
     */
    function resize() {
      var cw = root.offsetWidth;
      var ch = root.offsetHeight;
      if (!cw || !ch) { return; }
      var mode = cw >= ch * 1.6 ? 'strip' : (ch >= cw * 1.6 ? 'column' : 'grid');
      util.toggleClass(root, 'is-strip', mode === 'strip');
      util.toggleClass(root, 'is-column', mode === 'column');
      var w = list.clientWidth;
      var hgt = list.clientHeight;
      if (!w || !hgt || !tiles.length) { return; }
      var tileW;
      if (mode === 'strip') {
        tileW = Math.floor(hgt * 2 / 3);
      } else if (mode === 'column') {
        tileW = w;
      } else {
        var columns = props.columns || Math.max(2, Math.round(w / 150));
        tileW = Math.floor(w / columns);
      }
      for (var i = 0; i < tiles.length; i++) {
        tiles[i].style.width = tileW + 'px';
        tiles[i].style.height = Math.floor(tileW * 1.5) + 'px';
      }
    }

    var off = store.on('state:games', apply);
    if (store.states.hasOwnProperty('games')) { apply(store.states.games); }

    return { topics: ['games'], resize: resize, setVisible: h.noop, destroy: function () { off(); } };
  });
})();
