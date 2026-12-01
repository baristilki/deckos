/*
 * PcCompanion web istemcisi — ortak yardımcılar.
 * ES5 ZORUNLU (iOS 9.3.5 Safari): var, function, XMLHttpRequest. let/const, => , `şablon`, class,
 * Promise, fetch, Object.assign, Array.prototype.find/includes KULLANMA.
 */
var PC = window.PC || {};
window.PC = PC;

PC.util = (function () {
  'use strict';

  var supportsPassive = false;
  try {
    var opts = Object.defineProperty({}, 'passive', {
      get: function () { supportsPassive = true; return true; }
    });
    window.addEventListener('pc-test', null, opts);
    window.removeEventListener('pc-test', null, opts);
  } catch (e) { /* eski tarayıcı */ }

  function now() {
    return new Date().getTime();
  }

  // Sunucu saati − cihaz saati (ms). Eski iPad'lerin saati dakikalarca kayık olabilir;
  // sunucudan gelen zaman damgalarıyla (kod süresi, medya konumu, sıfırlanma) hesap hep bununla yapılır.
  var clockOffset = 0;

  function serverNow() {
    return now() + clockOffset;
  }

  function setClockOffset(offset) {
    clockOffset = offset;
  }

  function el(tag, className, parent, text) {
    var node = document.createElement(tag);
    if (className) { node.className = className; }
    if (text !== undefined && text !== null) { node.appendChild(document.createTextNode(String(text))); }
    if (parent) { parent.appendChild(node); }
    return node;
  }

  /** textContent'i yalnızca değiştiyse yazar (gereksiz yeniden çizimi önler). */
  function setText(node, text) {
    var value = String(text);
    if (node.textContent !== value) { node.textContent = value; }
  }

  function hasClass(node, name) {
    return (' ' + node.className + ' ').indexOf(' ' + name + ' ') >= 0;
  }

  function toggleClass(node, name, on) {
    var has = hasClass(node, name);
    if (on && !has) {
      node.className = node.className ? node.className + ' ' + name : name;
    } else if (!on && has) {
      node.className = (' ' + node.className + ' ').replace(' ' + name + ' ', ' ').replace(/^\s+|\s+$/g, '');
    }
  }

  function on(target, type, handler, passive) {
    var opt = false;
    if (supportsPassive) { opt = { passive: passive !== false, capture: false }; }
    target.addEventListener(type, handler, opt);
  }

  function off(target, type, handler) {
    target.removeEventListener(type, handler, false);
  }

  function isArray(value) {
    return Object.prototype.toString.call(value) === '[object Array]';
  }

  function toArray(value) {
    if (value === undefined || value === null) { return []; }
    return isArray(value) ? value : [value];
  }

  function indexOf(list, value) {
    for (var i = 0; i < list.length; i++) {
      if (list[i] === value) { return i; }
    }
    return -1;
  }

  function debounce(fn, ms) {
    var timer = null;
    return function () {
      if (timer) { clearTimeout(timer); }
      timer = setTimeout(function () { timer = null; fn(); }, ms);
    };
  }

  function storageGet(key) {
    try { return window.localStorage.getItem(key); } catch (e) { return null; }
  }

  /** iOS özel modunda localStorage yazımı hata fırlatır; sessizce yok say. */
  function storageSet(key, value) {
    try { window.localStorage.setItem(key, value); } catch (e) { /* yok say */ }
  }

  function storageRemove(key) {
    try { window.localStorage.removeItem(key); } catch (e) { /* yok say */ }
  }

  /** Sunucunun HTTP kökü: ?server=IP:PORT verilmişse o, değilse sayfanın geldiği adres. */
  function httpBase() {
    var server = queryParam('server');
    if (server) { return /^https?:\/\//.test(server) ? server : 'http://' + server.replace(/^wss?:\/\//, '').replace(/\/ws$/, ''); }
    return window.location.protocol + '//' + window.location.host;
  }

  /**
   * Sunucu loguna kayıt (POST /api/client-log). Tabletin ekranı görülemediği için teşhisin yolu bu;
   * WebSocket kurulamasa da çalışsın diye düz XMLHttpRequest. Hata verirse sessizce yok sayılır.
   */
  function report(level, message) {
    try {
      if (window.location.protocol === 'file:' && !queryParam('server')) { return; }
      var xhr = new XMLHttpRequest();
      xhr.open('POST', httpBase() + '/api/client-log', true);
      xhr.setRequestHeader('Content-Type', 'application/json');
      xhr.send(JSON.stringify({ level: level, message: String(message).slice(0, 1500), ua: navigator.userAgent }));
    } catch (e) { /* yok say */ }
  }

  // Yakalanmamış her JS hatası sunucuya (aynı hatayı tekrar tekrar göndermeden).
  var reportedErrors = {};
  window.onerror = function (message, source, line, column) {
    var key = message + '@' + line;
    if (!reportedErrors[key]) {
      reportedErrors[key] = true;
      report('error', 'JS hatası: ' + message + ' (' + String(source || '').replace(/^.*\//, '') + ':' + line + ':' + (column || 0) + ')');
    }
    return false;
  };

  function queryParam(name) {
    var match = new RegExp('[?&]' + name + '=([^&#]*)').exec(window.location.search);
    return match ? decodeURIComponent(match[1].replace(/\+/g, ' ')) : null;
  }

  /**
   * Hızlı dokunma: touchstart'ta "basılı" görünümü, parmak kaymadan kalkarsa handler.
   * 300 ms tıklama gecikmesi ve ardından gelen "hayalet" click engellenir; fare ile de çalışır.
   */
  function onTap(node, handler) {
    var startX = 0;
    var startY = 0;
    var tracking = false;
    var lastTouchEnd = 0;

    function press(isOn) { toggleClass(node, 'is-pressed', isOn); }

    on(node, 'touchstart', function (e) {
      var t = e.touches[0];
      startX = t.clientX;
      startY = t.clientY;
      tracking = true;
      press(true);
    }, true);

    on(node, 'touchmove', function (e) {
      if (!tracking) { return; }
      var t = e.touches[0];
      if (Math.abs(t.clientX - startX) > 12 || Math.abs(t.clientY - startY) > 12) {
        tracking = false;
        press(false);
      }
    }, true);

    on(node, 'touchend', function (e) {
      press(false);
      if (!tracking) { return; }
      tracking = false;
      lastTouchEnd = now();
      if (e.cancelable) { e.preventDefault(); }
      handler(e);
    }, false);

    on(node, 'touchcancel', function () {
      tracking = false;
      press(false);
    }, true);

    on(node, 'click', function (e) {
      if (now() - lastTouchEnd < 600) { return; }
      handler(e);
    }, true);
  }

  return {
    now: now,
    serverNow: serverNow,
    setClockOffset: setClockOffset,
    el: el,
    setText: setText,
    hasClass: hasClass,
    toggleClass: toggleClass,
    on: on,
    off: off,
    isArray: isArray,
    toArray: toArray,
    indexOf: indexOf,
    debounce: debounce,
    storageGet: storageGet,
    storageSet: storageSet,
    storageRemove: storageRemove,
    queryParam: queryParam,
    httpBase: httpBase,
    report: report,
    onTap: onTap,
    supportsPassive: supportsPassive
  };
})();
