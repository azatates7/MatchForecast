import { Component, ElementRef, computed, effect, inject, output, signal, viewChild } from '@angular/core';
import { completeTwoFactor, forgotPassword, generatePassword, getAuthConfig, login, loginAsGuest, loginWithGoogle, register, resetPassword } from '../core/api';
import type { TwoFactorChallenge } from '../core/types';
import { renderGoogleButton } from '../core/google';
import { I18nService } from '../core/i18n/i18n.service';
import type { MessageKey } from '../core/i18n/messages';
import { BrandLogo } from './brand-logo';
import { LanguageToggle } from './language-toggle';

type Mode = 'login' | 'register' | 'forgot' | 'reset' | 'twoFactor';

// "Kopyalandı" bilgisinin ekranda kalma süresi
const COPIED_MSG_MS = 2_000;
interface FormState { loading: boolean; error?: string; info?: string }

// E-postadaki bağlantı ?resetToken=... ile açılır. Token okunur ve adres çubuğundan hemen silinir
// (tarayıcı geçmişinde, ekran paylaşımında görünmesin).
const takeResetToken = (): string | null => {
  const url = new URL(window.location.href);
  const token = url.searchParams.get('resetToken');
  if (token) {
    url.searchParams.delete('resetToken');
    history.replaceState(null, '', url);
  }   
  return token;
};

const SUBMIT_LABELS: Record<Mode, [idle: MessageKey, busy: MessageKey]> = {
  login: ['auth.submit.login', 'auth.busy.login'],
  register: ['auth.submit.register', 'auth.busy.register'],
  forgot: ['auth.submit.forgot', 'auth.busy.forgot'],
  reset: ['auth.submit.reset', 'auth.busy.reset'],
  twoFactor: ['auth.submit.twoFactor', 'auth.busy.twoFactor'],
};

// Giriş, kayıt, şifremi unuttum ve şifre sıfırlama ekranları. Oturum açılınca "authenticated" yayınlanır.
@Component({
  selector: 'app-auth-panel',
  imports: [LanguageToggle, BrandLogo],
  templateUrl: './auth-panel.html',
})
export class AuthPanel {
  readonly authenticated = output<void>();

  protected readonly i18n = inject(I18nService);

  private readonly resetToken = takeResetToken();

  protected readonly mode = signal<Mode>(this.resetToken ? 'reset' : 'login');
  protected readonly userName = signal('');
  protected readonly email = signal('');
  protected readonly displayName = signal('');
  protected readonly password = signal('');
  protected readonly passwordRepeat = signal('');
  protected readonly state = signal<FormState>({ loading: false });
  protected readonly googleClientId = signal<string | null>(null);
  protected readonly guestLoginEnabled = signal(false);
  // İki adımlı doğrulama: şifre/Google adımından gelen kısa ömürlü token ve kullanıcının girdiği kod.
  private readonly twoFactorToken = signal('');
  protected readonly code = signal('');

  // Kayıt ekranındaki şifre oluşturucu: oluşturulan şifre alana yazılır ve görünür yapılır ki kullanıcı kaydedebilsin.
  protected readonly showPassword = signal(false);
  protected readonly generating = signal(false);
  protected readonly copied = signal(false);

  protected readonly submitLabel = computed(() => this.i18n.t(SUBMIT_LABELS[this.mode()][this.state().loading ? 1 : 0]));

  private readonly googleButton = viewChild<ElementRef<HTMLDivElement>>('googleButton');

  constructor() {
    // Google Client ID ayarlı değilse veya misafir kullanıcısı yoksa ilgili buton hiç gösterilmez.
    getAuthConfig()
      .then(c => {
        this.googleClientId.set(c.googleClientId);
        this.guestLoginEnabled.set(c.guestLoginEnabled);
      })
      .catch(() => undefined);

    // Buton alanı ekrana geldiğinde (giriş ekranına her dönüşte) ve dil değişince Google butonu yeniden çizilir.
    effect(() => {
      const element = this.googleButton()?.nativeElement;
      const clientId = this.googleClientId();
      this.i18n.lang();
      if (!element || !clientId) return;
      renderGoogleButton(element, clientId, idToken => void this.run(async () => this.askCode(await loginWithGoogle(idToken)), true))
        .catch((e: Error) => this.state.set({ loading: false, error: e.message }));
    });
  }

  protected guestLogin() {
    void this.run(loginAsGuest, true);
  }

  // Şifre/Google doğru ama 2FA açıksa kod ekranına geçilir (false: oturum henüz açılmadı).
  private askCode(challenge: TwoFactorChallenge | null): void | false {
    if (!challenge) return;
    this.twoFactorToken.set(challenge.twoFactorToken);
    this.code.set('');
    this.password.set('');
    this.mode.set('twoFactor');
    return false;
  }

  protected switchTo(mode: Mode, info?: string) {
    this.mode.set(mode);
    this.password.set('');
    this.passwordRepeat.set('');
    this.showPassword.set(false);
    this.state.set({ loading: false, info });
  }

  protected submit(event: Event) {
    event.preventDefault(); // Form submit sayfayı yeniden yüklemesin.

    switch (this.mode()) {
      case 'login':
        void this.run(async () => this.askCode(await login(this.userName().trim(), this.password())), true);
        break;
      case 'twoFactor':
        void this.run(() => completeTwoFactor(this.twoFactorToken(), this.code().trim()), true);
        break;
      case 'register':
        void this.run(() => register(this.userName().trim(), this.email().trim(), this.password(), this.displayName().trim()), true);
        break;
      case 'forgot':
        void this.run(async () => {
          await forgotPassword(this.email().trim());
          this.switchTo('login', this.i18n.t('auth.resetSent'));
        });
        break;
      case 'reset':
        if (this.password() !== this.passwordRepeat()) {
          this.state.set({ loading: false, error: this.i18n.t('auth.mismatch') });
          return;
        }
        void this.run(async () => {
          await resetPassword(this.resetToken ?? '', this.password());
          this.switchTo('login', this.i18n.t('auth.resetDone'));
        });
        break;
    }
  }

  protected async handleGeneratePassword() {
    this.generating.set(true);
    try {
      const { password } = await generatePassword();
      this.password.set(password);
      this.showPassword.set(true);
      this.state.set({ loading: false, info: this.i18n.t('auth.generated') });
    } catch (e) {
      this.state.set({ loading: false, error: (e as Error).message });
    } finally {
      this.generating.set(false);
    }
  }

  // Clipboard API yalnızca HTTPS/localhost'ta çalışır; başarısız olursa şifre zaten alanda görünür durumda.
  protected async handleCopyPassword() {
    try {
      await navigator.clipboard.writeText(this.password());
      this.copied.set(true);
      setTimeout(() => this.copied.set(false), COPIED_MSG_MS);
    } catch {
      this.state.set({ loading: false, error: this.i18n.t('auth.copyFailed') });
    }
  }

  // İşlemi çalıştırır, hata mesajını gösterir. authenticates=true ise başarıda uygulamaya oturumun açıldığını bildirir.
  // authenticates=true ise başarıda oturumun açıldığı bildirilir; işlem false dönerse (2FA kodu istendi) henüz açılmamıştır.
  private async run(action: () => Promise<void | false>, authenticates = false) {
    this.state.set({ loading: true });
    try {
      const result = await action();
      if (authenticates && result !== false) {
        this.password.set('');
        this.authenticated.emit();
      } else {
        this.state.update(s => ({ ...s, loading: false }));
      }
    } catch (e) {
      this.state.set({ loading: false, error: (e as Error).message });
    }
  }
}