import { Component, inject, input, output, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { deleteAccount } from '../core/api';
import { showFirstSignUp } from '../core/admin-view';
import type { MeResponse } from '../core/types';

/*
 * "Hesabım" (#account): menüdeki kullanıcı adına basınca açılır; misafire kapalı. Kullanıcı adı, görünen ad, e-posta, hesap
 * açılış tarihi (yeniden açılmış hesapta ilk kayıt tarihi de) ve hesabı silme.
 * Silme iki adımlı: "Hesabımı sil" onay kutusunu açar, "Evet, hesabımı sil" API'yi çağırır (yumuşak silme; aynı e-postayla
 * kayıt hesabı geri açar). Başarıda deleted olayı oturumu kapatır.
 * React karşılığı: frontend/src/components/AccountPanel.tsx
 */
@Component({
  selector: 'app-account-panel',
  host: { style: 'display: contents' },
  template: `
    <main class="admin account">
      <h2 class="admin-title">{{ i18n.t('account.title') }}</h2>
      <dl class="account-info">
        <dt>{{ i18n.t('account.userName') }}</dt>
        <dd>{{ me().userName }}</dd>
        @if (me().displayName) {
          <dt>{{ i18n.t('account.displayName') }}</dt>
          <dd>{{ me().displayName }}</dd>
        }
        @if (me().email) {
          <dt>{{ i18n.t('account.email') }}</dt>
          <dd>{{ me().email }}</dd>
        }
        <dt>{{ i18n.t('account.createdAt') }}</dt>
        <dd>{{ date(me().createdAt) }}</dd>
        @if (firstSignUp()) {
          <dt>{{ i18n.t('account.firstCreatedAt') }}</dt>
          <dd>{{ date(me().firstCreatedAt) }}</dd>
        }
      </dl>

      <section class="account-danger" aria-labelledby="account-delete-title">
        <h3 id="account-delete-title">{{ i18n.t('account.delete.title') }}</h3>
        <p class="admin-hint">{{ i18n.t('account.delete.text') }}</p>
        @if (!confirming()) {
          <button type="button" class="cache-btn danger-btn" (click)="confirming.set(true); error.set(null)">
            {{ i18n.t('account.delete.button') }}
          </button>
        } @else {
          <div class="account-confirm" role="alertdialog" aria-labelledby="account-confirm-text">
            <p id="account-confirm-text"><b>{{ i18n.t('account.delete.confirm') }}</b></p>
            <div class="admin-toolbar">
              <button type="button" class="cache-btn danger-btn" (click)="remove()" [disabled]="busy()">
                {{ i18n.t(busy() ? 'account.delete.busy' : 'account.delete.yes') }}
              </button>
              <button type="button" class="cache-btn" (click)="confirming.set(false)" [disabled]="busy()">
                {{ i18n.t('account.delete.cancel') }}
              </button>
            </div>
          </div>
        }
        @if (error(); as message) {
          <p class="note-error" role="alert">{{ message }}</p>
        }
      </section>
    </main>
  `,
})
export class AccountPanel {
  protected readonly i18n = inject(I18nService);
  readonly me = input.required<MeResponse>();
  readonly deleted = output<void>();
  protected readonly confirming = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected firstSignUp(): boolean {
    return showFirstSignUp(this.me());
  }

  protected date(value: string | null | undefined): string {
    return value ? new Date(value).toLocaleDateString(this.i18n.locale(), { day: 'numeric', month: 'long', year: 'numeric' }) : '–';
  }

  protected async remove() {
    this.busy.set(true);
    this.error.set(null);
    try {
      await deleteAccount();
      this.deleted.emit();
    } catch (e) {
      this.busy.set(false);
      this.error.set((e as Error).message);
    }
  }
}