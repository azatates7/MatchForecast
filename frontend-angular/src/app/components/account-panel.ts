import { Component, inject, input, linkedSignal, output, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { changePassword, deleteAccount } from '../core/api';
import type { MeResponse } from '../core/types';

/*
 * "Hesabım" (#account): menüdeki kullanıcı adına basınca açılır; misafire kapalı. Kullanıcı adı, görünen ad, e-posta, hesap
 * açılış tarihi, şifre değiştirme ve hesabı silme. Yeniden açılmış hesapta açılış tarihi yeniden kayıt anıdır (yepyeni hesap).
 * Şifre: şifresi olan hesapta mevcut şifre sorulur; yalnızca Google ile giren hesap "Şifre belirle" görür. Başarıda diğer
 * oturumlar kapanır, bu oturum yeni token ile sürer.
 * Silme iki adımlı: "Hesabımı sil" onay kutusunu açar, "Evet, hesabımı sil" API'yi çağırır (yumuşak silme; favoriler ve
 * tercihler silinir, aynı e-postayla kayıt yepyeni hesap açar). Başarıda deleted olayı oturumu kapatır.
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
      </dl>

      <form class="account-password" aria-labelledby="account-password-title" (submit)="savePassword($event)">
        <h3 id="account-password-title">{{ i18n.t(hasPassword() ? 'account.password.title' : 'account.password.set') }}</h3>
        @if (!hasPassword()) {
          <p class="admin-hint">{{ i18n.t('account.password.setHint') }}</p>
        }
        <!-- Parola yöneticileri hangi hesabın şifresi olduğunu bilsin (görünmez kullanıcı adı alanı). -->
        <input type="text" autocomplete="username" [value]="me().userName" readonly hidden />
        @if (hasPassword()) {
          <label class="login-field">
            <span>{{ i18n.t('account.password.current') }}</span>
            <input type="password" autocomplete="current-password" required maxlength="128" [value]="current()"
              (input)="current.set($any($event.target).value)" />
          </label>
        }
        <label class="login-field">
          <span>{{ i18n.t('auth.newPassword') }}</span>
          <input type="password" autocomplete="new-password" required minlength="8" maxlength="128" [value]="next()"
            (input)="next.set($any($event.target).value)" />
        </label>
        <label class="login-field">
          <span>{{ i18n.t('auth.newPasswordRepeat') }}</span>
          <input type="password" autocomplete="new-password" required minlength="8" maxlength="128" [value]="repeat()"
            (input)="repeat.set($any($event.target).value)" />
        </label>
        @if (pwDone()) {
          <p class="auth-info" role="status">{{ i18n.t('account.password.done') }}</p>
        }
        @if (pwError(); as message) {
          <p class="note-error" role="alert">{{ message }}</p>
        }
        <button type="submit" class="cache-btn" [disabled]="pwBusy()">
          {{ i18n.t(pwBusy() ? 'account.password.busy' : 'account.password.save') }}
        </button>
      </form>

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

  protected readonly hasPassword = linkedSignal(() => this.me().hasPassword !== false);
  protected readonly current = signal('');
  protected readonly next = signal('');
  protected readonly repeat = signal('');
  protected readonly pwBusy = signal(false);
  protected readonly pwDone = signal(false);
  protected readonly pwError = signal<string | null>(null);

  protected async savePassword(event: Event) {
    event.preventDefault();
    this.pwDone.set(false);
    if (this.next() !== this.repeat()) {
      this.pwError.set(this.i18n.t('auth.mismatch'));
      return;
    }

    this.pwBusy.set(true);
    this.pwError.set(null);
    try {
      await changePassword(this.hasPassword() ? this.current() : null, this.next());
      this.current.set('');
      this.next.set('');
      this.repeat.set('');
      this.hasPassword.set(true);
      this.pwDone.set(true);
    } catch (e) {
      this.pwError.set((e as Error).message);
    } finally {
      this.pwBusy.set(false);
    }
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