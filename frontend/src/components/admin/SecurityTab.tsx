import { useCallback, useEffect, useState } from 'react'
import { useI18n } from '../../i18n/useI18n'
import { disableTwoFactor, enableTwoFactor, getTwoFactor, regenerateRecoveryCodes, setupTwoFactor } from '../../api'
import type { TwoFactorSetup, TwoFactorStatus } from '../../types'
import { ActionStatus, useAction } from './AdminUI'
import PhoneSection from './PhoneSection'

/*
 * Güvenlik sekmesi: oturum açmış kullanıcının kendi iki adımlı doğrulaması (TOTP). Yetki istemez; yönetim panelini açabilen herkese görünür (AdminView: permission null).
 * Akış: Kurulumu başlat → QR'ı okut → kodu gir → kurtarma kodları bir kez gösterilir. Kapatmak ve kurtarma kodlarını yenilemek geçerli bir kod ister. Angular karşılığı: admin-security-tab.ts
 * Zorunlu 2FA kutusunda (App, me.twoFactorRequired) da kullanılır: onDone, kurtarma kodları "Kaydettim" ile kapatılınca çağrılır.
 * Altında yöneticinin kurtarma telefonu (PhoneSection; yönetici değilse görünmez, zorunlu 2FA kutusunda da gösterilmez).
 */
export default function SecurityTab({ onDone }: { onDone?: () => void } = {}) {
  const { t } = useI18n()
  const [status, setStatus] = useState<TwoFactorStatus | null>(null)
  const [state, setState] = useState<{ loading: boolean; error?: string }>({ loading: true })
  const [setup, setSetup] = useState<TwoFactorSetup | null>(null)
  const [recoveryCodes, setRecoveryCodes] = useState<string[] | null>(null)
  const [code, setCode] = useState('')
  const [copied, setCopied] = useState(false)
  const action = useAction()

  const reload = useCallback(async () => {
    try {
      setStatus(await getTwoFactor())
      setState({ loading: false })
    } catch (e) {
      setState({ loading: false, error: (e as Error).message })
    }
  }, [])

  useEffect(() => { reload() }, [reload])

  const requireCode = () => {
    if (!code.trim()) throw new Error(t('security.codeRequired'))
    return code.trim()
  }

  const start = () => action.run(async () => {
    setSetup(await setupTwoFactor())
    setCode('')
  })

  const enable = () => action.run(async () => {
    const result = await enableTwoFactor(requireCode())
    setSetup(null)
    setCode('')
    setRecoveryCodes(result.recoveryCodes)
    await reload()
  }, t('security.enabled'))

  const regenerate = () => action.run(async () => {
    const result = await regenerateRecoveryCodes(requireCode())
    setCode('')
    setRecoveryCodes(result.recoveryCodes)
    await reload()
  })

  const disable = () => {
    if (!window.confirm(t('security.confirmDisable'))) return
    action.run(async () => {
      await disableTwoFactor(requireCode())
      setCode('')
      setRecoveryCodes(null)
      await reload()
    }, t('security.disabled'))
  }

  const copyCodes = async () => {
    try {
      await navigator.clipboard.writeText((recoveryCodes ?? []).join('\n'))
      setCopied(true)
      setTimeout(() => setCopied(false), 2000)
    } catch { /* HTTPS dışında pano yok; kodlar ekranda görünüyor */ }
  }

  const codeInput = (
    <input type="text" className="search security-code" autoComplete="one-time-code" placeholder={t('auth.code')}
      aria-label={t('auth.code')} value={code} onChange={e => setCode(e.target.value)} />
  )

  return (
    <>
      <p className="admin-hint admin-note admin-intro">{t('security.intro')}</p>
      {state.loading ? <p className="admin-placeholder pulse">{t('admin.loading')}</p>
        : state.error ? <p className="note-error" role="alert">{state.error}</p>
        : status && (
          <section className="jobs-section">
            <h3 className="section-title">{t('security.title')}</h3>
            <p className="jobs-meta">{status.enabled ? t('security.on', { n: status.recoveryCodesLeft }) : t('security.off')}</p>

            {recoveryCodes ? (
              <div className="security-codes">
                <h4>{t('security.codesTitle')}</h4>
                <p className="admin-hint">{t('security.codesNote')}</p>
                <ul>{recoveryCodes.map(c => <li key={c}><code>{c}</code></li>)}</ul>
                <div className="admin-toolbar">
                  <button type="button" className="cache-btn" onClick={copyCodes}>{t(copied ? 'security.copied' : 'security.copy')}</button>
                  <button type="button" className="cache-btn" onClick={() => { setRecoveryCodes(null); onDone?.() }}>{t('security.done')}</button>
                </div>
              </div>
            ) : status.enabled ? (
              <div className="admin-toolbar">
                {codeInput}
                <button type="button" className="cache-btn" onClick={regenerate} disabled={action.busy}>{t('security.regenerate')}</button>
                <button type="button" className="cache-btn danger-btn" onClick={disable} disabled={action.busy}>{t('security.disable')}</button>
              </div>
            ) : setup ? (
              <div className="security-setup">
                <p>{t('security.scan')}</p>
                <img src={setup.qrCodePng} alt="QR" width={200} height={200} className="security-qr" />
                <p className="admin-hint">{t('security.manual')} <code className="security-secret">{setup.secret}</code></p>
                <p>{t('security.enterCode')}</p>
                <div className="admin-toolbar">
                  {codeInput}
                  <button type="button" className="cache-btn" onClick={enable} disabled={action.busy}>{t('security.enable')}</button>
                  <button type="button" className="cache-btn" onClick={() => { setSetup(null); setCode('') }} disabled={action.busy}>{t('security.cancel')}</button>
                </div>
              </div>
            ) : (
              <div className="admin-toolbar">
                <button type="button" className="cache-btn" onClick={start} disabled={action.busy}>{t('security.start')}</button>
              </div>
            )}
            {status.enabled && !recoveryCodes && <p className="admin-hint">{t('security.codeHint')}</p>}
            <ActionStatus state={action} />
          </section>
        )}
      {!onDone && <PhoneSection />}
    </>
  )
}