import { Component, ElementRef, inject, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getNotificationSettings, saveNotificationSettings } from '../core/api';
import type { NotificationSettings } from '../core/types';

/*
 * Üst bardaki zil: favori maç bildirim tercihleri (kadrolar açıklanınca / maç başlayınca). Tercih hesaba bağlıdır; her
 * değişiklik hemen kaydedilir (başarısızsa geri alınır). Panel dışına tıklayınca veya Esc ile kapanır. Misafirde görünmez.
 * React karşılığı: frontend/src/components/NotifySettings.tsx
 */
type Status = 'idle' | 'saved' | 'failed';

@Component({
  selector: 'app-notify-settings',
  host: { class: 'notify', '(document:mousedown)': 'onDocumentClick($event)', '(document:keydown.escape)': 'open.set(false)' },
  template: `
    <button type="button" class="cache-btn notify-btn" [attr.aria-expanded]="open()" aria-haspopup="dialog"
      [title]="i18n.t('notify.open')" [attr.aria-label]="i18n.t('notify.open')" (click)="toggle()">
      <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
        <path d="M6 16V11a6 6 0 1 1 12 0v5l1.5 2h-15z" /><path d="M10 20.5a2 2 0 0 0 4 0" />
      </svg>
    </button>
    @if (open()) {
      @let s = settings();
      <div class="notify-panel" role="dialog" [attr.aria-label]="i18n.t('notify.title')">
        <h2>{{ i18n.t('notify.title') }}</h2>
        <p>{{ i18n.t('notify.intro') }}</p>
        <label>
          <input type="checkbox" [checked]="s?.lineups ?? true" [disabled]="!s" (change)="change('lineups', $any($event.target).checked)" />
          {{ i18n.t('notify.lineups') }}
        </label>
        <label>
          <input type="checkbox" [checked]="s?.kickoff ?? true" [disabled]="!s" (change)="change('kickoff', $any($event.target).checked)" />
          {{ i18n.t('notify.kickoff') }}
        </label>
        <p class="notify-status" [class.is-error]="status() === 'failed'" role="status">
          {{ status() === 'saved' ? i18n.t('notify.saved') : status() === 'failed' ? i18n.t('notify.failed') : '' }}
        </p>
        <p>{{ i18n.t('notify.deviceNote') }}</p>
      </div>
    }
  `,
})
export class NotifySettings {
  protected readonly i18n = inject(I18nService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  protected readonly open = signal(false);
  protected readonly settings = signal<NotificationSettings | null>(null);
  protected readonly status = signal<Status>('idle');

  // İlk açılışta okunur; sonra bellekteki değer kullanılır.
  protected toggle() {
    this.open.update(v => !v);
    this.status.set('idle');
    if (this.open() && !this.settings())
      getNotificationSettings().then(s => this.settings.set(s)).catch(() => this.status.set('failed'));
  }

  protected onDocumentClick(e: MouseEvent) {
    if (this.open() && !this.host.nativeElement.contains(e.target as Node)) this.open.set(false);
  }

  protected change(key: keyof NotificationSettings, value: boolean) {
    const previous = this.settings();
    if (!previous) return;
    const next = { ...previous, [key]: value };
    this.settings.set(next);
    saveNotificationSettings(next)
      .then(saved => { this.settings.set(saved); this.status.set('saved'); })
      .catch(() => { this.settings.set(previous); this.status.set('failed'); });
  }
}