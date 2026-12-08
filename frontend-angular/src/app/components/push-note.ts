import { Component, computed, inject, input, output } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import type { MessageKey } from '../core/i18n/messages';
import type { PushSetup } from '../core/push';

/*
 * Yıldıza dokununca maç listesinin üstünde çıkan bildirim notu: açıldı, iPhone / iPad'de ana ekrana ekleme yönergesi,
 * izin kapalı / verilmedi (favori geri alındı), desteklenmiyor, başarısız. Kapatılınca oturum boyunca aynı not tekrar çıkmaz (App).
 * React karşılığı: frontend/src/components/PushNote.tsx
 */
const TEXT: Partial<Record<PushSetup, MessageKey>> = {
  enabled: 'push.enabled',
  ios: 'push.ios',
  unsupported: 'push.unsupported',
  denied: 'push.denied',
  dismissed: 'push.dismissed',
  failed: 'push.failed',
};

@Component({
  selector: 'app-push-note',
  host: { style: 'display: contents' },
  template: `
    @if (key(); as key) {
      <div class="push-note" [class.is-ok]="result() === 'enabled'" role="status">
        <p>
          @if (result() === 'ios') {
            <!-- Safari'nin "Paylaş" simgesi: yönergedeki düğmeyi tanımayı kolaylaştırır. -->
            <svg class="push-note-icon" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M12 3v12M8 7l4-4 4 4M6 11H5v10h14V11h-1" />
            </svg>
          }
          {{ i18n.t(key) }}
        </p>
        <button type="button" (click)="closed.emit()" [attr.aria-label]="i18n.t('push.close')" [title]="i18n.t('push.close')">✕</button>
      </div>
    }
  `,
})
export class PushNote {
  protected readonly i18n = inject(I18nService);
  readonly result = input.required<PushSetup>();
  readonly closed = output<void>();
  protected readonly key = computed(() => TEXT[this.result()] ?? null);
}