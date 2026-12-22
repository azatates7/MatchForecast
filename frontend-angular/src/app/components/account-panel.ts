import { Component, computed, inject, input, linkedSignal, output, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { changePassword, deleteAccount } from '../core/api';
import type { MeResponse } from '../core/types';

/*
 * "Hesabım" (#account): menüdeki kullanıcı adına basınca açılır; misafire kapalı. Kullanıcı adı, görünen ad, e-posta, hesap açılış tarihi, şifre değiştirme ve hesabı silme. Yeniden açılmış hesapta açılış tarihi yeniden kayıt anıdır (yepyeni hesap).
 * Şifre: şifresi olan hesapta mevcut şifre sorulur; yalnızca Google ile giren hesap "Şifre belirle" görür. Başarıda diğer oturumlar kapanır, bu oturum yeni token ile sürer.
 * Silme iki adımlı: "Hesabımı sil" onay kutusunu açar, "Evet, hesabımı sil" API'yi çağırır (yumuşak silme; favoriler ve tercihler silinir, aynı e-postayla kayıt yepyeni hesap açar). Başarıda deleted olayı oturumu kapatır.
 * Üstte profil kartı: avatar, ad, e-posta ve giriş yöntemi etiketleri (şifresi yoksa "Google ile giriş" + "Şifre belirlenmedi").
 * Başlığın solundaki ok maç listesine döner (back olayı). Şifre alanlarında Göster / Gizle bağlantısı vardır.
 * Web'de bilgi ve silme kartı solda alt alta, şifre kartı sağda durur. Mobilde şifre ve silme kartları kapalı gelir; başlık satırına basınca açılır (account-fold).
 * React karşılığı: frontend/src/components/AccountPanel.tsx
 */
@Component({
  selector: 'app-account-panel',
  host: { style: 'display: contents' },
  template: `
    <main class="admin account">
      <div class="page-head">
        <button type="button" class="back-btn" (click)="back.emit()" [attr.aria-label]="i18n.t('admin.back')" [attr.title]="i18n.t('admin.back')">
          <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M19 12H5M11 6l-6 6 6 6" /></svg>
        </button>
        <h2 class="admin-title">{{ i18n.t('account.title') }}</h2>
      </div>
      <div class="acc-hero">
        <span class="acc-avatar" aria-hidden="true">{{ initials() }}</span>
        <div>
          <b>{{ me().displayName ?? me().userName }}</b>
          <small>@{{ me().userName }}@if (me().email) { · {{ me().email }}}</small>
        </div>
        <div class="acc-chips">
          @if (!hasPassword()) {
            <span class="acc-chip">{{ i18n.t('account.chip.google') }}</span>
          }
          <span class="acc-chip" [class.warn]="!hasPassword()">{{ i18n.t(hasPassword() ? 'account.chip.passwordSet' : 'account.chip.passwordMissing') }}</span>
        </div>
      </div>
      <div class="account-grid">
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

      <form class="account-password account-fold" [class.is-open]="passwordOpen()" aria-labelledby="account-password-title" (submit)="savePassword($event)">
        <div class="account-fold-head">
          <h3 id="account-password-title">{{ i18n.t(hasPassword() ? 'account.password.title' : 'account.password.set') }}</h3>
          <button type="button" class="account-fold-btn" aria-describedby="account-password-title" [attr.aria-expanded]="passwordOpen()" (click)="passwordOpen.set(!passwordOpen())">
            {{ i18n.t(passwordOpen() ? 'account.fold.close' : 'account.fold.open') }}
          </button>
        </div>
        @if (!hasPassword()) {
          <p class="admin-hint">{{ i18n.t('account.password.setHint') }}</p>
        }
        <!-- Parola yöneticileri hangi hesabın şifresi olduğunu bilsin (görünmez kullanıcı adı alanı). -->
        <input type="text" autocomplete="username" [value]="me().userName" readonly hidden />
        @if (hasPassword()) {
          <label class="login-field">
            <span>{{ i18n.t('account.password.current') }}</span>
            <span class="password-wrap">
              <input [type]="showPw() ? 'text' : 'password'" autocomplete="current-password" required maxlength="128" [value]="current()"
                (input)="current.set($any($event.target).value)" />
            </span>
          </label>
        }
        <label class="login-field">
          <span>{{ i18n.t('auth.newPassword') }}</span>
          <span class="password-wrap">
            <input [type]="showPw() ? 'text' : 'password'" autocomplete="new-password" required minlength="8" maxlength="128" [value]="next()"
              (input)="next.set($any($event.target).value)" />
            <button type="button" class="link-btn password-toggle" [attr.aria-pressed]="showPw()" (click)="showPw.set(!showPw())">
              {{ i18n.t(showPw() ? 'auth.hide' : 'auth.show') }}
            </button>
          </span>
        </label>
        <label class="login-field">
          <span>{{ i18n.t('auth.newPasswordRepeat') }}</span>
          <span class="password-wrap">
            <input [type]="showPw() ? 'text' : 'password'" autocomplete="new-password" required minlength="8" maxlength="128" [value]="repeat()"
              (input)="repeat.set($any($event.target).value)" />
          </span>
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

      <section class="account-danger account-fold" [class.is-open]="deleteOpen()" aria-labelledby="account-delete-title">
        <div class="account-fold-head">
          <h3 id="account-delete-title">{{ i18n.t('account.delete.title') }}</h3>
          <button type="button" class="account-fold-btn" aria-describedby="account-delete-title" [attr.aria-expanded]="deleteOpen()" (click)="deleteOpen.set(!deleteOpen())">
            {{ i18n.t(deleteOpen() ? 'account.fold.close' : 'account.fold.open') }}
          </button>
        </div>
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
      </div>
    </main>
  `,
})
export class AccountPanel {
  protected readonly i18n = inject(I18nService);
  readonly me = input.required<MeResponse>();
  readonly deleted = output<void>();
  /** Başlıktaki ok: maç listesine dön */
  readonly back = output<void>();
  protected readonly showPw = signal(false);
  // Avatar: görünen adın (yoksa kullanıcı adının) ilk iki sözcüğünün baş harfleri
  protected readonly initials = computed(() => (this.me().displayName || this.me().userName).split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0]).join('').toUpperCase());
  // Mobilde kapalı gelen kartlar (web'de hep açık, düğme görünmez)
  protected readonly passwordOpen = signal(false);
  protected readonly deleteOpen = signal(false);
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