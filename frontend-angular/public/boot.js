// İlk boyamadan önce çalışır (index.html <head> içinde, defer / async olmadan yüklenir). Satır içi <script> yerine ayrı
// dosyadır: Content-Security-Policy satır içi script'e izin vermez (nginx security-headers.conf, script-src 'self').
// React (frontend/public) ve Angular (frontend-angular/public) kopyaları aynıdır.

// Paylaşım adresi /m/<maç> (MatchRoute.matchUrl): sunucuda önizleme sayfası uygulamaya yönlendirir; sayfa doğrudan
// uygulamaya düşerse (ör. geliştirmede Vite) aynı maç #match/<maç> olarak açılır.
(function () {
  var m = /^\/m\/(\d{1,10})\/?$/.exec(window.location.pathname);
  if (m) history.replaceState(null, '', '/#match/' + m[1]);
})();

// Tema: kayıtlı seçim, yoksa sistem tercihi; açılışta yanlış tema bir an bile görünmesin.
// Anahtar ThemeToggle.tsx / theme-toggle.ts'teki THEME_KEY ile aynı olmalı.
(function () {
  var theme = null;
  try { theme = localStorage.getItem('matchforecast.theme'); } catch (e) { /* gizli pencere vb. */ }
  if (theme !== 'light' && theme !== 'dark')
    theme = window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
  document.documentElement.dataset.theme = theme;
})();

// Dil (i18n.ts buradan okur; LANG_KEY ile aynı anahtar):
// ?lang= (ör. şifre sıfırlama e-postasındaki bağlantı) > kayıtlı seçim > tarayıcı dili (tr ise tr, değilse en).
(function () {
  var key = 'matchforecast.lang';
  var url = new URL(window.location.href);
  var lang = url.searchParams.get('lang');
  if (lang === 'tr' || lang === 'en') {
    try { localStorage.setItem(key, lang); } catch (e) { /* yok say */ }
    url.searchParams.delete('lang');
    history.replaceState(null, '', url);
  } else {
    try { lang = localStorage.getItem(key); } catch (e) { lang = null; }
  }
  if (lang !== 'tr' && lang !== 'en')
    lang = (navigator.language || 'tr').toLowerCase().indexOf('tr') === 0 ? 'tr' : 'en';
  document.documentElement.lang = lang;
  document.title = lang === 'en' ? 'Match Forecast' : 'Maç Analiz';
})();