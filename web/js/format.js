/*
 * Sensör değerlerini ekrana uygun metne, renge ve doluluk oranına çevirir. ES5.
 */
PC.format = (function () {
  'use strict';

  // Sensör tipine göre varsayılan vurgu rengi (props.color ile değiştirilebilir).
  var TYPE_COLORS = {
    // Normal sıcaklıkta sakin yeşil; ısındıkça heat() turuncu/kırmızıya çevirir.
    Temperature: '#3ecf8e',
    Load: '#4f8cff',
    Clock: '#a78bfa',
    Power: '#f5c542',
    Throughput: '#2dd4bf',
    Data: '#60a5fa',
    SmallData: '#60a5fa',
    Fan: '#22d3ee',
    Control: '#22d3ee',
    Voltage: '#f472b6'
  };

  // Uyarı / kritik eşikleri; props.warn / props.crit ile değiştirilebilir.
  var THRESHOLDS = {
    Temperature: [75, 88],
    Load: [85, 95]
  };

  // Bu tiplerde değer zaten yüzde: çubuk 0–100.
  var PERCENT_TYPES = { Load: true, Control: true, Level: true, Humidity: true };

  function fixed(value, digits) {
    var factor = Math.pow(10, digits);
    return (Math.round(value * factor) / factor).toFixed(digits);
  }

  /** Türkçe ondalık ayırıcı (virgül). */
  function tr(text) {
    return text.replace('.', ',');
  }

  function bytesPerSecond(value) {
    var units = ['B/s', 'KB/s', 'MB/s', 'GB/s'];
    var i = 0;
    while (value >= 1000 && i < units.length - 1) {
      value = value / 1024;
      i++;
    }
    return { text: tr(fixed(value, value < 10 && i > 0 ? 1 : 0)), unit: units[i] };
  }

  /**
   * @returns {{text: string, unit: string}}
   */
  function value(v, sensor) {
    if (v === null || v === undefined || !sensor) { return { text: '—', unit: sensor ? sensor.unit : '' }; }

    switch (sensor.type) {
      case 'Throughput':
        return bytesPerSecond(v);
      case 'SmallData':
        return v >= 1024 ? { text: tr(fixed(v / 1024, 1)), unit: 'GB' } : { text: fixed(v, 0), unit: 'MB' };
      case 'Data':
        return { text: tr(fixed(v, 1)), unit: 'GB' };
      case 'Clock':
        return v >= 1000 ? { text: tr(fixed(v / 1000, 2)), unit: 'GHz' } : { text: fixed(v, 0), unit: 'MHz' };
      case 'Power':
        return { text: tr(fixed(v, v < 100 ? 1 : 0)), unit: 'W' };
      case 'Voltage':
        return { text: tr(fixed(v, 3)), unit: 'V' };
      case 'Factor':
        return { text: tr(fixed(v, 2)), unit: '' };
      default:
        return { text: fixed(v, 0), unit: sensor.unit };
    }
  }

  function color(sensor, props) {
    if (props && props.color) { return props.color; }
    return (sensor && TYPE_COLORS[sensor.type]) || '#4f8cff';
  }

  /** 0–1 arası doluluk; ölçeği belli değilse null (çubuk gösterilmez). */
  function ratio(v, sensor, props) {
    if (v === null || v === undefined || !sensor) { return null; }
    var max = props && typeof props.max === 'number' ? props.max : null;
    if (max === null) {
      if (PERCENT_TYPES[sensor.type]) {
        max = 100;
      } else if (sensor.type === 'Temperature') {
        max = 100;
      } else {
        return null;
      }
    }
    return Math.max(0, Math.min(1, v / max));
  }

  /** "ok" | "warn" | "crit" */
  function tone(v, sensor, props) {
    if (v === null || v === undefined || !sensor) { return 'ok'; }
    var defaults = THRESHOLDS[sensor.type];
    var warn = props && typeof props.warn === 'number' ? props.warn : (defaults ? defaults[0] : null);
    var crit = props && typeof props.crit === 'number' ? props.crit : (defaults ? defaults[1] : null);
    if (crit !== null && v >= crit) { return 'crit'; }
    if (warn !== null && v >= warn) { return 'warn'; }
    return 'ok';
  }

  // Isı rengi durakları (°C → RGB): amber → turuncu → kızıl → kırmızı. Aradaki değerler karışım.
  // İlk durağın altı "normal": renk verilmez, rakam beyaz kalır.
  // 65: modern CPU'lar boşta 50–60 °C'de gezinir; daha düşük eşik boşta bile renk değiştirir.
  var HEAT_STOPS = [
    [65, [255, 190, 80]],
    [75, [255, 138, 60]],
    [85, [255, 88, 60]],
    [92, [255, 50, 75]]
  ];

  /** Normal sıcaklıkta ısı çubuğunun rengi. */
  var COOL_COLOR = '#3ecf8e';

  /** Sıcaklık için yumuşak geçişli renk; sıcaklık değilse veya normal aralıktaysa null. */
  function heat(v, sensor) {
    if (v === null || v === undefined || !sensor || sensor.type !== 'Temperature') { return null; }
    var first = HEAT_STOPS[0];
    var last = HEAT_STOPS[HEAT_STOPS.length - 1];
    if (v < first[0]) { return null; }
    if (v >= last[0]) { return rgb(last[1]); }
    for (var i = 1; i < HEAT_STOPS.length; i++) {
      var b = HEAT_STOPS[i];
      if (v <= b[0]) {
        var a = HEAT_STOPS[i - 1];
        var t = (v - a[0]) / (b[0] - a[0]);
        return rgb([
          a[1][0] + (b[1][0] - a[1][0]) * t,
          a[1][1] + (b[1][1] - a[1][1]) * t,
          a[1][2] + (b[1][2] - a[1][2]) * t
        ]);
      }
    }
    return rgb(last[1]);
  }

  function rgb(c) {
    return 'rgb(' + Math.round(c[0]) + ',' + Math.round(c[1]) + ',' + Math.round(c[2]) + ')';
  }

  // LibreHardwareMonitor okuyamadığı sensörlerde null yerine 0 döner.
  // Çalışan bir PC'de 0 °C, 0 MHz ya da 0 W fiziksel olarak mümkün değil: "okunamadı" say.
  var ZERO_MEANS_UNKNOWN = { Temperature: true, Clock: true, Power: true };

  // Çekirdek sürücüsü (PawnIO) olmadan okunamayan sensör tipleri.
  var DRIVER_TYPES = { Temperature: true, Clock: true, Power: true, Voltage: true, Fan: true, Control: true };

  /** Değer okunamıyorsa kullanıcıya en olası nedeni söyler. */
  function unreadReason(store, sensor) {
    var driver = store.catalog && store.catalog.driver;
    if (driver && !driver.installed && sensor && DRIVER_TYPES[sensor.type]) { return driver.name + ' gerekli'; }
    if (store.server && !store.server.elevated) { return 'Yönetici gerekli'; }
    return '';
  }

  /** Ham değeri gösterime hazırlar: okunamayan değer null olur. */
  function clean(v, sensor) {
    if (v === undefined || v === null) { return null; }
    if (v === 0 && sensor && ZERO_MEANS_UNKNOWN[sensor.type]) { return null; }
    return v;
  }

  function isPercentScale(sensor) {
    return !!sensor && (PERCENT_TYPES[sensor.type] === true);
  }

  return {
    heat: heat,
    coolColor: COOL_COLOR,
    unreadReason: unreadReason,
    clean: clean,
    value: value,
    color: color,
    ratio: ratio,
    tone: tone,
    isPercentScale: isPercentScale
  };
})();
