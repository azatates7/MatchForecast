import { Component, ElementRef, effect, inject, input, signal, untracked, viewChild } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { SECTION_KEYS, SECTION_LABEL, activeSection, swipeSection, type SectionKey } from '../core/absences';
import { attachSwipe } from './swipe';

// Bölüme gidilirken etkin çip kilidinin en uzun süresi (scrollend gelmeyen tarayıcı ya da kaydırma gerekmeyen hedef için).
const SCROLL_LOCK_MS = 900;

/*
 * Maç sayfasındaki bölüm gezinme çubuğu: üst barın (telefonda skor çubuğunun) altında yapışkan; çipe dokununca bölüme kayar, ekrandaki bölümün çipi yeşil olur.
 * Bölümler data-section özniteliğiyle işaretlidir; maç makalesinde olmayan bölümün çipi çıkmaz (genişte sağ sütundaki puan durumu bölüm sayılmaz).
 * Bazı bölümler sonradan yüklenir (son 5 maç, puan durumu), bu yüzden liste makaledeki değişiklikler izlenerek (MutationObserver) güncellenir.
 * Katlanmış "Maç ayrıntıları" içindeki bölüme gidilirken bölüm önce açılır.
 * Dokunmatik ekranda maç makalesinde sola kaydırınca sonraki, sağa kaydırınca önceki bölüme gidilir (swipeSection).
 * Çipe dokununca (ya da kaydırınca) hedef çip hemen etkin olur; sayfa kayarken aradan geçen bölümler çipi değiştirmez, çubuk da yatayda yumuşak kaydırılmaz (iki yumuşak kaydırma çakışınca sayfa kaydırması takılıyordu). Kilit scrollend ile, gelmezse SCROLL_LOCK_MS sonra kalkar.
 * Takım sekmeli bölümlerde (Son 5 Maç, Eksikler, İlk 11) önce takım değişir; son / ilk takımdayken hareket bölüm geçişine kalır (attachSwipe).
 * React karşılığı: frontend/src/components/SectionNav.tsx
 */
@Component({
  selector: 'app-section-nav',
  template: `
    <nav #nav class="section-nav" [attr.aria-label]="i18n.t('nav.aria')" [hidden]="present().length < 2">
      @for (k of present(); track k) {
        <button type="button" [attr.data-target]="k" [attr.aria-current]="k === (active() ?? present()[0]) ? 'true' : null" (click)="go(k)">{{ i18n.t(labels[k]) }}</button>
      }
    </nav>
  `,
})
export class SectionNav {
  protected readonly i18n = inject(I18nService);
  readonly matchId = input.required<number>();
  protected readonly labels = SECTION_LABEL;
  protected readonly present = signal<SectionKey[]>([]);
  protected readonly active = signal<SectionKey | null>(null);
  // Bölüme gidilirken hedef bölüm; doluyken kaydırma etkin çipi değiştirmez.
  private lock: SectionKey | null = null;
  // Görünüm çizilince dolar; etkiler (effect) ona bağlıdır, çizilmeden çalışmaz.
  private readonly nav = viewChild<ElementRef<HTMLElement>>('nav');

  private root(nav: HTMLElement): ParentNode {
    return nav.closest('article') ?? document.body;
  }

  // Makaledeki bölümler; içerik değiştikçe yeniden taranır.
  private readonly sectionWatcher = effect(onCleanup => {
    this.matchId();
    const nav = this.nav()?.nativeElement;
    if (!nav)
      return;

    const root = this.root(nav);
    const scan = () => {
      const next = SECTION_KEYS.filter(k => root.querySelector(`[data-section="${k}"]`));
      const prev = untracked(() => this.present());
      if (prev.length !== next.length || prev.some((k, i) => k !== next[i]))
        this.present.set(next);
    };
    scan();
    const observer = new MutationObserver(scan);
    observer.observe(root as Node, { childList: true, subtree: true });
    onCleanup(() => observer.disconnect());
  });

  // Etkin bölüm: çubuğun altından geçen son bölüm (activeSection); kaydırmada en çok karede bir hesaplanır.
  private readonly scrollWatcher = effect(onCleanup => {
    const keys = this.present();
    const nav = this.nav()?.nativeElement;
    if (!nav)
      return;

    const root = this.root(nav);
    let frame = 0;
    const update = () => {
      frame = 0;
      if (this.lock)
        return;

      const bottom = nav.getBoundingClientRect().bottom;
      const tops = keys.map(k => ({ key: k, top: root.querySelector(`[data-section="${k}"]`)?.getBoundingClientRect().top ?? Infinity }));
      this.active.set(activeSection(tops, bottom));
    };
    const onScroll = () => {
      if (!frame)
        frame = requestAnimationFrame(update);
    };
    update();
    addEventListener('scroll', onScroll, { passive: true });
    onCleanup(() => {
      removeEventListener('scroll', onScroll);
      if (frame)
        cancelAnimationFrame(frame);
    });
  });

  // Maç makalesinde kaydırma: sonraki / önceki bölüm. Çubuk gizliyken (iki bölümden az) çalışmaz.
  private readonly swipeWatcher = effect(onCleanup => {
    const nav = this.nav()?.nativeElement;
    if (!nav)
      return;

    onCleanup(attachSwipe(this.root(nav) as HTMLElement, dir => {
      const keys = this.present();
      const next = keys.length >= 2 ? swipeSection(keys, this.active(), dir) : null;
      if (next)
        this.go(next);

      return next !== null;
    }));
  });

  // Etkin çip çubukta görünür kalır (yatay kaydırma; sayfa dikeyde kaymaz).
  private readonly chipFollower = effect(() => {
    this.active();
    const nav = this.nav()?.nativeElement;
    if (!nav)
      return;

    queueMicrotask(() => {
      const chip = nav.querySelector<HTMLElement>('[aria-current="true"]');
      if (chip && (chip.offsetLeft < nav.scrollLeft || chip.offsetLeft + chip.offsetWidth > nav.scrollLeft + nav.clientWidth))
        nav.scrollTo({ left: chip.offsetLeft - 16, behavior: this.lock ? 'auto' : 'smooth' });
    });
  });

  protected go(key: SectionKey) {
    const nav = this.nav()?.nativeElement;
    const target = nav && this.root(nav).querySelector<HTMLElement>(`[data-section="${key}"]`);
    if (!target)
      return;

    // Katlanır bölüm (en olası tahminler) gidilince açılır.
    if (target instanceof HTMLDetailsElement)
      target.open = true;

    // Hedef çip hemen etkin; kaydırma bitince (scrollend) ya da en geç SCROLL_LOCK_MS sonra kilit kalkar.
    this.lock = key;
    this.active.set(key);
    let timer = 0;
    const release = () => {
      if (this.lock === key)
        this.lock = null;

      clearTimeout(timer);
      removeEventListener('scrollend', release);
    };
    timer = window.setTimeout(release, SCROLL_LOCK_MS);
    addEventListener('scrollend', release, { once: true });
    const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;
    target.scrollIntoView({ behavior: reduceMotion ? 'auto' : 'smooth', block: 'start' });
  }
}