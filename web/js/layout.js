/*
 * Sunucudan gelen düzeni (topic "layout") sayfalara ve ızgaraya çizer.
 * CSS Grid iOS 9'da yok: widget'lar yüzde ile mutlak konumlanır.
 * Yazı boyutu tek ızgara hücresinin piksel boyutundan hesaplanır; tüm ölçüler "em" olduğu için
 * düzen her ekran boyutunda orantılı kalır.
 * Dikey ekranda yatay ızgara (cols > rows) otomatik çevrilir: (x, y, w, h) → (y, x, h, w).
 * Düzende "autoRotate": false ile kapatılır. ES5.
 */
PC.Layout = (function () {
  'use strict';

  var util = PC.util;
  var el = util.el;
  var PAGE_KEY = 'pc.page';
  var SWIPE_MIN = 60;
  var THEME_KEY = 'pc.theme';

  function Layout(app, pagesEl, tabbarEl, store, conn) {
    this.app = app;
    this.pagesEl = pagesEl;
    this.tabbarEl = tabbarEl;
    this.store = store;
    this.conn = conn;
    this.pages = [];
    this.active = -1;
    this.grid = { cols: 6, rows: 4 };
    this.autoRotate = true;
    this.rotated = null;
    this.autoPage = null;     // otomatik açılan sayfanın kimliği (program çalışırken)
    this.autoFrom = null;     // program açılmadan önceki sayfa: kapanınca buraya dönülür
    this.installSwipe();
    var self = this;
    store.on('state:autopage', function (data) { self.applyAutoPage(data); });
  }

  /**
   * Sunucu: { page, app } — düzende bu programa bağlı sayfa (Tasarımcı → sayfa ayarı). Program açılınca
   * o sayfaya geçilir, kapanınca önceki sayfaya dönülür. Kullanıcı arada başka sayfaya geçtiyse ona dokunulmaz.
   */
  Layout.prototype.applyAutoPage = function (data) {
    var id = data && data.page ? String(data.page) : null;
    var current = this.active >= 0 && this.pages[this.active] ? this.pages[this.active].id : null;
    if (id) {
      if (id === this.autoPage) { return; }
      var index = this.indexOf(id);
      if (index < 0) { return; }
      if (!this.autoPage) { this.autoFrom = current; }
      this.autoPage = id;
      this.show(index, true);
    } else if (this.autoPage) {
      var back = this.autoFrom;
      var stayed = current === this.autoPage;
      this.autoPage = null;
      this.autoFrom = null;
      if (stayed && back && this.indexOf(back) >= 0) { this.show(this.indexOf(back), true); }
    }
  };

  Layout.prototype.indexOf = function (id) {
    for (var i = 0; i < this.pages.length; i++) {
      if (this.pages[i].id === id) { return i; }
    }
    return -1;
  };

  Layout.prototype.render = function (layout) {
    var keepId = this.active >= 0 && this.pages[this.active] ? this.pages[this.active].id : util.storageGet(PAGE_KEY);
    this.clear();

    Layout.applyTheme(document.documentElement, layout.theme);
    util.storageSet(THEME_KEY, layout.theme || "");
    this.grid = layout.grid || { cols: 6, rows: 4 };
    this.autoRotate = layout.autoRotate !== false;
    if (PC.keepAwake) { PC.keepAwake.set(layout.keepAwake !== false); }
    this.rotated = null;

    var pages = layout.pages || [];
    var topics = [];
    var self = this;
    var hasAuto = false;

    for (var p = 0; p < pages.length; p++) {
      var def = pages[p];
      // Ayar ekranından kapatılan sayfa ("hidden": true) tablette görünmez.
      if (def.hidden) { continue; }
      var pageEl = el('div', 'page', this.pagesEl);
      var page = { id: def.id || String(p), name: def.name || ('Sayfa ' + (p + 1)), el: pageEl, widgets: [] };
      this.pages.push(page);
      if (def.autoApps && def.autoApps.length) { hasAuto = true; }

      var widgets = def.widgets || [];
      for (var w = 0; w < widgets.length; w++) {
        var item = this.createWidget(page, widgets[w]);
        if (item) {
          page.widgets.push(item);
          for (var t = 0; t < item.instance.topics.length; t++) { topics.push(item.instance.topics[t]); }
        }
      }
    }

    if (hasAuto) { topics.push('autopage'); }
    if (topics.length) { this.conn.subscribe(topics); }

    this.renderTabs();
    util.toggleClass(this.app, 'has-tabs', this.pages.length > 1);
    util.toggleClass(this.app, 'is-empty', this.pages.length === 0);

    var start = 0;
    for (var i = 0; i < this.pages.length; i++) {
      if (this.pages[i].id === keepId) { start = i; }
    }
    this.active = -1;
    this.resize();
    if (this.pages.length) { this.show(start); }

    // Sekme çubuğu görünür olunca alan değişir; bir kare sonra yeniden ölç.
    setTimeout(function () { self.resize(); }, 0);
  };

  Layout.prototype.createWidget = function (page, def) {
    var frame = el('div', 'w-frame', page.el);
    var self = this;
    var ctx = {
      frame: frame,
      def: def,
      props: def.props || {},
      store: this.store,
      conn: this.conn,
      isVisible: function () { return self.pages[self.active] === page; }
    };

    // Konum ve boyut sınıfları widget oluşmadan önce: widget ölçülerini bunlara göre alır.
    this.place(frame, def, false);

    try {
      return { def: def, frame: frame, instance: PC.widgets.create(def.type, ctx) };
    } catch (e) {
      if (window.console) { console.error('[pc] widget oluşturulamadı: ' + def.id, e); }
      frame.parentNode.removeChild(frame);
      return null;
    }
  };

  /** Widget çerçevesini ızgaraya yerleştirir; rotated ise x↔y ve w↔h yer değiştirir. */
  Layout.prototype.place = function (frame, def, rotated) {
    var x = rotated ? def.y : def.x;
    var y = rotated ? def.x : def.y;
    var w = rotated ? def.h : def.w;
    var h = rotated ? def.w : def.h;
    var cols = rotated ? this.grid.rows : this.grid.cols;
    var rows = rotated ? this.grid.cols : this.grid.rows;

    frame.className = 'w-frame w-w' + w + ' w-h' + h + ' w-type-' + def.type;
    frame.style.left = (x / cols * 100) + '%';
    frame.style.top = (y / rows * 100) + '%';
    frame.style.width = (w / cols * 100) + '%';
    frame.style.height = (h / rows * 100) + '%';
  };

  Layout.prototype.clear = function () {
    for (var p = 0; p < this.pages.length; p++) {
      var widgets = this.pages[p].widgets;
      for (var w = 0; w < widgets.length; w++) {
        try { widgets[w].instance.destroy(); } catch (e) { /* yok say */ }
      }
    }
    this.pages = [];
    this.pagesEl.innerHTML = '';
    this.tabbarEl.innerHTML = '';
  };

  Layout.prototype.renderTabs = function () {
    var self = this;
    for (var i = 0; i < this.pages.length; i++) {
      (function (index) {
        var tab = el('div', 'tab', self.tabbarEl, self.pages[index].name);
        self.pages[index].tab = tab;
        util.onTap(tab, function () { self.show(index); });
      })(i);
    }
    this.fitTabs();
  };

  /**
   * Sekmeler ekrana sığmıyorsa (telefonda 7-8 sayfa) çubuk yatay kaydırılır: ortalama kalkar (yoksa baştaki
   * sekmeler ekranın solundan taşar ve ulaşılamaz) ve açık sekme görünür alana getirilir.
   */
  Layout.prototype.fitTabs = function () {
    var bar = this.tabbarEl;
    if (!bar) { return; }
    util.toggleClass(bar, 'is-scroll', false);
    var over = bar.scrollWidth > bar.clientWidth + 1;
    util.toggleClass(bar, 'is-scroll', over);
    this.revealTab();
  };

  Layout.prototype.revealTab = function () {
    var bar = this.tabbarEl;
    var page = this.pages[this.active];
    if (!bar || !page || !page.tab || bar.className.indexOf('is-scroll') < 0) { return; }
    var tab = page.tab;
    var left = tab.offsetLeft;   // çubuk position:absolute: sekmelerin offsetParent'ı
    if (left < bar.scrollLeft + 8) {
      bar.scrollLeft = Math.max(0, left - 24);
    } else if (left + tab.offsetWidth > bar.scrollLeft + bar.clientWidth - 8) {
      bar.scrollLeft = left + tab.offsetWidth - bar.clientWidth + 24;
    }
  };

  Layout.prototype.show = function (index, auto) {
    if (index < 0 || index >= this.pages.length || index === this.active) { return; }

    for (var i = 0; i < this.pages.length; i++) {
      var on = i === index;
      util.toggleClass(this.pages[i].el, 'is-active', on);
      if (this.pages[i].tab) { util.toggleClass(this.pages[i].tab, 'is-active', on); }
    }

    this.active = index;
    // Otomatik (programa göre) açılan sayfa kalıcı tercih sayılmaz.
    if (!auto) { util.storageSet(PAGE_KEY, this.pages[index].id); }
    this.revealTab();
    this.resizePage(this.pages[index]);
  };

  Layout.prototype.resize = function () {
    var width = this.pagesEl.clientWidth;
    var height = this.pagesEl.clientHeight;
    if (!width || !height) { return; }

    var rotated = this.autoRotate && height > width && this.grid.cols > this.grid.rows;
    if (rotated !== this.rotated) {
      this.rotated = rotated;
      for (var p = 0; p < this.pages.length; p++) {
        var widgets = this.pages[p].widgets;
        for (var w = 0; w < widgets.length; w++) {
          this.place(widgets[w].frame, widgets[w].def, rotated);
        }
      }
    }

    var cols = rotated ? this.grid.rows : this.grid.cols;
    var rows = rotated ? this.grid.cols : this.grid.rows;
    var cellW = width / cols;
    var cellH = height / rows;
    // Hücrenin kısa kenarının ~%13'ü: iPad mini yatayda ~22 px, telefonda alt sınır 9 px.
    var base = Math.max(9, Math.min(30, Math.min(cellW, cellH * 1.15) * 0.13));
    this.pagesEl.style.fontSize = base.toFixed(2) + 'px';

    this.fitTabs();
    if (this.active >= 0) { this.resizePage(this.pages[this.active]); }
  };

  Layout.prototype.resizePage = function (page) {
    for (var i = 0; i < page.widgets.length; i++) {
      try { page.widgets[i].instance.resize(); } catch (e) { /* yok say */ }
    }
  };

  /** Yatay kaydırma ile sayfa değiştirme. */
  Layout.prototype.installSwipe = function () {
    var self = this;
    var startX = 0;
    var startY = 0;
    var tracking = false;

    var pagesEl = this.pagesEl;
    // Kaydırıcı (fan hızı, ses, renk, parlaklık...) sürüklerken sayfa değişmesin: dokunuş bir kaydırıcı
    // çubuğundan ("...-track" sınıfı) ya da "no-swipe" işaretli öğeden başladıysa sayfa kaydırması izlenmez.
    var NO_SWIPE = /(^|\s)(no-swipe|[\w-]*-track)(\s|$)/;
    function onControl(node) {
      for (; node && node !== pagesEl; node = node.parentNode) {
        if (typeof node.className === 'string' && NO_SWIPE.test(node.className)) { return true; }
      }
      return false;
    }

    util.on(this.pagesEl, 'touchstart', function (e) {
      if (e.touches.length !== 1 || onControl(e.target)) { tracking = false; return; }
      startX = e.touches[0].clientX;
      startY = e.touches[0].clientY;
      tracking = true;
    }, true);

    util.on(this.pagesEl, 'touchend', function (e) {
      if (!tracking) { return; }
      tracking = false;
      var t = e.changedTouches[0];
      var dx = t.clientX - startX;
      var dy = t.clientY - startY;
      if (Math.abs(dx) < SWIPE_MIN || Math.abs(dx) < Math.abs(dy) * 1.5) { return; }
      self.show(self.active + (dx < 0 ? 1 : -1));
    }, true);
  };

  /**
   * Temayı uygular: düzen dosyasındaki "theme" (ör. "fable") → kök öğede "theme-fable" sınıfı.
   * Boş ya da "classic" = varsayılan görünüm. Ayar ekranı aynı işlevi önizleme tuvaline uygular.
   */
  Layout.applyTheme = function (node, theme) {
    var cls = (node.className || '').replace(/(^|\s)theme-[\w-]+/g, '').replace(/^\s+|\s+$/g, '');
    if (theme && theme !== 'classic' && /^[\w-]+$/.test(theme)) { cls += (cls ? ' ' : '') + 'theme-' + theme; }
    node.className = cls;
  };

  // Açılışta son bilinen tema: düzen sunucudan gelene kadar yanlış görünümle açılmasın.
  // (Ayar ekranı bu dosyayı yalnız applyTheme için yükler; orada tema sadece önizleme tuvaline uygulanır.)
  if (!/(^|\s)admin(\s|$)/.test(document.documentElement.className)) {
    Layout.applyTheme(document.documentElement, util.storageGet(THEME_KEY));
  }

  return Layout;
})();
