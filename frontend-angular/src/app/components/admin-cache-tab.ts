import { Component, inject, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { clearCache } from '../core/api';
import { idle, type ActionState } from './admin-action';

/*
 * Önbellek sekmesi (cache.clear; Admin örtük olarak sahip): uygulamanın Redis'teki tüm kayıtlarını siler. Tüm kullanıcıları etkiler ve ortak sınırı var (60 dk'da 2 kez), bu yüzden üst bar yerine burada ve onayla. Asıl kontrol API'dedir (DELETE /api/cache).
 * React karşılığı: frontend/src/components/admin/CacheTab.tsx
 */
@Component({
  selector: 'app-cache-tab',
  template: `
    <p class="admin-hint admin-note admin-intro">{{ i18n.t('cache.intro') }}</p>
    <div class="admin-toolbar">
      <button type="button" class="cache-btn danger-btn" (click)="clear()" [disabled]="action().busy">
        {{ i18n.t(action().busy ? 'cache.clearing' : 'cache.clear') }}
      </button>
    </div>
    @if (action().error) {
      <p class="note-error admin-status" role="alert">{{ action().error }}</p>
    } @else if (action().info) {
      <p class="auth-info admin-status" role="status">{{ action().info }}</p>
    }
  `,
})
export class CacheTab {
  protected readonly i18n = inject(I18nService);
  protected readonly action = signal<ActionState>(idle());

  protected async clear() {
    if (!window.confirm(this.i18n.t('cache.confirm')))
      return;

    this.action.set({ busy: true });
    try {
      const { deletedKeys } = await clearCache();
      this.action.set({ busy: false, info: this.i18n.t('cache.cleared', { n: deletedKeys }) });
    } catch (e) {
      this.action.set({ busy: false, error: (e as Error).message });
    }
  }
}