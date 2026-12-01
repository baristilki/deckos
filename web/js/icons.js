/*
 * Hava durumu ikonları: satır içi SVG (iOS 9 destekler; emoji eski iOS'ta tutarsız görünür).
 * Anahtarlar sunucudaki WeatherCodes ile aynı:
 * clear-day, clear-night, partly-day, partly-night, cloudy, fog, drizzle, rain, snow, thunder. ES5.
 */
PC.icons = (function () {
  'use strict';

  var SUN = '#ffc94d';
  var MOON = '#d9e0ff';
  var CLOUD = '#e3e9f3';
  var CLOUD_BACK = '#8f9bb0';
  var CLOUD_STORM = '#a7b1c4';
  var RAIN = '#5aa9ff';
  var SNOW = '#ffffff';
  var BOLT = '#ffc94d';

  function svg(body) {
    return '<svg class="wx-svg" viewBox="0 0 64 64" xmlns="http://www.w3.org/2000/svg">' + body + '</svg>';
  }

  function sun(cx, cy, r, rayFrom, rayTo, width) {
    var out = '<circle cx="' + cx + '" cy="' + cy + '" r="' + r + '" fill="' + SUN + '"/>';
    for (var i = 0; i < 8; i++) {
      var a = i * Math.PI / 4;
      var cos = Math.cos(a);
      var sin = Math.sin(a);
      out += '<line x1="' + (cx + cos * rayFrom).toFixed(1) + '" y1="' + (cy + sin * rayFrom).toFixed(1) +
        '" x2="' + (cx + cos * rayTo).toFixed(1) + '" y2="' + (cy + sin * rayTo).toFixed(1) +
        '" stroke="' + SUN + '" stroke-width="' + width + '" stroke-linecap="round"/>';
    }
    return out;
  }

  function moon(transform) {
    return '<path transform="' + transform + '" d="M40 12A20 20 0 1 0 52 44A16 16 0 0 1 40 12Z" fill="' + MOON + '"/>';
  }

  /** Daireler + dikdörtgen birleşimi: düz tabanlı bulut. Kutu yaklaşık x 14–55, y 19–49. */
  function cloud(fill, transform) {
    return '<g transform="' + (transform || '') + '" fill="' + fill + '">' +
      '<circle cx="24" cy="38" r="10"/>' +
      '<circle cx="36" cy="32" r="13"/>' +
      '<circle cx="46" cy="40" r="9"/>' +
      '<rect x="24" y="38" width="22" height="11"/>' +
      '</g>';
  }

  function lines(points, color, width) {
    var out = '';
    for (var i = 0; i < points.length; i++) {
      var p = points[i];
      out += '<line x1="' + p[0] + '" y1="' + p[1] + '" x2="' + p[2] + '" y2="' + p[3] +
        '" stroke="' + color + '" stroke-width="' + width + '" stroke-linecap="round"/>';
    }
    return out;
  }

  var ICONS = {
    'clear-day': function () {
      return svg(sun(32, 32, 11, 17, 24, 3.5));
    },
    'clear-night': function () {
      return svg(moon('translate(-4,2)'));
    },
    'partly-day': function () {
      return svg(sun(22, 22, 8, 12.5, 17.5, 3) + cloud(CLOUD, 'translate(6,8) scale(0.88)'));
    },
    'partly-night': function () {
      return svg(moon('translate(-12,-6) scale(0.7)') + cloud(CLOUD, 'translate(6,8) scale(0.88)'));
    },
    'cloudy': function () {
      return svg(cloud(CLOUD_BACK, 'translate(-6,-8) scale(0.85)') + cloud(CLOUD, 'translate(2,4) scale(0.95)'));
    },
    'fog': function () {
      return svg(cloud(CLOUD, 'translate(0,-8)') +
        lines([[14, 50, 50, 50], [20, 57, 56, 57]], CLOUD_BACK, 3.5));
    },
    'drizzle': function () {
      return svg(cloud(CLOUD, 'translate(0,-8)') +
        lines([[24, 49, 23, 52], [34, 49, 33, 52], [44, 49, 43, 52], [29, 56, 28, 59], [39, 56, 38, 59]], RAIN, 3));
    },
    'rain': function () {
      return svg(cloud(CLOUD, 'translate(0,-8)') +
        lines([[25, 47, 21, 58], [35, 47, 31, 58], [45, 47, 41, 58]], RAIN, 3.5));
    },
    'snow': function () {
      return svg(cloud(CLOUD, 'translate(0,-8)') +
        '<g fill="' + SNOW + '">' +
        '<circle cx="23" cy="50" r="2.6"/><circle cx="33" cy="52" r="2.6"/><circle cx="43" cy="50" r="2.6"/>' +
        '<circle cx="28" cy="58" r="2.6"/><circle cx="38" cy="58" r="2.6"/>' +
        '</g>');
    },
    'thunder': function () {
      return svg(cloud(CLOUD_STORM, 'translate(0,-8)') +
        '<path d="M35 40L27 52H33L30 62L41 48H35L38 40Z" fill="' + BOLT + '"/>');
    }
  };

  var cache = {};

  /** SVG metni; bilinmeyen anahtar için bulut. */
  function weather(key) {
    var k = ICONS[key] ? key : 'cloudy';
    if (!cache[k]) { cache[k] = ICONS[k](); }
    return cache[k];
  }

  // ---------------------------------------------------------------- arayüz ikonları
  // 24×24, renk currentColor (CSS'ten). "f:" ile başlayan parçalar dolgulu, diğerleri 2px çizgi.

  var SLASH = 'M3.5 3.5l17 17';
  var MIC = 'M12 3a3 3 0 0 1 3 3v5a3 3 0 0 1-6 0V6a3 3 0 0 1 3-3zM5.5 11a6.5 6.5 0 0 0 13 0M12 17.5V21M8.5 21h7';
  var HEADPHONES = 'M3.5 17v-4a8.5 8.5 0 0 1 17 0v4M3.5 15.5h3v5h-1.5a1.5 1.5 0 0 1-1.5-1.5zM20.5 15.5h-3v5h1.5a1.5 1.5 0 0 0 1.5-1.5z';
  var SPEAKER = 'f:M4 9.5v5h3.5L12 18.5v-13L7.5 9.5z';

  var UI = {
    'play': ['f:M7.5 4.8v14.4a.8.8 0 0 0 1.2.7l11.4-7.2a.8.8 0 0 0 0-1.4L8.7 4.1a.8.8 0 0 0-1.2.7z'],
    'pause': ['f:M6.5 4.5h3.5v15H6.5zM14 4.5h3.5v15H14z'],
    'next': ['f:M5 5.4v13.2a.7.7 0 0 0 1.1.6l9.4-6.6a.7.7 0 0 0 0-1.2L6.1 4.8a.7.7 0 0 0-1.1.6zM16.5 5h2.5v14h-2.5z'],
    'prev': ['f:M19 5.4v13.2a.7.7 0 0 1-1.1.6l-9.4-6.6a.7.7 0 0 1 0-1.2l9.4-6.6a.7.7 0 0 1 1.1.6zM5 5h2.5v14H5z'],
    'mic': [MIC],
    'mic-off': [MIC, SLASH],
    'headphones': [HEADPHONES],
    'headphones-off': [HEADPHONES, SLASH],
    'volume': [SPEAKER, 'M15.5 9a4 4 0 0 1 0 6M18 6.5a7.5 7.5 0 0 1 0 11'],
    'volume-off': [SPEAKER, 'M16 9.5l5 5M21 9.5l-5 5'],
    'activity': ['M3 12h4l3-7 4 14 3-7h4'],
    'desktop': ['M4 4.5h16a1 1 0 0 1 1 1V15a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V5.5a1 1 0 0 1 1-1zM8.5 20h7M12 16v4'],
    'scissors': ['M6 3.5a2.5 2.5 0 1 1 0 5 2.5 2.5 0 0 1 0-5zM6 15.5a2.5 2.5 0 1 1 0 5 2.5 2.5 0 0 1 0-5zM8.2 7.3L20 18M8.2 16.7L20 6'],
    'folder': ['M3 7.5A1.5 1.5 0 0 1 4.5 6h4l2 2h9A1.5 1.5 0 0 1 21 9.5v8a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z'],
    'calculator': ['M6.5 3h11A1.5 1.5 0 0 1 19 4.5v15a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 5 19.5v-15A1.5 1.5 0 0 1 6.5 3zM8.5 7h7M8.5 12h.01M12 12h.01M15.5 12h.01M8.5 16h.01M12 16h.01M15.5 16h.01'],
    'gamepad': ['M7 8h10a4.5 4.5 0 0 1 4.4 5.4l-.9 3.9a2.3 2.3 0 0 1-3.9 1.1L14.5 16h-5l-2.1 2.4a2.3 2.3 0 0 1-3.9-1.1l-.9-3.9A4.5 4.5 0 0 1 7 8zM8 10.8v3.4M6.3 12.5h3.4M15.5 11.5h.01M17.5 13.5h.01'],
    'play-circle': ['M12 3a9 9 0 1 1 0 18 9 9 0 0 1 0-18z', 'f:M10 8.6v6.8a.5.5 0 0 0 .8.4l5.3-3.4a.5.5 0 0 0 0-.8l-5.3-3.4a.5.5 0 0 0-.8.4z'],
    'lock': ['M6.5 11h11A1.5 1.5 0 0 1 19 12.5v7a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 5 19.5v-7A1.5 1.5 0 0 1 6.5 11zM8 11V8a4 4 0 0 1 8 0v3'],
    'keyboard': ['M3.5 6h17A1.5 1.5 0 0 1 22 7.5v9a1.5 1.5 0 0 1-1.5 1.5h-17A1.5 1.5 0 0 1 2 16.5v-9A1.5 1.5 0 0 1 3.5 6zM6 10h.01M10 10h.01M14 10h.01M18 10h.01M7 14h10'],
    'link': ['M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1'],
    'music': ['M9 18V5.5l11-2V16', 'M6 15a3 3 0 1 1 0 6 3 3 0 0 1 0-6zM17 13a3 3 0 1 1 0 6 3 3 0 0 1 0-6z'],
    'sparkle': ['M12 3l1.9 5.6L19.5 10.5l-5.6 1.9L12 18l-1.9-5.6L4.5 10.5l5.6-1.9z', 'M19 16l.7 2 2 .7-2 .7-.7 2-.7-2-2-.7 2-.7z'],
    'terminal': ['M4.5 4h15A1.5 1.5 0 0 1 21 5.5v13a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 18.5v-13A1.5 1.5 0 0 1 4.5 4zM7 9l3 3-3 3M13 15h4'],
    'shield': ['M12 3l7.5 3v6c0 4.4-3.2 8.1-7.5 9-4.3-.9-7.5-4.6-7.5-9V6z', 'M9 12l2 2 4-4.5'],
    'power': ['M12 3v8M7 6.3a7 7 0 1 0 10 0'],
    'ram': ['M3 7.5h18V16H3zM6.5 16v3M10 16v3M14 16v3M17.5 16v3M6.5 10.5h3v2.5h-3zM10.5 10.5h3v2.5h-3zM14.5 10.5h3v2.5h-3z'],
    'gpu': ['M2.5 6.5h17v10.5h-17zM19.5 9h2M19.5 12.5h2M5.5 20v-3M9 20v-3', 'M11 8.6a3.2 3.2 0 1 1 0 6.4 3.2 3.2 0 0 1 0-6.4z'],
    'mouse': ['M12 3a6 6 0 0 1 6 6v6a6 6 0 0 1-12 0V9a6 6 0 0 1 6-6zM12 3v6'],
    'board': ['M4.5 4.5h15v15h-15zM8 8h4.5v4.5H8zM15.5 8H17M15.5 11H17M8 15.5h9'],
    'layers': ['M12 3l9 5-9 5-9-5z', 'M3 13l9 5 9-5'],
    'home': ['M3.5 11L12 4l8.5 7M6 9.5V20h4.5v-5.5h3V20H18V9.5'],
    'settings': ['M12 8.5a3.5 3.5 0 1 1 0 7 3.5 3.5 0 0 1 0-7z', 'M12 2.5v3M12 18.5v3M2.5 12h3M18.5 12h3M5.3 5.3l2.1 2.1M16.6 16.6l2.1 2.1M5.3 18.7l2.1-2.1M16.6 7.4l2.1-2.1'],
    'globe': ['M12 3a9 9 0 1 1 0 18 9 9 0 0 1 0-18zM3 12h18M12 3c2.5 2.6 3.7 5.6 3.7 9s-1.2 6.4-3.7 9c-2.5-2.6-3.7-5.6-3.7-9S9.5 5.6 12 3z'],
    'mail': ['M3.5 5.5h17A1.5 1.5 0 0 1 22 7v10a1.5 1.5 0 0 1-1.5 1.5h-17A1.5 1.5 0 0 1 2 17V7a1.5 1.5 0 0 1 1.5-1.5zM2.5 6.5l9.5 7 9.5-7'],
    'chat': ['M4.5 4h15A1.5 1.5 0 0 1 21 5.5v10a1.5 1.5 0 0 1-1.5 1.5H9l-5 4v-4h.5A1.5 1.5 0 0 1 3 15.5v-10A1.5 1.5 0 0 1 4.5 4z'],
    'camera': ['M4 7.5h3.5L9 5h6l1.5 2.5H20a1.5 1.5 0 0 1 1.5 1.5v9.5A1.5 1.5 0 0 1 20 20H4a1.5 1.5 0 0 1-1.5-1.5V9A1.5 1.5 0 0 1 4 7.5z', 'M12 10a3.5 3.5 0 1 1 0 7 3.5 3.5 0 0 1 0-7z'],
    'video': ['M3.5 6.5h11A1.5 1.5 0 0 1 16 8v8a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 2 16V8a1.5 1.5 0 0 1 1.5-1.5zM16 10.5l6-3.5v10l-6-3.5'],
    'image': ['M4.5 4h15A1.5 1.5 0 0 1 21 5.5v13a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 18.5v-13A1.5 1.5 0 0 1 4.5 4zM3 16l5-5 4 4 3-3 6 6', 'M15.5 7.5a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3z'],
    'code': ['M8.5 7L3.5 12l5 5M15.5 7l5 5-5 5M13.5 4.5l-3 15'],
    'bolt': ['M13 2.5L4.5 13.5H12l-1 8 8.5-11H12z'],
    'sun': ['M12 7.5a4.5 4.5 0 1 1 0 9 4.5 4.5 0 0 1 0-9zM12 2v2M12 20v2M2 12h2M20 12h2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4'],
    'moon': ['M20 14.5A8.5 8.5 0 1 1 9.5 4a6.5 6.5 0 0 0 10.5 10.5z'],
    'star': ['M12 3l2.8 5.7 6.2.9-4.5 4.4 1.1 6.2L12 17.3l-5.6 2.9 1.1-6.2L3 9.6l6.2-.9z'],
    'heart': ['M12 20s-8-4.7-8-10.5A4.5 4.5 0 0 1 12 7a4.5 4.5 0 0 1 8 2.5C20 15.3 12 20 12 20z'],
    'bell': ['M6 16V11a6 6 0 0 1 12 0v5l1.5 2h-15zM10 20.5h4'],
    'refresh': ['M20 11a8 8 0 0 0-14.3-4.5L4 8.5M4 4v4.5h4.5M4 13a8 8 0 0 0 14.3 4.5l1.7-2M20 20v-4.5h-4.5'],
    'download': ['M12 3.5v12M7 11l5 5 5-5M4 20h16'],
    'upload': ['M12 16V4M7 8.5l5-5 5 5M4 20h16'],
    'trash': ['M4 7h16M9.5 7V4.5h5V7M6 7l1 13h10l1-13M10 11v5M14 11v5'],
    'wifi': ['M2.5 9a14 14 0 0 1 19 0M5.5 12.5a9.5 9.5 0 0 1 13 0M8.5 16a5 5 0 0 1 7 0M12 19.5h.01'],
    'phone': ['M8 2.5h8A1.5 1.5 0 0 1 17.5 4v16a1.5 1.5 0 0 1-1.5 1.5H8A1.5 1.5 0 0 1 6.5 20V4A1.5 1.5 0 0 1 8 2.5zM11 18.5h2'],
    'cpu': ['M7 7h10v10H7zM10 10h4v4h-4zM9.5 3v4M14.5 3v4M9.5 17v4M14.5 17v4M3 9.5h4M3 14.5h4M17 9.5h4M17 14.5h4'],
    'fan': ['M12 10.5a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3z', 'M12 10.5C9 8 9.5 3.5 12.5 3.5s3 4-.5 7zM13.5 12c2.5-3 7-2.5 7 .5s-4 3-7-.5zM12 13.5c3 2.5 2.5 7-.5 7s-3-4 .5-7zM10.5 12c-2.5 3-7 2.5-7-.5s4-3 7 .5z'],
    'thermometer': ['M10 4.5a2 2 0 0 1 4 0v9.3a4 4 0 1 1-4 0zM12 9v7'],
    'plus': ['M12 5v14M5 12h14'],
    'check': ['M5 12.5l4.5 4.5L19 7.5'],
    'x': ['M6 6l12 12M18 6L6 18'],
    'record': ['f:M12 6.5a5.5 5.5 0 1 1 0 11 5.5 5.5 0 0 1 0-11z'],
    'stop': ['f:M6.5 6.5h11v11h-11z'],
    'shuffle': ['M3 7h4l9 10h5M18 14l3 3-3 3M3 17h4l2.5-2.8M13.5 9.8L16 7h5M18 4l3 3-3 3'],
    'clipboard': ['M8.5 4.5H6.5A1.5 1.5 0 0 0 5 6v13.5A1.5 1.5 0 0 0 6.5 21h11a1.5 1.5 0 0 0 1.5-1.5V6a1.5 1.5 0 0 0-1.5-1.5h-2M9 3h6v3H9z']
  };

  var uiCache = {};

  /** Arayüz ikonu SVG metni; bilinmiyorsa null (çağıran metin olarak gösterir). */
  function ui(name) {
    var parts = UI[name];
    if (!parts) { return null; }
    if (!uiCache[name]) {
      var body = '';
      for (var i = 0; i < parts.length; i++) {
        var p = parts[i];
        body += p.indexOf('f:') === 0
          ? '<path d="' + p.slice(2) + '" fill="currentColor"/>'
          : '<path d="' + p + '" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>';
      }
      uiCache[name] = '<svg class="ui-svg" viewBox="0 0 24 24" xmlns="http://www.w3.org/2000/svg">' + body + '</svg>';
    }
    return uiCache[name];
  }

  /** Arayüz ikonlarının adları (PC ayar ekranındaki ikon seçici için). */
  function uiNames() {
    var names = [];
    for (var key in UI) {
      if (UI.hasOwnProperty(key)) { names.push(key); }
    }
    return names;
  }

  return { weather: weather, ui: ui, uiNames: uiNames };
})();
