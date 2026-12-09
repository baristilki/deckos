/* global PC */
/**
 * Ekranı açık tut: panel açıkken tablet / telefon kendiliğinden kararıp kilitlenmesin.
 * Tarayıcılar buna yalnız bir dokunuştan sonra izin verir; ilk dokunuşta başlar, sekme arka plana
 * gidip dönünce sonraki dokunuşta yeniden kurulur. Üç yol, cihaza göre:
 *  1. Wake Lock API (yeni Chrome / Safari; yalnız https ya da localhost sayfada var).
 *  2. Sessiz, görünmez, döngüde oynayan küçük video (Android ve iOS 10+; yerel ağdaki http'de de çalışır).
 *  3. iOS 9 ve öncesi: 15 sn'de bir 204 dönen adrese gidiş. Sayfa değişmez ama iOS bunu yükleme sayıp
 *     kilit sayacını sıfırlar.
 * Düzen dosyasındaki "keepAwake": false kapatır (yönetim sayfası → Izgara → Ekranı açık tut).
 */
(function () {
  var util = PC.util;

  var enabled = false;
  var method = null;     // 'wakelock' | 'video' | 'ios9'
  var lock = null;
  var video = null;
  var timer = null;
  var reported = false;

  function oldIOS() {
    var m = /(?:iPhone|iPad|iPod).*? OS (\d+)_/.exec(navigator.userAgent);
    return !!m && parseInt(m[1], 10) < 10;
  }

  function pickMethod() {
    if (navigator.wakeLock && window.isSecureContext) { return 'wakelock'; }
    if (oldIOS()) { return 'ios9'; }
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
    return v;
  }

  function running() {
    if (method === 'wakelock') { return !!lock && !lock.released; }
    if (method === 'video') { return !!video && !video.paused; }
    return !!timer;
  }

  /**
   * iOS 9 gidişi. Sunucu o an yanıt vermezse (yeniden başlıyor, güncelleniyor, Wi-Fi koptu) Safari sayfayı
   * bırakıp hata sayfasına geçer; ana ekrana eklenmiş uygulamada bu bembeyaz ekrandır ve yenilemeden dönmez.
   * Bu yüzden yalnız bağlantı açıkken ve sunucu az önce 204 ile yanıt vermişse gidilir.
   */
  function awakeTick() {
    var conn = PC.app && PC.app.conn;
    if (document.hidden || !conn || conn.state !== 'open') { return; }
    var url = util.httpBase() + '/api/awake';
    var xhr = new XMLHttpRequest();
    var done = false;
    var guard = setTimeout(function () { done = true; try { xhr.abort(); } catch (e) { /* yok say */ } }, 1500);
    xhr.onreadystatechange = function () {
      if (xhr.readyState !== 4 || done) { return; }
      done = true;
      clearTimeout(guard);
      if (xhr.status === 204 && !document.hidden && conn.state === 'open') {
        window.location.href = url + '?t=' + util.now();
      }
    };
    try {
      xhr.open('GET', url + '?p=' + util.now(), true);
      xhr.send();
    } catch (e) { clearTimeout(guard); }
  }

  function started() {
    if (reported) { return; }
    reported = true;
    util.report('info', 'Ekranı açık tut çalışıyor: ' + method);
  }

  function start() {
    if (!enabled || running() || document.hidden) { return; }
    try {
      if (method === 'wakelock') {
        navigator.wakeLock.request('screen').then(function (l) {
          lock = l;
          started();
        }, function () { /* sonraki dokunuşta yeniden dener */ });
      } else if (method === 'video') {
        if (!video) { video = makeVideo(); }
        var result = video.play();
        if (result && result.then) { result.then(started, function () { /* sonraki dokunuşta */ }); } else { started(); }
      } else {
        timer = setInterval(awakeTick, 15000);
        started();
      }
    } catch (e) { /* desteklenmiyor: sessiz */ }
  }

  function stop() {
    if (lock) { try { lock.release(); } catch (e) { /* yok say */ } lock = null; }
    if (video) { video.pause(); }
    if (timer) { clearInterval(timer); timer = null; }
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
