import { Component, DestroyRef, inject, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';

/*
 * Ağ koptuğunda sayfanın en üstünde görünen şerit; bağlantı gelince kendiliğinden kalkar. React karşılığı: OfflineBanner.tsx
 */
@Component({
  selector: 'app-offline-banner',
  host: { style: 'display: contents' },
  template: `
    @if (!online()) {
      <div class="offline-banner" role="status">{{ i18n.t('net.offline') }}</div>
    }
  `,
})
export class OfflineBanner {
  protected readonly i18n = inject(I18nService);
  protected readonly online = signal(navigator.onLine);

  constructor() {
    const update = () => this.online.set(navigator.onLine);
    window.addEventListener('online', update);
    window.addEventListener('offline', update);
    inject(DestroyRef).onDestroy(() => {
      window.removeEventListener('online', update);
      window.removeEventListener('offline', update);
    });
  }
}