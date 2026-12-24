import { TestBed } from '@angular/core/testing';
import { App } from './app';
import { I18nService } from './core/i18n/i18n.service';

describe('App', () => {
  beforeEach(async () => {
    // API'ye gerçek istek atılmasın: token ve boş maç listesi döner.
    globalThis.fetch = (async (url: string) =>
      new Response(JSON.stringify(String(url).includes('/auth/token') ? { accessToken: 't' } : []), { status: 200 })) as typeof fetch;

    await TestBed.configureTestingModule({
      imports: [App],
    }).compileComponents();
  });

  it('should create the app', () => {
    const fixture = TestBed.createComponent(App);
    expect(fixture.componentInstance).toBeTruthy();
  });

  it('should render brand', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('h1')?.textContent).toContain('Maç Analiz');
  });

  it('leaves a Ctrl / Cmd / middle click on the logo to the browser (new tab)', () => {
    const app = TestBed.createComponent(App).componentInstance as unknown as { goHome(e: MouseEvent): void; query: { (): string; set(v: string): void } };
    const click = (init: MouseEventInit) => {
      const event = new MouseEvent('click', { cancelable: true, ...init });
      app.query.set('gala');
      app.goHome(event);

      return { handled: event.defaultPrevented, query: app.query() };
    };

    expect(click({ ctrlKey: true })).toEqual({ handled: false, query: 'gala' });
    expect(click({ metaKey: true })).toEqual({ handled: false, query: 'gala' });
    expect(click({ button: 1 })).toEqual({ handled: false, query: 'gala' });
    expect(click({})).toEqual({ handled: true, query: '' });
  });

  it('should switch brand and texts to English', async () => {
    const fixture = TestBed.createComponent(App);
    const i18n = TestBed.inject(I18nService);
    i18n.setLang('en');
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('h1')?.textContent).toContain('Match Forecast');
    expect(document.title).toBe('Match Forecast');
    expect(document.documentElement.lang).toBe('en');
    i18n.setLang('tr');
  });
});
