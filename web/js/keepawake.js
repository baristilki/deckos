/* global PC */
/**
 * Ekranı açık tut: panel açıkken tablet / telefon kendiliğinden kararıp kilitlenmesin.
 * Tarayıcılar buna yalnız bir dokunuştan sonra izin verir; ilk dokunuşta başlar, sekme arka plana
 * gidip dönünce sonraki dokunuşta yeniden kurulur. İki yol, cihaza göre:
 *  1. Wake Lock API (yeni Chrome / Safari; yalnız https ya da localhost sayfada var).
 *  2. Sessiz, görünmez, döngüde oynayan küçük video (Android, iOS; yerel ağdaki http'de de çalışır).
 *
 * Eski iOS'ta kullanılan "15 sn'de bir 204 dönen adrese git" yöntemi BİLEREK yok: iOS 9 iPad'de (ana ekrana
 * eklenmiş uygulama) ilk gidişte WebSocket kapanıyor, sayfa bembeyaz kalıyor ve yenilemeden dönmüyordu
 * (kayıtta: "Ekranı açık tut çalışıyor" + tam 15 sn sonra "İstemci ayrıldı", bir daha bağlanmıyor).
 * Sayfayı terk ettiren hiçbir yöntem kullanılmaz; video da tutmazsa çözüm cihazın Otomatik Kilit ayarıdır.
 *
 * Düzen dosyasındaki "keepAwake": false kapatır (yönetim sayfası → Panel ayarları → Ekranı açık tut).
 */
(function () {
  var util = PC.util;

  var enabled = false;
  var method = null;     // 'wakelock' | 'video'
  var lock = null;
  var video = null;
  var reported = false;
  var failed = false;

  function pickMethod() {
    if (navigator.wakeLock && window.isSecureContext) { return 'wakelock'; }
    return 'video';
  }

  function makeVideo() {
    var v = document.createElement('video');
    v.setAttribute('playsinline', '');
    v.setAttribute('webkit-playsinline', '');
    v.setAttribute('muted', '');
    v.setAttribute('loop', '');
    v.setAttribute('title', 'DeckOS');
    v.muted = true;
    v.loop = true;
    v.src = 'media/awake.mp4';
    // Eski iOS sayfada olmayan videoyu oynatmayabilir: görünmez, dokunuşu engellemeyen 1 px olarak eklenir.
    v.style.cssText = 'position:fixed;left:0;bottom:0;width:1px;height:1px;opacity:0.01;pointer-events:none;z-index:-1';
    if (document.body) { document.body.appendChild(v); }
    return v;
  }

  function running() {
    if (method === 'wakelock') { return !!lock && !lock.released; }
    return !!video && !video.paused;
  }

  function started() {
    if (reported) { return; }
    reported = true;
    util.report('info', 'Ekranı açık tut çalışıyor: ' + method);
  }

  function fail(why) {
    if (failed) { return; }
    failed = true;
    util.report('warn', 'Ekranı açık tut başlatılamadı (' + method + '): ' + why);
  }

  function start() {
    if (!enabled || running() || document.hidden) { return; }
    try {
      if (method === 'wakelock') {
        navigator.wakeLock.request('screen').then(function (l) {
          lock = l;
          started();
        }, function () { /* sonraki dokunuşta yeniden dener */ });
      } else {
        if (!video) { video = makeVideo(); }
        var result = video.play();
        if (result && result.then) {
          result.then(started, function (e) { fail(e && e.name ? e.name : 'oynatılamadı'); });
        } else {
          // Eski Safari play() için söz vermez: gerçekten oynayınca bildir.
          setTimeout(function () { if (!video.paused) { started(); } else { fail('video durdu'); } }, 1500);
        }
      }
    } catch (e) { fail(e && e.message ? e.message : 'desteklenmiyor'); }
  }

  function stop() {
    if (lock) { try { lock.release(); } catch (e) { /* yok say */ } lock = null; }
    if (video) { video.pause(); }
  }

  util.on(document, 'touchend', start, false);
  util.on(document, 'click', start, false);
  util.on(document, 'visibilitychange', function () {
    // Arka plandan dönüş: kilit kendiliğinden bırakılmış, video durmuş olabilir. Dokunuş beklemeden dene.
    if (!document.hidden) { start(); }
  }, false);

  PC.keepAwake = {
    /** Düzen geldikçe çağrılır. Açıksa bir sonraki dokunuşta (ya da hemen, izin varsa) başlar. */
    set: function (on) {
      // Yalnız dokunmatik cihazlar: panel PC'de tarayıcıda açıkken monitörün uykusunu engellemesin.
      // (Dokunmatik ekranlı Windows dizüstü de maxTouchPoints > 0 verir; o yüzden kaba işaretçi / touch olayı.)
      on = on !== false && ('ontouchstart' in window
        || !!(window.matchMedia && window.matchMedia('(pointer: coarse)').matches));
      if (on === enabled) { return; }
      enabled = on;
      if (!method) { method = pickMethod(); }
      if (enabled) { start(); } else { stop(); }
    },
    status: function () { return { enabled: enabled, method: method, running: running() }; }
  };
})();
