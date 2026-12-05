/*
 * WebSocket bağlantısı: otomatik yeniden bağlanma, abonelikler, komut/cevap eşleştirme.
 * Protokol: docs/protocol.md. ES5.
 */
PC.Connection = (function () {
  'use strict';

  var util = PC.util;
  var HEARTBEAT_MS = 10000;
  // Sensörler her saniye veri gönderir; bu kadar sessizlik ölü bağlantı demektir
  // (iOS uyku sonrası soketi haber vermeden öldürür).
  var STALE_MS = 25000;
  var MAX_RETRY_MS = 10000;
  var COMMAND_TIMEOUT_MS = 10000;
  var TOKEN_KEY = 'pc.token';

  function Connection(url) {
    this.url = url;
    this.ws = null;
    this.state = 'idle';
    this.retry = 0;
    this.retryTimer = null;
    this.lastMessageAt = 0;
    this.topics = [];
    this.pending = {};
    this.seq = 0;
    this.listeners = {};
    this.server = null;
    /** { required, trusted, guestView, device } — hello ve auth mesajlarından. */
    this.auth = { required: false, trusted: false, guestView: true, device: null };

    var self = this;
    setInterval(function () { self.heartbeat(); }, HEARTBEAT_MS);

    // Tablet uykudan / arka plandan dönünce beklemeden yeniden bağlan.
    util.on(document, 'visibilitychange', function () {
      if (!document.hidden) { self.wake(); }
    });
    util.on(window, 'pageshow', function () { self.wake(); });
    util.on(window, 'online', function () { self.wake(); });
  }

  Connection.prototype.on = function (event, handler) {
    (this.listeners[event] = this.listeners[event] || []).push(handler);
  };

  Connection.prototype.emit = function (event, arg) {
    var list = this.listeners[event];
    if (!list) { return; }
    for (var i = 0; i < list.length; i++) {
      try {
        list[i](arg);
      } catch (e) {
        if (window.console) { console.error('[pc] ' + event + ' dinleyicisi hata verdi', e); }
      }
    }
  };

  Connection.prototype.setState = function (state) {
    if (this.state === state) { return; }
    this.state = state;
    this.emit('state', state);
  };

  Connection.prototype.connect = function () {
    var self = this;
    if (this.retryTimer) {
      clearTimeout(this.retryTimer);
      this.retryTimer = null;
    }

    this.detach();
    this.setState('connecting');

    var ws;
    try {
      ws = new WebSocket(this.url);
    } catch (e) {
      this.scheduleReconnect();
      return;
    }

    this.ws = ws;
    if (!this.offlineSince) { this.offlineSince = util.now(); }
    ws.onopen = function () {
      if (self.ws !== ws) { return; }
      // Uzun süre bağlanamadıysa, sonunda bağlanınca bunu da raporla (teşhis için).
      if (self.offlineSince && util.now() - self.offlineSince > 15000) {
        util.report('info', 'Bağlantı yeniden kuruldu (' + Math.round((util.now() - self.offlineSince) / 1000) + ' sn sonra)');
      }
      self.offlineSince = 0;
      self.offlineReported = false;
      self.retry = 0;
      self.lastMessageAt = util.now();
      self.setState('open');
      if (self.topics.length) {
        self.send({ type: 'sub', topics: self.topics });
      }
    };
    ws.onmessage = function (e) {
      if (self.ws !== ws) { return; }
      self.lastMessageAt = util.now();
      self.handleMessage(e.data);
    };
    ws.onclose = function (e) {
      if (self.ws !== ws) { return; }
      self.ws = null;
      self.lastClose = 'kod ' + (e && e.code) + (e && e.reason ? ' ' + e.reason : '');
      self.failPending('disconnected');
      self.scheduleReconnect();
    };
    ws.onerror = function () { /* ardından onclose gelir */ };
  };

  /** Eski soketi, olaylarını kapatarak bırakır; geç gelen onclose yeni bağlantıyı bozmasın. */
  Connection.prototype.detach = function () {
    var old = this.ws;
    if (!old) { return; }
    this.ws = null;
    old.onopen = old.onmessage = old.onclose = old.onerror = null;
    try { old.close(); } catch (e) { /* yok say */ }
  };

  Connection.prototype.scheduleReconnect = function () {
    var self = this;
    this.setState('offline');
    if (!this.offlineSince) { this.offlineSince = util.now(); }
    // 15 sn'den uzun bağlanamazsa bir kez sunucuya bildir (HTTP çalışıyorsa log'a düşer).
    if (!this.offlineReported && util.now() - this.offlineSince > 15000) {
      this.offlineReported = true;
      util.report('error', 'WebSocket bağlanamıyor: ' + this.url + ' (son kapanış: ' + (this.lastClose || 'yok') + ', deneme ' + this.retry + ')');
    }
    var delay = Math.min(MAX_RETRY_MS, 500 * Math.pow(2, this.retry));
    this.retry++;
    this.retryTimer = setTimeout(function () { self.connect(); }, delay);
  };

  Connection.prototype.wake = function () {
    if (this.state !== 'open' || util.now() - this.lastMessageAt > STALE_MS) {
      this.retry = 0;
      this.connect();
    }
  };

  Connection.prototype.heartbeat = function () {
    if (this.state !== 'open') { return; }
    if (util.now() - this.lastMessageAt > STALE_MS) {
      this.connect();
      return;
    }
    this.send({ type: 'ping', ts: util.now() });
  };

  Connection.prototype.send = function (message) {
    if (!this.ws || this.ws.readyState !== 1) { return false; }
    this.ws.send(JSON.stringify(message));
    return true;
  };

  /** Konuları ekler; bağlantı koparsa yeniden bağlanınca otomatik tekrar abone olunur. */
  Connection.prototype.subscribe = function (topics) {
    var added = [];
    for (var i = 0; i < topics.length; i++) {
      if (util.indexOf(this.topics, topics[i]) < 0) {
        this.topics.push(topics[i]);
        added.push(topics[i]);
      }
    }
    if (added.length) { this.send({ type: 'sub', topics: added }); }
  };

  /**
   * Komut gönderir. callback({ok, data, error}) her durumda bir kez çağrılır:
   * cevap, zaman aşımı veya bağlantı kopması.
   */
  Connection.prototype.command = function (action, args, callback) {
    var self = this;
    var id = 'c' + (++this.seq);
    var done = callback || function () {};

    if (!this.send({ type: 'cmd', id: id, action: action, args: args || {} })) {
      var offline = { ok: false, error: { code: 'offline', message: 'PC\'ye bağlı değil — komut gönderilemedi' } };
      this.emit('commandFailed', { action: action, result: offline });
      done(offline);
      return;
    }

    this.pending[id] = {
      action: action,
      callback: done,
      timer: setTimeout(function () {
        self.resolve(id, { ok: false, error: { code: 'timeout', message: 'Cevap gelmedi' } });
      }, COMMAND_TIMEOUT_MS)
    };
  };

  Connection.prototype.resolve = function (id, result) {
    var entry = this.pending[id];
    if (!entry) { return; }
    delete this.pending[id];
    clearTimeout(entry.timer);
    if (!result.ok && result.error && result.error.code === 'unauthorized') {
      this.emit('unauthorized', result);
    } else if (!result.ok) {
      this.emit('commandFailed', { action: entry.action, result: result });
    }
    entry.callback(result);
  };

  /** Sunucunun HTTP kökü (ws://host:8770/ws → http://host:8770): kapak görseli gibi dosyalar için. */
  Connection.prototype.httpBase = function () {
    return this.url.replace(/^ws/, 'http').replace(/\/ws$/, '');
  };

  /** Komut gönderebilir mi (PC'nin kendisi, eşleştirilmiş cihaz ya da eşleştirme kapalı). */
  Connection.prototype.canCommand = function () {
    return !this.auth.required || this.auth.trusted || !!this.auth.device;
  };

  Connection.prototype.requestPairing = function (name) {
    return this.send({ type: 'pair.request', name: name });
  };

  /** PC'deki panelden: bekleyen isteği kod yazmadan onayla (sunucu yalnız güvenilir bağlantıdan kabul eder). */
  Connection.prototype.approvePairing = function (id) {
    return this.send({ type: 'pair.approve', id: id });
  };

  /** Bu tarayıcıda kayıtlı eşleştirme token'ı var mı (sunucu henüz doğrulamamış olabilir). */
  Connection.prototype.hasToken = function () {
    return !!util.storageGet(TOKEN_KEY);
  };

  Connection.prototype.confirmPairing = function (code) {
    return this.send({ type: 'pair.confirm', code: code });
  };

  /** Bu cihazın eşleştirmesini unut (token silinir). */
  Connection.prototype.forgetDevice = function () {
    util.storageRemove(TOKEN_KEY);
    this.auth.device = null;
    this.emit('auth', this.auth);
  };

  Connection.prototype.handleAuth = function (msg) {
    if (msg.ok) {
      this.auth.device = msg.device;
    } else {
      // Token geçersiz (PC'de cihaz silinmiş olabilir): unut, yeniden eşleştirme gerekecek.
      util.storageRemove(TOKEN_KEY);
      this.auth.device = null;
    }
    this.emit('auth', this.auth);
  };

  Connection.prototype.handlePair = function (msg) {
    if (msg.state === 'paired' && msg.token) {
      util.storageSet(TOKEN_KEY, msg.token);
      this.auth.device = msg.device;
      this.emit('auth', this.auth);
    }
    this.emit('pair', msg);
  };

  Connection.prototype.failPending = function (code) {
    for (var id in this.pending) {
      if (this.pending.hasOwnProperty(id)) {
        this.resolve(id, { ok: false, error: { code: code, message: 'Bağlantı koptu' } });
      }
    }
  };

  Connection.prototype.handleMessage = function (raw) {
    var msg;
    try {
      msg = JSON.parse(raw);
    } catch (e) {
      return;
    }

    switch (msg.type) {
      case 'event':
        // Canlı (saklı olmayan) olayın ts'i sunucunun şu anki saati: farkı buradan sürekli güncelle.
        if (!msg.retained && msg.ts) { util.setClockOffset(msg.ts - util.now()); }
        this.emit('event', msg);
        break;
      case 'result':
        this.resolve(msg.id, msg);
        break;
      case 'hello':
        if (msg.time) { util.setClockOffset(msg.time - util.now()); }
        this.server = msg.server;
        var a = msg.auth || {};
        this.auth = { required: !!a.required, trusted: !!a.trusted, guestView: a.guestView !== false, device: null };
        // Kayıtlı token varsa her bağlantıda (yeniden bağlanmada da) kendini tanıt.
        var token = util.storageGet(TOKEN_KEY);
        if (token && !this.auth.trusted) { this.send({ type: 'auth', token: token }); }
        this.emit('hello', msg);
        this.emit('auth', this.auth);
        break;
      case 'auth':
        this.handleAuth(msg);
        break;
      case 'pair':
        this.handlePair(msg);
        break;
      case 'pairing':
        this.emit('pairing', msg.pending || []);
        break;
      case 'error':
        if (window.console) { console.warn('[pc] sunucu hatası: ' + msg.code + ' ' + msg.message); }
        break;
      default:
        break;
    }
  };

  return Connection;
})();
