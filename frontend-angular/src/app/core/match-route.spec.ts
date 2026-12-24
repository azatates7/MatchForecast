import { currentRoute, matchPath, navigate, parseMatchPath } from './match-route';

describe('match-route', () => {
  afterEach(() => history.replaceState(null, '', '/'));

  it('maç adresini okur, başka adresleri maç saymaz', () => {
    expect(parseMatchPath(matchPath(1654403))).toBe(1654403);
    expect(parseMatchPath('/match/1654403/')).toBe(1654403);
    expect(['', '/', '#admin', '#match/5', '/match/0', '/match/abc', '/match/99999999999'].map(parseMatchPath)).toEqual(Array(7).fill(null));
  });

  it('eski #match bağlantısı yeni adrese çevrilir', () => {
    history.replaceState(null, '', '/#match/1654403');

    expect(currentRoute()).toBe('/match/1654403');
    expect(location.pathname + location.hash).toBe('/match/1654403');
  });

  it('yönetim görünümü maç adresinden önce gelir, ana sayfa boştur', () => {
    history.replaceState(null, '', '/match/7#admin/roles');
    expect(currentRoute()).toBe('#admin/roles');

    history.replaceState(null, '', '/');
    expect(currentRoute()).toBe('');
  });

  it('navigate adresi değiştirir ve dinleyenlere haber verir', () => {
    let seen = '';
    const listener = () => { seen = currentRoute(); };
    addEventListener('popstate', listener);
    navigate(matchPath(7));
    removeEventListener('popstate', listener);

    expect(seen).toBe('/match/7');
  });
});
