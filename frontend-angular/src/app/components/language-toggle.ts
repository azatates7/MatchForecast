import { Component, ElementRef, inject, signal } from '@angular/core';
import { LANGS, type Lang } from '../core/i18n/i18n';
import { I18nService } from '../core/i18n/i18n.service';

/*
 * Dil seçici (giriş ekranı ve hesap menüsü): tek düğme, üzerinde seçili dilin kodu (TR / EN) yazar. Tıklayınca dil listesi açılır, seçili dilde ✓ görünür.
 * Liste dışına tıklamak ya da Esc listeyi kapatır; seçim localStorage'da saklanır. Dil eklemek için LANGS ve LANG_NAMES'e satır eklemek yeter.
 * Site adı da dile göre değişir: TR -> "Maç Analiz", EN -> "Match Forecast", DE -> "Spielanalyse".
 * React karşılığı: frontend/src/components/LanguageToggle.tsx
 */
const LANG_NAMES: Record<Lang, string> = { tr: 'Türkçe', en: 'English', de: 'Deutsch' };

@Component({
  selector: 'app-language-toggle',
  host: { '(document:pointerdown)': 'onPointer($event)', '(document:keydown.escape)': 'open.set(false)' },
  template: `
    <div class="lang-menu">
      <button type="button" class="lang-menu-btn" aria-haspopup="listbox" [attr.aria-expanded]="open()"
        [attr.aria-label]="i18n.t('lang.label') + ': ' + names[i18n.lang()]" [attr.title]="i18n.t('lang.label')" (click)="open.set(!open())">
        <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round">
          <circle cx="12" cy="12" r="9" /><path d="M3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18" />
        </svg>
        <span>{{ i18n.lang().toUpperCase() }}</span>
        <svg class="lang-chev" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round">
          <path d="M6 9l6 6 6-6" />
        </svg>
      </button>
      @if (open()) {
        <ul class="lang-pop" role="listbox" [attr.aria-label]="i18n.t('lang.label')">
          @for (l of langs; track l) {
            <li role="presentation">
              <button type="button" role="option" class="lang-opt" [class.is-active]="l === i18n.lang()" [attr.aria-selected]="l === i18n.lang()" (click)="choose(l)">
                <span>{{ names[l] }}</span>
                <span class="lang-opt-code">
                  {{ l.toUpperCase() }}
                  @if (l === i18n.lang()) {
                    <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><path d="M5 12l5 5 9-10" /></svg>
                  }
                </span>
              </button>
            </li>
          }
        </ul>
      }
    </div>
  `,
})
export class LanguageToggle {
  protected readonly i18n = inject(I18nService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly langs = LANGS;
  protected readonly names = LANG_NAMES;
  protected readonly open = signal(false);

  protected onPointer(event: Event) {
    if (this.open() && !this.host.nativeElement.contains(event.target as Node))
      this.open.set(false);
  }

  protected choose(lang: Lang) {
    this.i18n.setLang(lang);
    this.open.set(false);
  }
}