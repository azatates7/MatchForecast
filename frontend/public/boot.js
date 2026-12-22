// İlk boyamadan önce çalışır (index.html <head> içinde, defer / async olmadan yüklenir). Satır içi <script> yerine ayrı
// dosyadır: Content-Security-Policy satır içi script'e izin vermez (nginx security-headers.conf, script-src 'self').
// React (frontend/public) ve Angular (frontend-angular/public) kopyaları aynıdır.

// Paylaşım adresi /m/<maç> (MatchRoute.matchUrl): sunucuda önizleme sayfası uygulamaya yönlendirir; sayfa doğrudan
// uygulamaya düşerse (ör. geliştirmede Vite) aynı maç #match/<maç> olarak açılır.
(function () {
  var m = /^\/m\/(\d{1,10})\/?$/.exec(window.location.pathname);
  if (m) history.replaceState(null, '', '/#match/' + m[1]);
})();

// Tema: kayıtlı seçim, yoksa varsayılan KARANLIK (sistem tercihine bakılmaz); açılışta yanlış tema bir an bile görünmesin.
// Anahtar ThemeToggle.tsx / theme-toggle.ts'teki THEME_KEY ile aynı olmalı.
(function () {
  var theme = null;
  try { theme = localStorage.getItem('matchforecast.theme'); } catch (e) { /* gizli pencere vb. */ }
  if (theme !== 'light' && theme !== 'dark')
    theme = 'dark';
  document.documentElement.dataset.theme = theme;
})();

// Dil (i18n.ts buradan okur; LANG_KEY ile aynı anahtar):
// ?lang= (ör. şifre sıfırlama e-postasındaki bağlantı) > kayıtlı seçim > tarayıcı dili (tr ise tr, de ise de, değilse en).
(function () {
  var key = 'matchforecast.lang';
  var url = new URL(window.location.href);
  var lang = url.searchParams.get('lang');
  if (lang === 'tr' || lang === 'en' || lang === 'de') {
    try { localStorage.setItem(key, lang); } catch (e) { /* yok say */ }
    url.searchParams.delete('lang');
    history.replaceState(null, '', url);
  } else {
    try { lang = localStorage.getItem(key); } catch (e) { lang = null; }
  }
  if (lang !== 'tr' && lang !== 'en' && lang !== 'de') {
    var nav = (navigator.language || 'tr').toLowerCase();
    lang = nav.indexOf('tr') === 0 ? 'tr' : nav.indexOf('de') === 0 ? 'de' : 'en';
  }
  document.documentElement.lang = lang;
  document.title = lang === 'tr' ? 'Maç Analiz' : lang === 'de' ? 'Spielanalyse' : 'Match Forecast';
})();

// Uzun aradan dönüş: sekme / ana ekran uygulaması en az 10 dakika arka planda kaldıysa öne gelince sayfa yeniden yüklenir
// (maçlar, skorlar, öne çıkanlar ve varsa yeni yayınlanan sürüm; adres korunduğu için açık maç yeniden açılır).
// Telefon arka plandaki sayfanın JavaScript'ini durdurduğu için 5 dakikalık sessiz liste yenilemesi orada çalışmaz.
// Yönetim sayfasında (#admin) ve bir form alanı odaktayken yenilenmez: kaydedilmemiş giriş kaybolmasın.
(function () {
  var STALE_MS = 10 * 60 * 1000;
  var hiddenAt = document.hidden ? Date.now() : null;

  function busy() {
    var a = document.activeElement;
    return window.location.hash.indexOf('#admin') === 0
      || (a && (a.tagName === 'INPUT' || a.tagName === 'TEXTAREA' || a.tagName === 'SELECT' || a.isContentEditable));
  }

  function check() {
    if (hiddenAt !== null && Date.now() - hiddenAt >= STALE_MS && !busy()) {
      window.location.reload();
      return;
    }
    hiddenAt = null;
  }

  document.addEventListener('visibilitychange', function () {
    if (document.hidden) hiddenAt = Date.now();
    else check();
  });
  // Geri / ileri önbelleğinden dönen sayfa (bfcache): kapanırken pagehide ile işaretlenir.
  window.addEventListener('pagehide', function () { hiddenAt = Date.now(); });
  window.addEventListener('pageshow', function (e) { if (e.persisted) check(); });
})();

// Aşağı çekerek yenileme: yalnızca ana ekrana eklenmiş uygulamada (tarayıcı çubuğu ve yenileme düğmesi yok; tarayıcıda
// sayfanın kendi aşağı çekme yenilemesi zaten var). Sayfa ve dokunulan kaydırma alanı en üstteyken parmak aşağı
// çekilince üstte bir ok görünür; eşik geçilip bırakılırsa sayfa yeniden yüklenir. Menü / pencere içinde çalışmaz.
(function () {
  var standalone = window.matchMedia('(display-mode: standalone)').matches || window.navigator.standalone === true;
  if (!standalone || !('ontouchstart' in window)) return;

  var THRESHOLD = 70;
  var MAX = 110;
  var start = null;
  var pull = 0;
  var el = null;

  function scrolled(t) {
    for (var n = t; n && n !== document.documentElement; n = n.parentElement)
      if (n.scrollTop > 0) return true;
    return window.scrollY > 0;
  }

  function indicator() {
    if (!el) {
      el = document.createElement('div');
      el.className = 'ptr';
      el.setAttribute('aria-hidden', 'true');
      el.innerHTML = '<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" '
        + 'stroke-linecap="round" stroke-linejoin="round"><path d="M12 5v14M6 13l6 6 6-6"/></svg>';
      document.body.appendChild(el);
    }
    return el;
  }

  function show(px, ready) {
    var i = indicator();
    i.style.transform = 'translate(-50%, ' + (px - 48) + 'px) rotate(' + (ready ? 180 : 0) + 'deg)';
    i.style.opacity = String(Math.min(1, px / THRESHOLD));
    i.classList.toggle('is-ready', ready);
  }

  function reset() {
    start = null;
    pull = 0;
    if (el) {
      el.style.transform = '';
      el.style.opacity = '0';
      el.classList.remove('is-ready');
    }
  }

  document.addEventListener('touchstart', function (e) {
    var t = e.target;
    if (e.touches.length !== 1 || scrolled(t) || (t.closest && t.closest('[role="dialog"], [aria-modal="true"], .top-menu.is-open'))) {
      start = null;
      return;
    }
    start = { x: e.touches[0].clientX, y: e.touches[0].clientY };
    pull = 0;
  }, { passive: true });

  document.addEventListener('touchmove', function (e) {
    if (!start) return;
    var dy = e.touches[0].clientY - start.y;
    var dx = Math.abs(e.touches[0].clientX - start.x);
    // Yukarı kaydırma ya da yatay hareket (lig şeridi, tablo) çekme sayılmaz.
    if (dy <= 0 || dx > dy) {
      reset();
      return;
    }
    pull = Math.min(MAX, dy * 0.5);
    show(pull, pull >= THRESHOLD);
  }, { passive: true });

  document.addEventListener('touchend', function () {
    if (start && pull >= THRESHOLD) {
      indicator().classList.add('is-loading');
      window.location.reload();
      return;
    }
    reset();
  }, { passive: true });
  document.addEventListener('touchcancel', reset, { passive: true });
})();