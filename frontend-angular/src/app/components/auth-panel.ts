import { Component, DestroyRef, ElementRef, computed, effect, inject, input, output, signal, viewChild, type OnInit } from '@angular/core';
import {
  completeTwoFactor, deletedAccountOf, forgotPassword, generatePassword, getAuthConfig, getLoginShowcase, login, loginAsGuest, loginWithGoogle, register,
  resetPassword, startPhoneRecovery, verifyPhoneRecovery, verifyRegistration,
} from '../core/api';
import type { LoginShowcase, TwoFactorChallenge } from '../core/types';
import { renderGoogleButton } from '../core/google';
import { I18nService } from '../core/i18n/i18n.service';
import type { MessageKey } from '../core/i18n/messages';
import { BrandLogo } from './brand-logo';
import { LanguageToggle } from './language-toggle';
import { ThemeToggle } from './theme-toggle';
import { ForecastSettlement } from '../core/forecast-settlement';
import { codeValue, DEFAULT_PHONE_REGION, PHONE_COUNTRIES, phoneCountryLabel, phoneWithCountry } from '../core/home';
import { CodeInput } from './code-input';

type Mode = 'login' | 'register' | 'verifyEmail' | 'forgot' | 'reset' | 'twoFactor' | 'phoneRecovery' | 'phoneCode';

// "Kopyalandı" bilgisinin ekranda kalma süresi
const COPIED_MSG_MS = 2_000;
// Giriş ekranındaki son maç tablosunda gösterilen seçenek sayısı; fazlası için "Daha fazlası için giriş yap".
const SHOWCASE_PICKS = 4;
// İki adımlı doğrulamada kodu girme süresi (sn); sunucu bildirmezse bu kullanılır.
const TWO_FACTOR_SECONDS = 60;
interface FormState { loading: boolean; error?: string; info?: string }

// E-postadaki bağlantı ?resetToken=... ile açılır. Token okunur ve adres çubuğundan hemen silinir (tarayıcı geçmişinde, ekran paylaşımında görünmesin).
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
  verifyEmail: ['auth.submit.verifyEmail', 'auth.busy.verifyEmail'],
  phoneRecovery: ['auth.submit.phoneRecovery', 'auth.busy.phoneRecovery'],
  phoneCode: ['auth.submit.phoneCode', 'auth.busy.phoneCode'],
};

// Kalan süre "2:41" biçiminde.
const mmss = (ms: number) => {
  const total = Math.max(0, Math.ceil(ms / 1000));

  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, '0')}`;
};

// Giriş, kayıt (+ e-posta kodu), şifremi unuttum ve şifre sıfırlama ekranları. Oturum açılınca "authenticated" yayınlanır.
// SMS ile kurtarma (yönetici): e-posta + kayıtlı numara => SMS kodu => kod doğruysa sıfırlama token'ı gelir ve e-postadaki bağlantıyla aynı şifre sıfırlama ekranı açılır.
// Kayıt: form => e-postaya 6 haneli kod (3 dk) => kod ekranı (geri sayım, yeni kod, bilgileri düzenle) => hesap açılır.
// Giriş ve kayıt ekranında solda tanıtım bölümü: başlık, 30 günlük isabet ve son değerlendirilen maçın "Tahmin nasıl sonuçlandı ?" tablosu (getLoginShowcase, token istemez).
// Telefonda sıra: tanıtım başlığı, form, son maç. Veri gelmezse yalnızca başlık ve özellik listesi görünür.
// React karşılığı: frontend/src/components/AuthPanel.tsx
@Component({
  selector: 'app-auth-panel',
  imports: [CodeInput, LanguageToggle, ThemeToggle, BrandLogo, ForecastSettlement],
  templateUrl: './auth-panel.html',
})
export class AuthPanel implements OnInit {
  readonly authenticated = output<void>();
  /** true: misafirin "Ücretsiz kayıt ol" düğmesinden gelindi; kayıt formuyla açılır. */
  readonly startWithRegister = input(false);

  protected readonly i18n = inject(I18nService);

  private resetToken = takeResetToken();

  protected readonly mode = signal<Mode>(this.resetToken ? 'reset' : 'login');
  protected readonly userName = signal('');
  protected readonly email = signal('');
  protected readonly displayName = signal('');
  protected readonly password = signal('');
  protected readonly passwordRepeat = signal('');
  protected readonly state = signal<FormState>({ loading: false });
  protected readonly googleClientId = signal<string | null>(null);
  protected readonly guestLoginEnabled = signal(false);
  // Misafirin göreceği lig: Türkiye'den Süper Lig, dışarıdan Premier League (backend GuestAccess).
  // İki adımlı doğrulama: şifre/Google adımından gelen kısa ömürlü token ve kullanıcının girdiği kod.
  private readonly twoFactorToken = signal('');
  protected readonly code = signal('');
  // Kayıt doğrulaması: kodun gittiği adres ve son geçerlilik anı (ms). Geri sayım saniyede bir güncellenir.
  protected readonly pendingEmail = signal('');
  // SMS ile kurtarma: girilen numara (yeni kod için) ve kodun gittiği numaranın maskeli hali.
  protected readonly phone = signal('');
  protected readonly phoneRegion = signal(DEFAULT_PHONE_REGION);
  protected readonly phoneCountries = PHONE_COUNTRIES;
  protected readonly phoneCountryLabel = (region: string) => phoneCountryLabel(region, this.i18n.locale());
  protected readonly phoneHint = signal('');
  private readonly codeExpiresAt = signal(0);
  private readonly clock = signal(Date.now());
  protected readonly codeExpired = computed(() => this.clock() >= this.codeExpiresAt());
  protected readonly codeMode = computed(() => this.mode() === 'verifyEmail' || this.mode() === 'phoneCode');
  protected readonly countdown = computed(() => mmss(this.codeExpiresAt() - this.clock()));

  // Kayıt ekranındaki şifre oluşturucu: oluşturulan şifre alana yazılır ve görünür yapılır ki kullanıcı kaydedebilsin.
  protected readonly showPassword = signal(false);
  protected readonly generating = signal(false);
  protected readonly copied = signal(false);

  // Tanıtım verisi alınamazsa (ağ, sunucu) bölüm yalnızca sabit metinlerle kalır.
  protected readonly showcase = signal<LoginShowcase | null>(null);
  protected readonly withShowcase = computed(() => this.mode() === 'login' || this.mode() === 'register');
  protected readonly last = computed(() => this.showcase()?.lastMatch ?? null);
  protected readonly lastMatch = computed(() => {
    const last = this.last();

    return last ? { id: last.fixtureId, homeTeam: last.homeTeam, awayTeam: last.awayTeam, status: 'FT' } : null;
  });

  protected readonly submitLabel = computed(() => this.i18n.t(SUBMIT_LABELS[this.mode()][this.state().loading ? 1 : 0]));

  private readonly googleButton = viewChild<ElementRef<HTMLDivElement>>('googleButton');
  private readonly userNameInput = viewChild<ElementRef<HTMLInputElement>>('userNameInput');
  protected readonly showcasePicks = SHOWCASE_PICKS;

  constructor() {
    const timer = setInterval(() => { if (this.codeMode() || this.mode() === 'twoFactor') this.clock.set(Date.now()); }, 1000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));

    // İki adımlı doğrulamada süre dolduysa giriş ekranına dönülür; gönderilmiş kodun cevabı beklenir.
    effect(() => {
      if (this.mode() !== 'twoFactor' || this.state().loading || !this.codeExpired())
        return;

      this.twoFactorToken.set('');
      this.code.set('');
      this.switchTo('login', this.i18n.t('auth.twoFactorTimeout'));
    });

    // Buton alanı ekrana geldiğinde (giriş ekranına her dönüşte) ve dil değişince Google butonu yeniden çizilir.
    effect(() => {
      const element = this.googleButton()?.nativeElement;
      const clientId = this.googleClientId();
      this.i18n.lang();
      if (!element || !clientId)
        return;

      renderGoogleButton(element, clientId, idToken => void this.run(async () => this.askCode(await loginWithGoogle(idToken)), true))
        .catch((e: Error) => this.state.set({ loading: false, error: e.message }));
    });
  }

  // Google Client ID ayarlı değilse veya misafir kullanıcısı yoksa ilgili buton hiç gösterilmez.
  ngOnInit() {
    if (this.startWithRegister() && !this.resetToken)
      this.mode.set('register');

    getLoginShowcase().then(s => this.showcase.set(s)).catch(() => undefined);
    getAuthConfig()
      .then(c => {
        this.googleClientId.set(c.googleClientId);
        this.guestLoginEnabled.set(c.guestLoginEnabled);
      })
      .catch(() => undefined);
  }

  protected guestLogin() {
    void this.run(loginAsGuest, true);
  }

  // Şifre/Google doğru ama 2FA açıksa kod ekranına geçilir (false: oturum henüz açılmadı).
  private askCode(challenge: TwoFactorChallenge | null): void | false {
    if (!challenge)
      return;

    this.twoFactorToken.set(challenge.twoFactorToken);
    this.codeExpiresAt.set(Date.now() + (challenge.expiresInSeconds ?? TWO_FACTOR_SECONDS) * 1000);
    this.clock.set(Date.now());
    this.code.set('');
    this.password.set('');
    this.mode.set('twoFactor');

    return false;
  }

  // Kaydın 1. adımı (ve "Yeni kod gönder"): kod e-postaya gider, kod ekranına geçilir. Şifre, yeni kod istenebilsin diye oturum açılana kadar bellekte kalır.
  private async sendCode(info?: string) {
    // Kullanıcı adındaki boşluk istek gönderilmeden açık mesajla yakalanır; diğer kurallar backend'de (RegisterRequest).
    if (/\s/.test(this.userName().trim()))
      throw new Error(this.i18n.t('auth.userNameSpace'));

    const pending = await register(this.userName().trim(), this.email().trim(), this.password(), this.displayName().trim());
    this.pendingEmail.set(pending.email);
    this.codeExpiresAt.set(Date.parse(pending.expiresAt));
    this.clock.set(Date.now());
    this.code.set('');
    this.mode.set('verifyEmail');
    this.state.set({ loading: false, info });
  }

  // SMS ile kurtarmanın 1. adımı (ve "Yeni kod gönder"): bilgiler eşleşmese de aynı yanıt gelir, kod ekranına geçilir.
  private async sendPhoneCode(info?: string) {
    const sent = await startPhoneRecovery(this.email().trim(), phoneWithCountry(this.phoneRegion(), this.phone()));
    this.phoneHint.set(sent.hint);
    this.codeExpiresAt.set(Date.parse(sent.expiresAt));
    this.clock.set(Date.now());
    this.code.set('');
    this.mode.set('phoneCode');
    this.state.set({ loading: false, info: info ?? this.i18n.t('auth.phoneCodeSent') });
  }

  protected resendPhoneCode() {
    void this.run(() => this.sendPhoneCode(this.i18n.t('auth.codeResent')));
  }

  protected resendCode() {
    void this.run(() => this.sendCode(this.i18n.t('auth.codeResent')));
  }

  protected editSignUp() {
    this.mode.set('register');
    this.state.set({ loading: false });
  }


  // "Daha fazlası için giriş yap": giriş formuna geçer ve kullanıcı adı alanına odaklanır (telefonda form görünür olur).
  protected showMore() {
    if (this.mode() !== 'login')
      this.switchTo('login');

    setTimeout(() => {
      const input = this.userNameInput()?.nativeElement;
      input?.focus();
      input?.scrollIntoView({ block: 'center' });
    });
  }

  protected rate(s: LoginShowcase): string {
    return this.i18n.pct(Math.round(s.pickHitRate ?? 0));
  }

  protected kickoffDate(iso: string): string {
    return new Date(iso).toLocaleDateString(this.i18n.locale(), { day: 'numeric', month: 'short' });
  }

  protected picksText(s: LoginShowcase): string {
    return this.i18n.t('login.hitRatePicks', { n: s.picks.toLocaleString(this.i18n.locale()) });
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
        void this.run(() => completeTwoFactor(this.twoFactorToken(), codeValue(this.code())), true);
        break;
      case 'register':
        void this.run(() => this.sendCode());
        break;
      case 'verifyEmail':
        void this.run(() => verifyRegistration(this.pendingEmail(), codeValue(this.code())), true);
        break;
      case 'forgot':
        void this.run(async () => {
          await forgotPassword(this.email().trim());
          this.switchTo('login', this.i18n.t('auth.resetSent'));
        });
        break;
      case 'phoneRecovery':
        void this.run(() => this.sendPhoneCode());
        break;
      case 'phoneCode':
        void this.run(async () => {
          this.resetToken = await verifyPhoneRecovery(this.email().trim(), codeValue(this.code()));
          this.switchTo('reset', this.i18n.t('auth.phoneVerified'));
        });
        break;
      case 'reset':
        if (this.password() !== this.passwordRepeat()) {
          this.state.set({ loading: false, error: this.i18n.t('auth.mismatch') });

          return;
        }

        void this.run(async () => {
          await resetPassword(this.resetToken ?? '', this.password());
          this.resetToken = null;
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
      // Silinmiş hesaba doğru bilgilerle giriş (şifre ya da Google): giriş yapılmaz, kayıt formu ad / e-postayla açılır; aynı e-postayla kayıt hesabı geri açar.
      const deleted = deletedAccountOf(e);
      if (deleted) {
        this.userName.set(deleted.userName);
        this.email.set(deleted.email);
        this.switchTo('register', (e as Error).message);

        return;
      }

      this.state.set({ loading: false, error: (e as Error).message });
    }
  }
}