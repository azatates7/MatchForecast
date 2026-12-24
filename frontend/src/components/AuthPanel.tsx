import { useEffect, useRef, useState, type FormEvent } from 'react'
import {
  completeTwoFactor, deletedAccountOf, forgotPassword, generatePassword, getAuthConfig, getLoginShowcase, login, loginAsGuest, loginWithGoogle, register,
  resetPassword, startPhoneRecovery, verifyPhoneRecovery, verifyRegistration
} from '../api'
import type { LoginShowcase, TwoFactorChallenge } from '../types'
import { codeValue, DEFAULT_PHONE_REGION, PHONE_COUNTRIES, phoneCountryLabel, phoneWithCountry } from '../Home'
import CodeInput from './CodeInput'
import { renderGoogleButton } from './Google'
import BrandLogo from './BrandLogo'
import LanguageToggle from './LanguageToggle'
import ThemeToggle from './ThemeToggle'
import ForecastSettlement from './ForecastSettlement'
import { useI18n } from '../i18n/useI18n'
import type { MessageKey } from '../i18n/messages'

type Mode = 'login' | 'register' | 'verifyEmail' | 'forgot' | 'reset' | 'twoFactor' | 'phoneRecovery' | 'phoneCode'

// "Kopyalandı" bilgisinin ekranda kalma süresi
const COPIED_MSG_MS = 2_000
// Giriş ekranındaki son maç tablosunda gösterilen seçenek sayısı; fazlası için "Daha fazlası için giriş yap".
const SHOWCASE_PICKS = 4
// İki adımlı doğrulamada kodu girme süresi (sn); sunucu bildirmezse bu kullanılır.
const TWO_FACTOR_SECONDS = 60
interface FormState { loading: boolean; error?: string; info?: string }

// E-postadaki bağlantı ?resetToken=... ile açılır. Okuma saf tutulur (StrictMode useState başlatıcısını iki kez çağırır); token adres çubuğundan bir effect'te silinir (tarayıcı geçmişinde, ekran paylaşımında görünmesin).
const readResetToken = (): string | null => new URL(window.location.href).searchParams.get('resetToken')

const SUBMIT_LABELS: Record<Mode, [idle: MessageKey, busy: MessageKey]> = {
  login: ['auth.submit.login', 'auth.busy.login'],
  register: ['auth.submit.register', 'auth.busy.register'],
  forgot: ['auth.submit.forgot', 'auth.busy.forgot'],
  reset: ['auth.submit.reset', 'auth.busy.reset'],
  twoFactor: ['auth.submit.twoFactor', 'auth.busy.twoFactor'],
  verifyEmail: ['auth.submit.verifyEmail', 'auth.busy.verifyEmail'],
  phoneRecovery: ['auth.submit.phoneRecovery', 'auth.busy.phoneRecovery'],
  phoneCode: ['auth.submit.phoneCode', 'auth.busy.phoneCode'],
}

// Kalan süre "2:41" biçiminde.
const mmss = (ms: number) => {
  const total = Math.max(0, Math.ceil(ms / 1000))

  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, '0')}`
}

// Giriş, kayıt (+ e-posta kodu), şifremi unuttum ve şifre sıfırlama ekranları. Oturum açılınca onAuthenticated çağrılır.
// SMS ile kurtarma (yönetici): e-posta + kayıtlı numara => SMS kodu => kod doğruysa sıfırlama token'ı gelir ve e-postadaki bağlantıyla aynı şifre sıfırlama ekranı açılır.
// Kayıt: form => e-postaya 6 haneli kod (3 dk) => kod ekranı (geri sayım, yeni kod, bilgileri düzenle) => hesap açılır.
// startWithRegister: misafirin "Ücretsiz kayıt ol" düğmesinden gelindiyse kayıt formuyla açılır.
// Giriş ve kayıt ekranında solda tanıtım bölümü: başlık, 30 günlük isabet ve son değerlendirilen maçın "Tahmin nasıl sonuçlandı ?" tablosu (getLoginShowcase, token istemez).
// Telefonda sıra: tanıtım başlığı, form, son maç. Veri gelmezse yalnızca başlık ve özellik listesi görünür.
export default function AuthPanel({ onAuthenticated, startWithRegister = false }: { onAuthenticated: () => void; startWithRegister?: boolean }) {
  const { t, lang, pct, locale, leagueName } = useI18n()
  const [resetToken, setResetToken] = useState(readResetToken)
  const [mode, setMode] = useState<Mode>(resetToken ? 'reset' : startWithRegister ? 'register' : 'login')
  const [userName, setUserName] = useState('')
  const [email, setEmail] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [password, setPassword] = useState('')
  const [passwordRepeat, setPasswordRepeat] = useState('')
  const [state, setState] = useState<FormState>({ loading: false })
  const [googleClientId, setGoogleClientId] = useState<string | null>(null)
  const [guestLoginEnabled, setGuestLoginEnabled] = useState(false)
  // Misafirin göreceği lig: Türkiye'den Süper Lig, dışarıdan Premier League (backend GuestAccess).
  // Kayıt ekranındaki şifre oluşturucu: oluşturulan şifre alana yazılır ve görünür yapılır ki kullanıcı kaydedebilsin.
  const [showPassword, setShowPassword] = useState(false)
  const [generating, setGenerating] = useState(false)
  const [copied, setCopied] = useState(false)
  const googleButton = useRef<HTMLDivElement>(null)
  const userNameInput = useRef<HTMLInputElement>(null)
  // "Daha fazlası için giriş yap": giriş formuna geçer ve kullanıcı adı alanına odaklanır (telefonda form görünür olur).
  const [focusUserName, setFocusUserName] = useState(false)
  // İki adımlı doğrulama: şifre/Google adımından gelen kısa ömürlü token ve kullanıcının girdiği kod.
  const [twoFactorToken, setTwoFactorToken] = useState('')
  const [code, setCode] = useState('')
  // Kayıt doğrulaması: kodun gittiği adres ve son geçerlilik anı (ms). Geri sayım saniyede bir güncellenir.
  const [pendingEmail, setPendingEmail] = useState('')
  // SMS ile kurtarma: girilen numara (yeni kod için) ve kodun gittiği numaranın maskeli hali.
  const [phone, setPhone] = useState('')
  const [phoneRegion, setPhoneRegion] = useState(DEFAULT_PHONE_REGION)
  const [phoneHint, setPhoneHint] = useState('')
  const [codeExpiresAt, setCodeExpiresAt] = useState(0)
  const [clock, setClock] = useState(() => Date.now())
  const [showcase, setShowcase] = useState<LoginShowcase | null>(null)

  useEffect(() => {
    if (mode !== 'verifyEmail' && mode !== 'phoneCode' && mode !== 'twoFactor')
      return

    const id = setInterval(() => setClock(Date.now()), 1000)

    return () => clearInterval(id)
  }, [mode])

  useEffect(() => {
    const url = new URL(window.location.href)
    if (!url.searchParams.has('resetToken'))
      return

    url.searchParams.delete('resetToken')
    history.replaceState(null, '', url)
  }, [])

  useEffect(() => {
    if (!focusUserName)
      return

    setFocusUserName(false)
    userNameInput.current?.focus()
    userNameInput.current?.scrollIntoView({ block: 'center' })
  }, [focusUserName])

  // Tanıtım verisi alınamazsa (ağ, sunucu) bölüm yalnızca sabit metinlerle kalır.
  useEffect(() => {
    getLoginShowcase().then(setShowcase).catch(() => undefined)
  }, [])

  // Google Client ID ayarlı değilse veya misafir kullanıcısı yoksa ilgili buton hiç gösterilmez.
  useEffect(() => {
    getAuthConfig()
      .then(c => {
        setGoogleClientId(c.googleClientId)
        setGuestLoginEnabled(c.guestLoginEnabled)
      })
      .catch(() => undefined)
  }, [])

  // İşlemi çalıştırır, hata mesajını gösterir. authenticates=true ise başarıda oturumun açıldığını bildirir; işlem false dönerse (ör. 2FA kodu istendi) oturum henüz açılmamıştır.
  const run = async (action: () => Promise<void | false>, authenticates = false) => {
    setState({ loading: true })
    try {
      const result = await action()
      if (authenticates && result !== false) {
        setPassword('')
        onAuthenticated()
      } else {
        setState(s => ({ ...s, loading: false }))
      }
    } catch (e) {
      // Silinmiş hesaba doğru bilgilerle giriş (şifre ya da Google): giriş yapılmaz, kayıt formu ad / e-postayla açılır; aynı e-postayla kayıt hesabı geri açar.
      const deleted = deletedAccountOf(e)
      if (deleted) {
        setUserName(deleted.userName)
        setEmail(deleted.email)
        switchTo('register', (e as Error).message)

        return
      }

      setState({ loading: false, error: (e as Error).message })
    }
  }

  // Buton alanı ekrana geldiğinde (giriş ekranına her dönüşte) ve dil değişince Google butonu yeniden çizilir.
  // Callback ref'te tutulur ki effect her render'da tekrar çalışmasın.
  const runRef = useRef(run)
  useEffect(() => { runRef.current = run })
  useEffect(() => {
    const element = googleButton.current
    if (mode !== 'login' || !element || !googleClientId)
      return

    renderGoogleButton(element, googleClientId, idToken => void runRef.current(async () => askCode(await loginWithGoogle(idToken)), true))
      .catch((e: Error) => setState({ loading: false, error: e.message }))
  }, [mode, googleClientId, lang])

  // Şifre/Google doğru ama 2FA açıksa kod ekranına geçilir (false: oturum henüz açılmadı).
  const askCode = (challenge: TwoFactorChallenge | null): void | false => {
    if (!challenge)
      return

    setTwoFactorToken(challenge.twoFactorToken)
    setCodeExpiresAt(Date.now() + (challenge.expiresInSeconds ?? TWO_FACTOR_SECONDS) * 1000)
    setClock(Date.now())
    setCode('')
    setPassword('')
    setMode('twoFactor')

    return false
  }

  // Kaydın 1. adımı (ve "Yeni kod gönder"): kod e-postaya gider, kod ekranına geçilir. Şifre, yeni kod istenebilsin diye oturum açılana kadar bellekte kalır.
  const sendCode = async (info?: string) => {
    // Kullanıcı adındaki boşluk istek gönderilmeden açık mesajla yakalanır; diğer kurallar backend'de (RegisterRequest).
    if (/\s/.test(userName.trim()))
      throw new Error(t('auth.userNameSpace'))

    const pending = await register(userName.trim(), email.trim(), password, displayName.trim())
    setPendingEmail(pending.email)
    setCodeExpiresAt(Date.parse(pending.expiresAt))
    setClock(Date.now())
    setCode('')
    setMode('verifyEmail')
    setState({ loading: false, info })
  }

  // SMS ile kurtarmanın 1. adımı (ve "Yeni kod gönder"): bilgiler eşleşmese de aynı yanıt gelir, kod ekranına geçilir.
  const sendPhoneCode = async (info?: string) => {
    const sent = await startPhoneRecovery(email.trim(), phoneWithCountry(phoneRegion, phone))
    setPhoneHint(sent.hint)
    setCodeExpiresAt(Date.parse(sent.expiresAt))
    setClock(Date.now())
    setCode('')
    setMode('phoneCode')
    setState({ loading: false, info: info ?? t('auth.phoneCodeSent') })
  }

  const switchTo = (next: Mode, info?: string) => {
    setMode(next)
    setPassword('')
    setPasswordRepeat('')
    setShowPassword(false)
    setState({ loading: false, info })
  }

  // Süre dolduysa giriş ekranına dönülür; gönderilmiş kodun cevabı beklenir.
  const twoFactorTimedOut = mode === 'twoFactor' && !state.loading && clock >= codeExpiresAt
  useEffect(() => {
    if (!twoFactorTimedOut)
      return

    setTwoFactorToken('')
    setCode('')
    switchTo('login', t('auth.twoFactorTimeout'))
  }, [twoFactorTimedOut, t])

  const handleGeneratePassword = async () => {
    setGenerating(true)
    try {
      const { password: generated } = await generatePassword()
      setPassword(generated)
      setShowPassword(true)
      setState({ loading: false, info: t('auth.generated') })
    } catch (e) {
      setState({ loading: false, error: (e as Error).message })
    } finally {
      setGenerating(false)
    }
  }

  // Clipboard API yalnızca HTTPS/localhost'ta çalışır; başarısız olursa şifre zaten alanda görünür durumda.
  const handleCopyPassword = async () => {
    try {
      await navigator.clipboard.writeText(password)
      setCopied(true)
      setTimeout(() => setCopied(false), COPIED_MSG_MS)
    } catch {
      setState({ loading: false, error: t('auth.copyFailed') })
    }
  }

  const submit = (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault() // Form submit sayfayı yeniden yüklemesin.

    switch (mode) {
      case 'login':
        void run(async () => askCode(await login(userName.trim(), password)), true)
        break
      case 'twoFactor':
        void run(() => completeTwoFactor(twoFactorToken, codeValue(code)), true)
        break
      case 'register':
        void run(() => sendCode())
        break
      case 'verifyEmail':
        void run(() => verifyRegistration(pendingEmail, codeValue(code)), true)
        break
      case 'forgot':
        void run(async () => {
          await forgotPassword(email.trim())
          switchTo('login', t('auth.resetSent'))
        })
        break
      case 'phoneRecovery':
        void run(() => sendPhoneCode())
        break
      case 'phoneCode':
        void run(async () => {
          setResetToken(await verifyPhoneRecovery(email.trim(), codeValue(code)))
          switchTo('reset', t('auth.phoneVerified'))
        })
        break
      case 'reset':
        if (password !== passwordRepeat) {
          setState({ loading: false, error: t('auth.mismatch') })

          return
        }

        void run(async () => {
          await resetPassword(resetToken ?? '', password)
          setResetToken(null)
          switchTo('login', t('auth.resetDone'))
        })
        break
    }
  }

  const withShowcase = mode === 'login' || mode === 'register'
  const last = showcase?.lastMatch ?? null
  const codeMode = mode === 'verifyEmail' || mode === 'phoneCode'
  const passwordField = mode !== 'forgot' && mode !== 'twoFactor' && !codeMode && mode !== 'phoneRecovery' && (
    <label className="login-field">
      <span>{t(mode === 'reset' ? 'auth.newPassword' : 'auth.password')}</span>
      <span className="password-wrap">
        <input
          type={showPassword ? 'text' : 'password'}
          required
          autoComplete={mode === 'login' ? 'current-password' : 'new-password'}
          minLength={mode === 'login' ? undefined : 8}
          value={password}
          onChange={e => setPassword(e.target.value)}
        />
        {mode === 'login' && (
          <button type="button" className="link-btn password-toggle" aria-pressed={showPassword} onClick={() => setShowPassword(v => !v)}>
            {t(showPassword ? 'auth.hide' : 'auth.show')}
          </button>
        )}
      </span>
    </label>
  )

  return (
    <main className={`login${withShowcase ? ' has-showcase' : ''}`}>
      {withShowcase && (
        <section className="login-hero">
          <h1 className="brand brand-link"><BrandLogo /><span>{t('brand')}</span></h1>
          <p className="login-headline">{t('login.headline')}</p>
          <p className="login-subtitle">{t('login.subtitle')}</p>
        </section>
      )}

      {/* Sağ sütun (telefonda tanıtım başlığının altı): form ve altında 30 günlük isabet kartı. */}
      <div className="login-side">
        <form className="login-card" onSubmit={submit}>
          <div className="login-head">
            {withShowcase
              ? <h2 className="login-welcome">{t(mode === 'login' ? 'login.welcome' : 'auth.register')}</h2>
              : <h1 className="brand brand-link"><BrandLogo /><span>{t('brand')}</span></h1>}
            <div className="login-prefs">
              <LanguageToggle />
              <ThemeToggle />
            </div>
          </div>

          {mode === 'register' && <p className="auth-intro">{t('auth.intro.register')}</p>}
          {mode === 'forgot' && <p className="auth-intro">{t('auth.intro.forgot')}</p>}
          {mode === 'reset' && <p className="auth-intro">{t('auth.intro.reset')}</p>}
          {mode === 'twoFactor' && <p className="auth-intro">{t('auth.intro.twoFactor')}</p>}
          {mode === 'verifyEmail' && <p className="auth-intro">{t('auth.intro.verifyEmail', { email: pendingEmail })}</p>}
          {mode === 'phoneRecovery' && <p className="auth-intro">{t('auth.intro.phoneRecovery')}</p>}
          {mode === 'phoneCode' && <p className="auth-intro">{t('auth.intro.phoneCode', { hint: phoneHint })}</p>}

          {/* Google girişi en üstte: tek dokunuşla giriş çoğu kullanıcının yolu. */}
          {mode === 'login' && googleClientId && (
            <>
              <div ref={googleButton} className="google-button" />
              <div className="auth-divider">{t('login.orUserName')}</div>
            </>
          )}

          {codeMode && (
            <>
              <label className="login-field">
                <span>{t('auth.code')}</span>
                <CodeInput login digitsOnly value={code} onChange={setCode} />
              </label>
              <p className={`auth-countdown${clock >= codeExpiresAt ? ' is-expired' : ''}`} role="timer" aria-live="off">
                {clock >= codeExpiresAt ? t('auth.codeExpired') : t('auth.codeExpiresIn', { time: mmss(codeExpiresAt - clock) })}
              </p>
            </>
          )}

          {mode === 'twoFactor' && (
            <>
              <label className="login-field">
                <span>{t('auth.code')}</span>
                <CodeInput login value={code} onChange={setCode} />
              </label>
              <p className="auth-countdown" role="timer" aria-live="off">{t('auth.twoFactorTimeLeft', { time: mmss(codeExpiresAt - clock) })}</p>
            </>
          )}

          {(mode === 'login' || mode === 'register') && (
            <label className="login-field">
              <span>{t('auth.userName')}</span>
              <input ref={userNameInput} type="text" autoComplete="username" required value={userName} onChange={e => setUserName(e.target.value)} />
            </label>
          )}

          {(mode === 'register' || mode === 'forgot' || mode === 'phoneRecovery') && (
            <label className="login-field">
              <span>{t('auth.email')}</span>
              <input type="email" autoComplete="email" required value={email} onChange={e => setEmail(e.target.value)} />
            </label>
          )}

          {mode === 'phoneRecovery' && (
            <>
              <label className="login-field">
                <span>{t('phone.country')}</span>
                <select value={phoneRegion} onChange={e => setPhoneRegion(e.target.value)}>
                  {PHONE_COUNTRIES.map(c => <option key={c.region} value={c.region}>{phoneCountryLabel(c.region, locale)}</option>)}
                </select>
              </label>
              <label className="login-field">
                <span>{t('auth.phone')}</span>
                <input type="tel" autoComplete="tel-national" required placeholder={t('phone.placeholder')} value={phone} onChange={e => setPhone(e.target.value)} />
              </label>
            </>
          )}

          {mode === 'register' && (
            <label className="login-field">
              <span>{t('auth.displayName')}</span>
              <input type="text" autoComplete="name" value={displayName} onChange={e => setDisplayName(e.target.value)} />
            </label>
          )}

          {passwordField}

          {mode === 'register' && (
            <div className="password-tools">
              <button type="button" className="link-btn" onClick={handleGeneratePassword} disabled={generating}>
                {t(generating ? 'auth.generating' : 'auth.generate')}
              </button>
              {password && (
                <button type="button" className="link-btn" onClick={() => setShowPassword(v => !v)}>
                  {t(showPassword ? 'auth.hide' : 'auth.show')}
                </button>
              )}
              {showPassword && password && (
                <button type="button" className="link-btn" onClick={handleCopyPassword}>{t(copied ? 'auth.copied' : 'auth.copy')}</button>
              )}
            </div>
          )}

          {mode === 'reset' && (
            <label className="login-field">
              <span>{t('auth.newPasswordRepeat')}</span>
              <input
                type="password"
                autoComplete="new-password"
                required
                minLength={8}
                value={passwordRepeat}
                onChange={e => setPasswordRepeat(e.target.value)}
              />
            </label>
          )}

          {state.info && <p className="auth-info" role="status">{state.info}</p>}
          {state.error && <p className="note-error" role="alert">{state.error}</p>}

          <button type="submit" className="cache-btn login-btn is-primary" disabled={state.loading || (codeMode && clock >= codeExpiresAt)}>
            {t(SUBMIT_LABELS[mode][state.loading ? 1 : 0])}
          </button>

          {mode === 'login' ? (
            <>
              <div className="auth-links">
                <button type="button" className="link-btn" onClick={() => switchTo('forgot')}>{t('auth.forgot')}</button>
                <button type="button" className="link-btn" onClick={() => switchTo('register')}>{t('auth.register')}</button>
              </div>
              {/* Misafir girişi ikincil: kesikli çerçeveli düğme. */}
              {guestLoginEnabled && (
                <div className="guest-entry">
                  <button type="button" className="cache-btn login-btn is-guest" onClick={() => void run(loginAsGuest, true)} disabled={state.loading}>
                    {t('auth.guest')}
                  </button>
                </div>
              )}
            </>
          ) : mode === 'verifyEmail' ? (
            <div className="auth-links">
              <button type="button" className="link-btn" onClick={() => void run(() => sendCode(t('auth.codeResent')))} disabled={state.loading}>
                {t('auth.resendCode')}
              </button>
              <button type="button" className="link-btn" onClick={() => { setMode('register'); setState({ loading: false }) }}>{t('auth.editSignUp')}</button>
            </div>
          ) : mode === 'phoneCode' ? (
            <div className="auth-links">
              <button type="button" className="link-btn" onClick={() => void run(() => sendPhoneCode(t('auth.codeResent')))} disabled={state.loading}>
                {t('auth.resendCode')}
              </button>
              <button type="button" className="link-btn" onClick={() => switchTo('login')}>{t('auth.back')}</button>
            </div>
          ) : (
            <div className="auth-links">
              {mode === 'forgot' && <button type="button" className="link-btn" onClick={() => switchTo('phoneRecovery')}>{t('auth.phoneRecovery')}</button>}
              <button type="button" className="link-btn" onClick={() => switchTo('login')}>{t('auth.back')}</button>
            </div>
          )}
        </form>
        {withShowcase && showcase?.pickHitRate != null && (
          <div className="login-rate">
            <strong>{pct(Math.round(showcase.pickHitRate))}</strong>
            <span>
              {t('login.hitRate', { days: showcase.days })}
              <br />
              {t('login.hitRatePicks', { n: showcase.picks.toLocaleString(locale) })}
            </span>
          </div>
        )}
      </div>

      {withShowcase && (
        <section className="login-proof">
          {last && (
            <>
              <p className="login-proof-meta">
                {t('login.lastMatch')} · {leagueName(last.league)} · {new Date(last.kickoff).toLocaleDateString(locale, { day: 'numeric', month: 'short' })}
              </p>
              <ForecastSettlement
                match={{ id: last.fixtureId, homeTeam: last.homeTeam, awayTeam: last.awayTeam, status: 'FT' }}
                preloaded={last.settlement}
                limit={SHOWCASE_PICKS}
                onMore={() => { if (mode !== 'login') switchTo('login'); setFocusUserName(true) }}
              />
            </>
          )}
          <ul className="login-features">
            <li>{t('login.feature.absences')}</li>
            <li>{t('login.feature.stats')}</li>
            <li>{t('login.feature.market')}</li>
            <li>{t('login.feature.scorers')}</li>
            <li>{t('login.feature.ai')}</li>
            <li>{t('login.feature.analysis')}</li>
          </ul>
        </section>
      )}
    </main>
  )
}