import { useState, type FormEvent } from 'react'
import type { MeResponse } from '../types'
import { changePassword, deleteAccount } from '../api'
import { useI18n } from '../i18n/useI18n'

/*
 * "Hesabım" (#account): menüdeki kullanıcı adına basınca açılır; misafire kapalı. Kullanıcı adı, görünen ad, e-posta, hesap açılış tarihi, şifre değiştirme ve hesabı silme. Yeniden açılmış hesapta açılış tarihi yeniden kayıt anıdır (yepyeni hesap).
 * Şifre: şifresi olan hesapta mevcut şifre sorulur; yalnızca Google ile giren hesap "Şifre belirle" görür. Başarıda diğer oturumlar kapanır, bu oturum yeni token ile sürer.
 * Silme iki adımlı: "Hesabımı sil" onay kutusunu açar, "Evet, hesabımı sil" API'yi çağırır (yumuşak silme; favoriler ve tercihler silinir, aynı e-postayla kayıt yepyeni hesap açar). Başarıda onDeleted oturumu kapatır.
 * Üstte profil kartı: avatar, ad, e-posta ve giriş yöntemi etiketleri (şifresi yoksa "Google ile giriş" + "Şifre belirlenmedi").
 * Başlığın solundaki ok maç listesine döner (onBack). Şifre alanlarında Göster / Gizle bağlantısı vardır.
 * Web'de bilgi ve silme kartı solda alt alta, şifre kartı sağda durur. Mobilde şifre ve silme kartları kapalı gelir; başlık satırına basınca açılır (account-fold).
 * Angular karşılığı: frontend-angular/src/app/components/account-panel.ts
 */
export default function AccountPanel({ me, onDeleted, onBack }: { me: MeResponse; onDeleted: () => void; onBack: () => void }) {
  const { t, locale } = useI18n()
  const [hasPassword, setHasPassword] = useState(me.hasPassword !== false)
  const [pw, setPw] = useState({ current: '', next: '', repeat: '' })
  const [pwState, setPwState] = useState<{ busy: boolean; error?: string; done?: boolean }>({ busy: false })
  const [showPw, setShowPw] = useState(false)
  // Avatar: görünen adın (yoksa kullanıcı adının) ilk iki sözcüğünün baş harfleri
  const initials = (me.displayName || me.userName).split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0]).join('').toUpperCase()
  // Mobilde kapalı gelen kartlar (web'de hep açık, düğme görünmez)
  const [passwordOpen, setPasswordOpen] = useState(false)
  const [deleteOpen, setDeleteOpen] = useState(false)
  const [confirming, setConfirming] = useState(false)
  const [state, setState] = useState<{ busy: boolean; error?: string }>({ busy: false })
  const date = (value: string | null | undefined) =>
    value ? new Date(value).toLocaleDateString(locale, { day: 'numeric', month: 'long', year: 'numeric' }) : '–'

  const remove = async () => {
    setState({ busy: true })
    try {
      await deleteAccount()
      onDeleted()
    } catch (e) {
      setState({ busy: false, error: (e as Error).message })
    }
  }

  const savePassword = async (e: FormEvent) => {
    e.preventDefault()
    if (pw.next !== pw.repeat) {
      setPwState({ busy: false, error: t('auth.mismatch') })

      return
    }

    setPwState({ busy: true })
    try {
      await changePassword(hasPassword ? pw.current : null, pw.next)
      setPw({ current: '', next: '', repeat: '' })
      setHasPassword(true)
      setPwState({ busy: false, done: true })
    } catch (err) {
      setPwState({ busy: false, error: (err as Error).message })
    }
  }

  return (
    <main className="admin account">
      <div className="page-head">
        <button type="button" className="back-btn" onClick={onBack} aria-label={t('admin.back')} title={t('admin.back')}>
          <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round"><path d="M19 12H5M11 6l-6 6 6 6" /></svg>
        </button>
        <h2 className="admin-title">{t('account.title')}</h2>
      </div>
      <div className="acc-hero">
        <span className="acc-avatar" aria-hidden="true">{initials}</span>
        <div>
          <b>{me.displayName ?? me.userName}</b>
          <small>@{me.userName}{me.email ? ` · ${me.email}` : ''}</small>
        </div>
        <div className="acc-chips">
          {!hasPassword && <span className="acc-chip">{t('account.chip.google')}</span>}
          <span className={`acc-chip${hasPassword ? '' : ' warn'}`}>{t(hasPassword ? 'account.chip.passwordSet' : 'account.chip.passwordMissing')}</span>
        </div>
      </div>
      <div className="account-grid">
      <dl className="account-info">
        <dt>{t('account.userName')}</dt>
        <dd>{me.userName}</dd>
        {me.displayName && (<><dt>{t('account.displayName')}</dt><dd>{me.displayName}</dd></>)}
        {me.email && (<><dt>{t('account.email')}</dt><dd>{me.email}</dd></>)}
        <dt>{t('account.createdAt')}</dt>
        <dd>{date(me.createdAt)}</dd>
      </dl>

      <form className={`account-password account-fold${passwordOpen ? ' is-open' : ''}`} aria-labelledby="account-password-title" onSubmit={e => void savePassword(e)}>
        <div className="account-fold-head">
          <h3 id="account-password-title">{t(hasPassword ? 'account.password.title' : 'account.password.set')}</h3>
          <button type="button" className="account-fold-btn" aria-describedby="account-password-title" aria-expanded={passwordOpen} onClick={() => setPasswordOpen(v => !v)}>
            {t(passwordOpen ? 'account.fold.close' : 'account.fold.open')}
          </button>
        </div>
        {!hasPassword && <p className="admin-hint">{t('account.password.setHint')}</p>}
        {/* Parola yöneticileri hangi hesabın şifresi olduğunu bilsin (görünmez kullanıcı adı alanı). */}
        <input type="text" autoComplete="username" value={me.userName} readOnly hidden />
        {hasPassword && (
          <label className="login-field">
            <span>{t('account.password.current')}</span>
            <span className="password-wrap">
              <input type={showPw ? 'text' : 'password'} autoComplete="current-password" required maxLength={128} value={pw.current}
                onChange={e => setPw({ ...pw, current: e.target.value })} />
            </span>
          </label>
        )}
        <label className="login-field">
          <span>{t('auth.newPassword')}</span>
          <span className="password-wrap">
            <input type={showPw ? 'text' : 'password'} autoComplete="new-password" required minLength={8} maxLength={128} value={pw.next}
              onChange={e => setPw({ ...pw, next: e.target.value })} />
            <button type="button" className="link-btn password-toggle" aria-pressed={showPw} onClick={() => setShowPw(v => !v)}>
              {t(showPw ? 'auth.hide' : 'auth.show')}
            </button>
          </span>
        </label>
        <label className="login-field">
          <span>{t('auth.newPasswordRepeat')}</span>
          <span className="password-wrap">
            <input type={showPw ? 'text' : 'password'} autoComplete="new-password" required minLength={8} maxLength={128} value={pw.repeat}
              onChange={e => setPw({ ...pw, repeat: e.target.value })} />
          </span>
        </label>
        {pwState.done && <p className="auth-info" role="status">{t('account.password.done')}</p>}
        {pwState.error && <p className="note-error" role="alert">{pwState.error}</p>}
        <button type="submit" className="cache-btn" disabled={pwState.busy}>
          {t(pwState.busy ? 'account.password.busy' : 'account.password.save')}
        </button>
      </form>

      <section className={`account-danger account-fold${deleteOpen ? ' is-open' : ''}`} aria-labelledby="account-delete-title">
        <div className="account-fold-head">
          <h3 id="account-delete-title">{t('account.delete.title')}</h3>
          <button type="button" className="account-fold-btn" aria-describedby="account-delete-title" aria-expanded={deleteOpen} onClick={() => setDeleteOpen(v => !v)}>
            {t(deleteOpen ? 'account.fold.close' : 'account.fold.open')}
          </button>
        </div>
        <p className="admin-hint">{t('account.delete.text')}</p>
        {!confirming ? (
          <button type="button" className="cache-btn danger-btn" onClick={() => { setConfirming(true); setState({ busy: false }) }}>
            {t('account.delete.button')}
          </button>
        ) : (
          <div className="account-confirm" role="alertdialog" aria-labelledby="account-confirm-text">
            <p id="account-confirm-text"><b>{t('account.delete.confirm')}</b></p>
            <div className="admin-toolbar">
              <button type="button" className="cache-btn danger-btn" onClick={() => void remove()} disabled={state.busy}>
                {t(state.busy ? 'account.delete.busy' : 'account.delete.yes')}
              </button>
              <button type="button" className="cache-btn" onClick={() => setConfirming(false)} disabled={state.busy}>
                {t('account.delete.cancel')}
              </button>
            </div>
          </div>
        )}
        {state.error && <p className="note-error" role="alert">{state.error}</p>}
      </section>
      </div>
    </main>
  )
}