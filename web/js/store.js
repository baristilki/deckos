/*
 * İstemci tarafı veri deposu: sensör kataloğu, değerler, geçmiş ve diğer topic durumları.
 * Widget'lar buraya abone olur; ağ katmanını bilmezler. ES5.
 */
PC.Store = (function () {
  'use strict';

  var util = PC.util;
  var HISTORY_LENGTH = 60;

  function Store() {
    this.catalog = null;
    this.values = [];
    this.indexById = {};
    this.hardwareById = {};
    this.history = {};
    this.historyWanted = {};
    this.states = {};
    this.listeners = {};
    this.resolveCache = {};
    /** hello mesajındaki sunucu bilgisi: { name, version, machine, elevated } */
    this.server = null;
  }

  Store.prototype.on = function (event, handler) {
    (this.listeners[event] = this.listeners[event] || []).push(handler);
    var self = this;
    return function () {
      var list = self.listeners[event];
      var i = list ? util.indexOf(list, handler) : -1;
      if (i >= 0) { list.splice(i, 1); }
    };
  };

  Store.prototype.emit = function (event, arg) {
    var list = this.listeners[event];
    if (!list) { return; }
    // Kopya: dinleyici kendini kaldırırsa döngü bozulmasın.
    list = list.slice();
    for (var i = 0; i < list.length; i++) {
      try {
        list[i](arg);
      } catch (e) {
        if (window.console) { console.error('[pc] store dinleyicisi hata verdi', e); }
      }
    }
  };

  Store.prototype.setCatalog = function (catalog) {
    this.catalog = catalog;
    this.indexById = {};
    this.hardwareById = {};
    this.resolveCache = {};
    this.history = {};

    var i;
    for (i = 0; i < catalog.sensors.length; i++) {
      this.indexById[catalog.sensors[i].id] = i;
    }
    for (i = 0; i < catalog.hardware.length; i++) {
      this.hardwareById[catalog.hardware[i].id] = catalog.hardware[i];
    }

    this.emit('catalog', catalog);
  };

  Store.prototype.setValues = function (data) {
    // Katalogla uyuşmayan değerler: yeni katalog yolda, bu tick'i atla.
    if (!this.catalog || data.rev !== this.catalog.rev) { return; }
    this.values = data.v;

    for (var key in this.historyWanted) {
      if (this.historyWanted.hasOwnProperty(key)) {
        var index = +key;
        var buffer = this.history[index] || (this.history[index] = []);
        buffer.push(this.values[index]);
        if (buffer.length > HISTORY_LENGTH) { buffer.shift(); }
      }
    }

    this.emit('values', this.values);
  };

  Store.prototype.setState = function (topic, data) {
    this.states[topic] = data;
    this.emit('state:' + topic, data);
  };

  Store.prototype.sensor = function (index) {
    return this.catalog && index >= 0 ? this.catalog.sensors[index] : null;
  };

  Store.prototype.value = function (index) {
    var v = index >= 0 ? this.values[index] : null;
    return v === undefined ? null : v;
  };

  /** Bu sensör için son 60 değer tutulsun (sparkline). */
  Store.prototype.trackHistory = function (index) {
    if (index >= 0) { this.historyWanted[index] = true; }
  };

  Store.prototype.historyOf = function (index) {
    return this.history[index] || [];
  };

  /**
   * Bir sensörü bulur. Seçici:
   *  - "/amdcpu/0/load/0"            → kimlikle birebir
   *  - { hw: ["GpuNvidia","GpuAmd"],  → donanım tipi, sıra = tercih
   *      hwName: ["Total Memory"],    → donanım adı, sıra = tercih
   *      type: "Load",                → sensör tipi (zorunlu)
   *      name: ["GPU Core","D3D 3D"] } → sensör adı, sıra = tercih
   * Önce donanım tercihi, sonra ad tercihi, sonra katalog sırası kazanır.
   * Bulunamazsa -1.
   */
  Store.prototype.resolve = function (selector) {
    if (!this.catalog || !selector) { return -1; }

    if (typeof selector === 'string') {
      var direct = this.indexById[selector];
      return direct === undefined ? -1 : direct;
    }

    var key = JSON.stringify(selector);
    if (this.resolveCache.hasOwnProperty(key)) { return this.resolveCache[key]; }

    var hwTypes = util.toArray(selector.hw);
    var hwNames = util.toArray(selector.hwName);
    var names = util.toArray(selector.name);
    var best = -1;
    var bestScore = null;

    for (var i = 0; i < this.catalog.sensors.length; i++) {
      var s = this.catalog.sensors[i];
      if (selector.type && s.type !== selector.type) { continue; }

      var hw = this.hardwareById[s.hw] || {};
      var hwRank = 0;
      if (hwTypes.length) {
        hwRank = util.indexOf(hwTypes, hw.type);
        if (hwRank < 0) { continue; }
      }

      var hwNameRank = 0;
      if (hwNames.length) {
        hwNameRank = util.indexOf(hwNames, hw.name);
        if (hwNameRank < 0) { continue; }
      }

      var nameRank = 0;
      if (names.length) {
        nameRank = util.indexOf(names, s.name);
        if (nameRank < 0) { continue; }
      }

      var score = [hwRank, hwNameRank, nameRank];
      if (bestScore === null || compareScores(score, bestScore) < 0) {
        best = i;
        bestScore = score;
      }
    }

    this.resolveCache[key] = best;
    return best;
  };

  function compareScores(a, b) {
    for (var i = 0; i < a.length; i++) {
      if (a[i] !== b[i]) { return a[i] - b[i]; }
    }
    return 0;
  }

  return Store;
})();
