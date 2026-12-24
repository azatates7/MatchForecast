/*
 * Maç adresi: /match/<fikstürId>. Bağlantı paylaşılabilir; tarayıcının geri/ileri tuşu seçilen maçlar arasında gezer. Eski #match/<fikstürId> bağlantıları da açılır (currentRoute).
 * Router kullanılmaz; App popstate ve hashchange'i dinler. Yönetim ve hesap görünümleri #admin / #account olarak kalır. Maçı görme yetkisini API denetler (ör. misafir yalnızca bugünün izinli ligindeki maçları açabilir), burası yalnızca adresi okur/yazar.
 * Not: frontend/src/MatchRoute.ts ile bu dosya birbirinin kopyasıdır, birlikte güncelleyin.
 */
export const matchPath = (id: number) => `/match/${id}`;

/*
 * Maç bağlantısına (<a href="/match/...">) düz sol tık: uygulama maçı aynı sekmede kendisi açar, tarayıcının gezinmesi durdurulur ve true döner.
 * Ctrl / Cmd / Shift / Alt ile ya da orta tuşla tıklamada false: tarayıcı yeni sekme / pencere açar. Sağ tık menüsündeki "yeni sekmede aç" da bağlantı olduğu için çalışır.
 */
export const isPlainClick = (e: { button: number; ctrlKey: boolean; metaKey: boolean; shiftKey: boolean; altKey: boolean; preventDefault: () => void }): boolean => {
  if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey)
    return false;

  e.preventDefault();

  return true;
};

// "/match/1557485" => 1557485; başka her şey (boş, #admin, bozuk sayı) => null
export const parseMatchPath = (route: string): number | null => {
  const m = /^\/match\/(\d{1,10})\/?$/.exec(route);
  if (!m)
    return null;

  const id = Number(m[1]);

  return id > 0 && id <= 2_147_483_647 ? id : null;
};

/*
 * Adresteki görünüm: "#admin/...", "#account", "/match/<id>" ya da boş (ana sayfa).
 * Eski maç bağlantısı (#match/<id>: önceki bildirimler, paylaşılmış mesajlar) aynı maçın yeni adresine çevrilir; geçmişe kayıt eklenmez.
 */
export const currentRoute = (): string => {
  const old = parseMatchPath(location.hash.replace(/^#/, '/'));
  if (old !== null)
    history.replaceState(null, '', matchPath(old));

  return location.hash || (parseMatchPath(location.pathname) === null ? '' : location.pathname);
};

// Sayfa yenilenmeden adrese gider (geçmişe kayıt ekler). PushState olay üretmediği için App'in dinlediği popstate burada gönderilir. Aynı adres yeniden eklenmez.
export const navigate = (url: string) => {
  if (url !== location.pathname + location.hash)
    history.pushState(null, '', url);

  dispatchEvent(new PopStateEvent('popstate'));
};

/*
 * Paylaşılacak tam adres (ör. https://matchforecast.online/m/1557485): sunucudaki önizleme sayfasıdır (maça özel başlık, Open Graph), o da uygulamadaki /match/<maç> adresine geçer.
 * Adres çubuğundan kopyalanan /match/<maç> için önizlemeyi nginx, bilinen önizleme botlarına verir; /m/<maç> bütün botlarda çalışır.
 */
export const matchUrl = (id: number) => `${location.origin}/m/${id}`;

// Adresi geçmişe yeni kayıt eklemeden değiştirir (otomatik seçimde geri tuşu boş ekrana dönmesin). Olay üretmez.
export const replaceRoute = (url: string) => history.replaceState(null, '', url);

// Bir anın İstanbul takvimindeki günü (YYYY-MM-DD); API ve fikstür tarihleri bu saat dilimindedir.
export const istanbulDate = (d: Date) => {
  const parts = new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Istanbul', year: 'numeric', month: '2-digit', day: '2-digit' })
    .formatToParts(d);
  const get = (type: string) => parts.find(p => p.type === type)?.value ?? '';

  return `${get('year')}-${get('month')}-${get('day')}`;
};

/*
 * Seçilebilir tarihler: matches.any-date yetkisi olmayanlar (Admin dışındakiler) dünü, bugünü ve yarını (İstanbul) seçebilir; yetkisi olanlar için sınır yok (geçmiş dahil). API de aynı kuralı uygular (dünün listesinde yalnızca analizi olan maçlar). Misafir yalnızca bugünü görür (App). ISO tarihler (YYYY-MM-DD) metin olarak karşılaştırılabilir.
 */
export const MATCH_DAYS_AHEAD = 1;
export const MATCH_DAYS_BACK = 1;

// ISO günü (YYYY-MM-DD) days gün kaydırır.
export const addDays = (iso: string, days: number) => {
  const d = new Date(`${iso}T12:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);

  return d.toISOString().slice(0, 10);
};

export const selectableRange = () => {
  const today = istanbulDate(new Date());

  return { min: addDays(today, -MATCH_DAYS_BACK), max: addDays(today, MATCH_DAYS_AHEAD) };
};

export const isSelectableDate = (iso: string, anyDate: boolean) => {
  if (anyDate)
    return true;

  const { min, max } = selectableRange();

  return iso >= min && iso <= max;
};

// Aralık dışındaki tarihi en yakın seçilebilir güne çeker (yetkisi olana dokunmaz).
export const clampMatchDate = (iso: string, anyDate: boolean) => {
  if (anyDate)
    return iso;

  const { min, max } = selectableRange();

  return iso < min ? min : iso > max ? max : iso;
};