/*
 * Uygulama girişi: bağlantıyı kurar, topic'leri depoya ve düzene yönlendirir. ES5.
 *
 * Sunucu adresi: sayfanın geldiği adres (http://PC-IP:8770/ → ws://PC-IP:8770/ws).
 * Farklı bir sunucu için: index.html?server=192.168.1.20:8770
 */
(function () {
  'use strict';

  var util = PC.util;
  var app = document.getElementById('app');
  var statusEl = document.getElementById('status');
  var statusText = document.getElementById('status-text');
  var emptyText = document.getElementById('empty-text');
  var hideStatusTimer = null;
  var lastLayoutJson = null;

  function socketUrl() {
    var server = util.queryParam('server');
    if (server) {
      return /^wss?:\/\//.test(server) ? server : 'ws://' + server + '/ws';
    }
    if (window.location.protocol === 'file:') { return null; }
    var scheme = window.location.protocol === 'https:' ? 'wss://' : 'ws://';
    return scheme + window.location.host + '/ws';
  }

  function setStatus(state, text) {
    statusEl.className = 'status status-' + state;
    util.setText(statusText, text);
    if (hideStatusTimer) {
      clearTimeout(hideStatusTimer);
      hideStatusTimer = null;
    }
    if (state === 'open') {
      hideStatusTimer = setTimeout(function () { util.toggleClass(statusEl, 'is-hidden', true); }, 1800);
    }
  }

  // iOS'ta sayfanın "lastik" gibi kaymasını engelle; uygulama tam ekran bir panel.
  // Eşleştirme diyaloğundaki metin kutuları hariç (imleç taşıma vb. çalışsın).
  // Kaydırılabilir alanlar ("is-scroll": ışık listesi vb.) içerik taşıyorsa serbest; geri kalan her şey sabit.
  util.on(document, 'touchmove', function (e) {
    if (e.target && e.target.tagName === 'INPUT') { return; }
    for (var node = e.target; node && node !== document.body; node = node.parentNode) {
      if (typeof node.className === 'string' && /(^|\s)is-scroll(\s|$)/.test(node.className)
          && (node.scrollHeight > node.clientHeight + 1 || node.scrollWidth > node.clientWidth + 1)) {
        return;
      }
    }
    if (e.cancelable) { e.preventDefault(); }
  }, false);

  // Android tam ekran. iOS'taki "Ana Ekrana Ekle" yerel ağda (http) Android Chrome'da tam ekran uygulama
  // açmaz; ana ekran kısayolu da tarayıcı sekmesinde açılır. Bu yüzden: tarayıcıda açıkken ilk dokunuşta
  // sayfa tam ekrana geçer (tarayıcılar yalnız dokunuşla izin verir); geri hareketiyle çıkılırsa sonraki
  // dokunuşta yeniden girer. Kapatmak için adrese bir kez ?fullscreen=0, açmak için ?fullscreen=1 eklenir.
  (function () {
    var KEY = 'pc.fullscreen';
    var root = document.documentElement;
    var request = root.requestFullscreen || root.webkitRequestFullscreen;
    var param = util.queryParam('fullscreen');
    if (param === '0' || param === '1') { util.storageSet(KEY, param); }
    var android = /Android/i.test(navigator.userAgent);
    var pref = util.storageGet(KEY);
    if (!request || (pref !== '1' && !(android && pref !== '0'))) { return; }

    function installed() {
      return !!(window.matchMedia && (window.matchMedia('(display-mode: fullscreen)').matches
        || window.matchMedia('(display-mode: standalone)').matches));
    }

    function active() {
      return !!(document.fullscreenElement || document.webkitFullscreenElement);
    }

    util.on(document, 'touchend', function () {
      if (active() || installed()) { return; }
      try {
        var result = request.call(root);
        // Yeni tarayıcılar Promise döndürür; reddedilirse sessiz kal (sonraki dokunuşta yeniden dener).
        if (result && result['catch']) { result['catch'](function () {}); }
      } catch (e) { /* desteklenmiyor */ }
    }, false);
  })();

  // Çift dokunuşla yakınlaştırmayı engelle (eski iOS user-scalable=no'yu yok sayabilir).
  util.on(document, 'gesturestart', function (e) { e.preventDefault(); }, false);

  // Alt bildirim: komut gönderilemedi / reddedildi gibi durumları kullanıcıya söyler.
  var toastEl = null;
  var toastTimer = null;
  PC.toast = function (text, kind) {
    if (!toastEl) { toastEl = util.el('div', 'toast', app); }
    util.setText(toastEl, text);
    toastEl.className = 'toast is-on' + (kind ? ' toast-' + kind : '');
    if (toastTimer) { clearTimeout(toastTimer); }
    toastTimer = setTimeout(function () { toastEl.className = 'toast'; }, 3200);
  };

  util.report('info', 'Panel açıldı: ' + window.innerWidth + 'x' + window.innerHeight + ', ' + window.location.href);

  var url = socketUrl();
  if (!url) {
    setStatus('offline', 'Sunucu adresi yok');
    util.setText(emptyText, 'Sayfayı sunucudan açın: http://PC-IP:8770/  ya da ?server=PC-IP:8770 ekleyin.');
    util.toggleClass(app, 'is-empty', true);
    return;
  }

  var webVersion = null;

  function hasUnknownWidget(data) {
    var pages = (data && data.pages) || [];
    for (var i = 0; i < pages.length; i++) {
      var widgets = pages[i].widgets || [];
      for (var j = 0; j < widgets.length; j++) {
        if (widgets[j].type && !PC.widgets.has(widgets[j].type)) { return true; }
      }
    }
    return false;
  }

  /** Sayfayı yeniler; döngüye girmesin diye 2 dakikada en fazla bir kez. Yenilemediyse false. */
  function reloadForUpdate(reason) {
    var key = 'deckos.reloadedAt';
    var last = 0;
    try { last = parseInt(window.sessionStorage.getItem(key), 10) || 0; } catch (e) { /* gizli mod */ }
    if (util.now() - last < 120000) { return false; }
    try { window.sessionStorage.setItem(key, String(util.now())); } catch (e2) { /* gizli mod */ }
    util.report('info', 'Sayfa yenileniyor: ' + reason);
    window.location.reload();
    return true;
  }

  var store = new PC.Store();
  var conn = new PC.Connection(url);
  var layout = new PC.Layout(
    app,
    document.getElementById('pages'),
    document.getElementById('tabbar'),
    store,
    conn);
  var pairing = new PC.Pairing(app, conn);

  conn.on('event', function (msg) {
    switch (msg.topic) {
      case 'sensors.catalog':
        store.setCatalog(msg.data);
        break;
      case 'sensors.values':
        store.setValues(msg.data);
        break;
      case 'layout':
        // Düzende bu sayfanın tanımadığı bir widget var: sunucu güncellenmiş, sayfa eski. Yenile.
        if (hasUnknownWidget(msg.data) && reloadForUpdate('yeni widget tipi')) { return; }
        // Yeniden bağlanınca saklı düzen tekrar gelir; değişmediyse ekranı baştan çizme.
        var json = JSON.stringify(msg.data);
        if (json !== lastLayoutJson) {
          lastLayoutJson = json;
          layout.render(msg.data);
        }
        break;
      default:
        store.setState(msg.topic, msg.data);
        break;
    }
  });

  conn.on('commandFailed', function (info) {
    var error = info.result && info.result.error;
    PC.toast(error && error.message ? error.message : 'Komut başarısız', 'error');
    if (error && error.code !== 'offline') {
      util.report('error', 'Komut reddedildi: ' + info.action + ' → ' + error.code + ' ' + error.message);
    }
  });

  conn.on('state', function (state) {
    if (state === 'open') {
      setStatus('open', 'Bağlı');
    } else if (state === 'connecting') {
      setStatus('connecting', 'Bağlanıyor…');
    } else {
      setStatus('offline', 'Bağlantı yok · yeniden deneniyor');
    }
  });

  conn.on('hello', function (msg) {
    // Web dosyaları değiştiyse (güncelleme) yeniden bağlanınca sayfayı yenile: tablet günlerce açık kalır.
    if (msg.web) {
      if (webVersion === null) {
        webVersion = msg.web;
      } else if (msg.web !== webVersion && reloadForUpdate('web dosyaları güncellendi')) {
        return;
      }
    }
    if (!msg.server) { return; }
    store.server = msg.server;
    setStatus('open', 'Bağlı · ' + msg.server.machine);
  });

  var relayout = util.debounce(function () { layout.resize(); }, 120);
  util.on(window, 'resize', relayout);
  // iOS döndürmede boyutu birkaç yüz ms gecikmeli bildirir.
  util.on(window, 'orientationchange', function () { setTimeout(relayout, 300); });

  conn.subscribe(['layout', 'sensors.catalog', 'sensors.values']);
  conn.connect();

  // Hata ayıklama için konsoldan erişim.
  PC.app = { store: store, conn: conn, layout: layout, pairing: pairing };
})();
