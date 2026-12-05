/*
 * Cihaz eşleştirme. ES5.
 *  - Tablet: eşleşmemişse açılır açılmaz istek gönderilir → PC'de Windows bildirimi çıkar. Bildirime tıklanınca
 *    kod yazmadan eşleşir; istenirse bildirimdeki 6 haneli kod da yazılabilir. Vazgeçilirse butona basınca yine sorar.
 *  - PC'nin kendisi (güvenilir bağlantı): bekleyen istekler üstte "İzin ver" ve kodla gösterilir.
 */
PC.Pairing = (function () {
  'use strict';

  var util = PC.util;
  var el = util.el;

  function defaultName() {
    var ua = navigator.userAgent;
    if (/iPad/.test(ua)) { return 'iPad'; }
    if (/iPhone/.test(ua)) { return 'iPhone'; }
    if (/Android/.test(ua)) { return /Mobile/.test(ua) ? 'Android telefon' : 'Android tablet'; }
    return 'Tablet';
  }

  function Pairing(app, conn) {
    this.app = app;
    this.conn = conn;
    this.overlay = null;
    this.notice = null;
    this.countdown = null;
    this.expiresAt = 0;
    this.autoAsked = false;

    var self = this;
    conn.on('pair', function (msg) { self.onPair(msg); });
    conn.on('unauthorized', function () { self.open(); });
    conn.on('pairing', function (list) { self.showNotice(list); });
    // Eşleşmemiş cihaz: sayfa açılınca bir kez kendiliğinden iste (kayıtlı token varsa sunucunun cevabını bekle).
    conn.on('auth', function (auth) {
      if (self.autoAsked || !auth.required || auth.trusted || auth.device || conn.hasToken()) { return; }
      self.autoAsked = true;
      self.open(true);
    });
  }

  // ---------------------------------------------------------------- tablet diyaloğu

  Pairing.prototype.build = function () {
    var self = this;
    var overlay = el('div', 'pair-overlay', this.app);
    var dialog = el('div', 'pair-dialog', overlay);
    var icon = el('div', 'pair-icon', dialog);
    icon.innerHTML = PC.icons.ui('shield');
    el('div', 'pair-title', dialog, 'Bu cihazı eşleştir');
    this.text = el('div', 'pair-text', dialog);

    // 1. adım: ad
    this.step1 = el('div', 'pair-step', dialog);
    this.nameInput = el('input', 'pair-input', this.step1);
    this.nameInput.type = 'text';
    this.nameInput.maxLength = 40;
    this.nameInput.placeholder = 'Cihaz adı';
    var request = el('div', 'pair-btn pair-btn-primary', this.step1, 'Kod iste');

    // 2. adım: kod
    this.step2 = el('div', 'pair-step', dialog);
    this.codeInput = el('input', 'pair-input pair-code', this.step2);
    this.codeInput.type = 'tel';
    this.codeInput.maxLength = 7;
    this.codeInput.placeholder = '••• •••';
    this.codeInput.setAttribute('pattern', '[0-9]*');
    this.codeInput.setAttribute('autocomplete', 'off');
    var confirm = el('div', 'pair-btn pair-btn-primary', this.step2, 'Eşleştir');
    this.timerText = el('div', 'pair-timer', this.step2);

    this.message = el('div', 'pair-message', dialog);
    var cancel = el('div', 'pair-btn pair-btn-ghost', dialog, 'Vazgeç');

    util.onTap(request, function () {
      var name = self.nameInput.value.replace(/^\s+|\s+$/g, '') || defaultName();
      self.setMessage('', false);
      if (!self.conn.requestPairing(name)) { self.setMessage('Bağlantı yok', true); }
    });
    util.onTap(confirm, function () { self.submitCode(); });
    util.onTap(cancel, function () { self.close(); });
    util.on(this.codeInput, 'keyup', function (e) {
      if (e.keyCode === 13) { self.submitCode(); }
    });
    // Arka plana dokununca kapat. onTap değil düz click: onTap touchend'de preventDefault yapar,
    // bu da diyalogdaki metin kutusuna odaklanmayı (iOS klavyesini) engellerdi.
    util.on(overlay, 'click', function (e) {
      if (e.target === overlay) { self.close(); }
    });

    this.overlay = overlay;
  };

  /** request: ad sormadan hemen istek gönder (ilk açılış). */
  Pairing.prototype.open = function (request) {
    if (this.conn.auth.trusted || this.conn.auth.device) { return; }
    if (!this.overlay) { this.build(); }
    this.nameInput.value = this.nameInput.value || defaultName();
    this.codeInput.value = '';
    this.showStep(1);
    util.setText(this.text, 'Butonları kullanmak için bu cihazın PC tarafından onaylanması gerekiyor. Bir kez yapılır.');
    this.setMessage('', false);
    util.toggleClass(this.overlay, 'is-open', true);
    if (request === true) { this.conn.requestPairing(this.nameInput.value); }
  };

  Pairing.prototype.close = function () {
    if (this.overlay) { util.toggleClass(this.overlay, 'is-open', false); }
    this.stopCountdown();
    if (document.activeElement && document.activeElement.blur) { document.activeElement.blur(); }
  };

  Pairing.prototype.showStep = function (n) {
    this.step1.style.display = n === 1 ? '' : 'none';
    this.step2.style.display = n === 2 ? '' : 'none';
  };

  Pairing.prototype.setMessage = function (text, error) {
    util.setText(this.message, text);
    util.toggleClass(this.message, 'is-error', !!error);
  };

  Pairing.prototype.submitCode = function () {
    var code = this.codeInput.value.replace(/\D/g, '');
    if (code.length !== 6) {
      this.setMessage('Kod 6 haneli olmalı', true);
      return;
    }
    this.setMessage('', false);
    this.conn.confirmPairing(code);
  };

  Pairing.prototype.onPair = function (msg) {
    if (!this.overlay) { return; }
    var self = this;
    if (msg.state === 'pending') {
      this.showStep(2);
      util.setText(this.text, 'Bilgisayarda bir bildirim çıktı: tıklayınca bu cihaz kendiliğinden eşleşir. İsterseniz bildirimdeki 6 haneli kodu buraya da yazabilirsiniz.');
      // expiresAt sunucu saatinde: geri sayım da sunucu saatine göre (iPad saati kayık olabilir).
      this.expiresAt = msg.expiresAt || (util.serverNow() + 120000);
      this.startCountdown();
      // iOS klavyeyi yalnız kullanıcı dokunuşuyla açar; yine de diğer cihazlarda imleç hazır olsun.
      try { this.codeInput.focus(); } catch (e) { /* yok say */ }
    } else if (msg.state === 'failed') {
      this.setMessage(msg.reason || 'Eşleştirilemedi', true);
      if (/süresi|yeniden/i.test(msg.reason || '')) { this.showStep(1); this.stopCountdown(); }
    } else if (msg.state === 'paired') {
      this.stopCountdown();
      this.showStep(0);
      util.setText(this.text, '');
      this.setMessage('Eşleştirildi: ' + (msg.device || 'cihaz'), false);
      util.toggleClass(this.message, 'is-success', true);
      setTimeout(function () {
        util.toggleClass(self.message, 'is-success', false);
        self.close();
      }, 1200);
    }
  };

  Pairing.prototype.startCountdown = function () {
    var self = this;
    this.stopCountdown();
    function tick() {
      var left = Math.max(0, Math.round((self.expiresAt - util.serverNow()) / 1000));
      util.setText(self.timerText, left > 0 ? 'Kalan süre: ' + Math.floor(left / 60) + ':' + (left % 60 < 10 ? '0' : '') + (left % 60) : 'Süre doldu');
      if (left <= 0) {
        self.stopCountdown();
        self.showStep(1);
        self.setMessage('Kodun süresi doldu, yeniden kod isteyin.', true);
      }
    }
    tick();
    this.countdown = setInterval(tick, 1000);
  };

  Pairing.prototype.stopCountdown = function () {
    if (this.countdown) { clearInterval(this.countdown); this.countdown = null; }
  };

  // ---------------------------------------------------------------- PC'deki uyarı

  Pairing.prototype.showNotice = function (list) {
    if (!this.notice) {
      this.notice = el('div', 'pair-notice', this.app);
    }
    this.notice.innerHTML = '';
    util.toggleClass(this.notice, 'is-open', list.length > 0);
    for (var i = 0; i < list.length; i++) {
      var item = el('div', 'pair-notice-item', this.notice);
      var left = el('div', 'pair-notice-text', item);
      el('div', 'pair-notice-title', left, 'Eşleştirme isteği: ' + list[i].device);
      el('div', 'pair-notice-sub', left, list[i].remote.replace(/:\d+$/, '') + ' · kod: ' + list[i].code.slice(0, 3) + ' ' + list[i].code.slice(3));
      this.approveButton(item, list[i].id);
    }
  };

  Pairing.prototype.approveButton = function (parent, id) {
    var self = this;
    var btn = el('div', 'pair-btn pair-btn-primary pair-notice-approve', parent, 'İzin ver');
    util.onTap(btn, function () { self.conn.approvePairing(id); });
  };

  return Pairing;
})();
