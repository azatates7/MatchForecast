import { Component, inject, output } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';

/*
 * Misafir favori yıldızına dokununca maç listesinin üstünde çıkan not: favoriler ve bildirimler üyelere açık; "Ücretsiz kayıt ol"
 * misafir oturumunu kapatıp kayıt formunu açar. Görünüm bildirim notuyla aynı (push-note).
 * React karşılığı: frontend/src/components/GuestFavoriteNote.tsx
 */
@Component({
  selector: 'app-guest-favorite-note',
  host: { style: 'display: contents' },
  template: `
    <div class="push-note" role="status">
      <p>
        {{ i18n.t('guestFav.text') }}
        <button type="button" class="push-note-action" (click)="signUp.emit()">{{ i18n.t('guestFav.signUp') }}</button>
      </p>
      <button type="button" (click)="closed.emit()" [attr.aria-label]="i18n.t('push.close')" [title]="i18n.t('push.close')">✕</button>
    </div>
  `,
})
export class GuestFavoriteNote {
  protected readonly i18n = inject(I18nService);
  readonly signUp = output<void>();
  readonly closed = output<void>();
}