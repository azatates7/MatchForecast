import { useCallback, useEffect, useState } from 'react'
import { useI18n } from '../../i18n/useI18n'
import { ApiError, getPhone, startPhoneChange, verifyPhoneChange } from '../../api'
import { codeValue, DEFAULT_PHONE_REGION, formatCode, PHONE_COUNTRIES, phoneCountryLabel, phoneWithCountry } from '../../Home'
import type { PhoneCodeSent, PhoneStatus } from '../../types'
import { ActionStatus, useAction } from './AdminUI'

/*
 * Güvenlik sekmesi → Kurtarma telefonu: yönetici kendi numarasını ekler / değiştirir (SMS koduyla doğrulanınca kaydedilir; silme yok).
 * Ülke kodu listeden seçilir (varsayılan Türkiye) ya da numara "+" ile ülke koduyla yazılır. Numara sunucuda yalnızca hash olarak tutulur; ekranda maskeli hali görünür. Yönetici değilse (API 403) bölüm hiç gösterilmez.
 * Angular karşılığı: admin-phone-section.ts
 */
export default function PhoneSection() {
  const { t, locale } = useI18n()
  const [status, setStatus] = useState<PhoneStatus | null>(null)
  const [hidden, setHidden] = useState(false)
  const [phone, setPhone] = useState('')
  const [region, setRegion] = useState(DEFAULT_PHONE_REGION)
  const [sent, setSent] = useState<PhoneCodeSent | null>(null)
  const [code, setCode] = useState('')
  const action = useAction()

  const reload = useCallback(async () => {
    try {
      setStatus(await getPhone())
    } catch (e) {
      // Yönetici değil (ya da 2FA tamamlanmadı): bölüm görünmez. Diğer hatalarda da sekmenin geri kalanı çalışsın diye gizlenir.
      if (!(e instanceof ApiError) || e.status === 403) setHidden(true)
    }
  }, [])

  useEffect(() => { reload() }, [reload])

  const send = () => action.run(async () => {
    if (!phone.trim()) throw new Error(t('phone.numberRequired'))
    setSent(await startPhoneChange(phoneWithCountry(region, phone)))
    setCode('')
  })

  const verify = () => action.run(async () => {
    if (!codeValue(code)) throw new Error(t('security.codeRequired'))
    setStatus(await verifyPhoneChange(codeValue(code)))
    setSent(null)
    setPhone('')
    setCode('')
  }, t('phone.verified'))

  if (hidden || !status) return null

  return (
    <section className="jobs-section">
      <h3 className="section-title">{t('phone.title')}</h3>
      <p className="admin-hint">{t('phone.intro')}</p>
      <p className="jobs-meta phone-status">{status.verified && status.hint ? t('phone.current', { hint: status.hint }) : t('phone.none')}</p>

      {sent ? (
        <>
          <p>{t('phone.sent', { hint: sent.hint })}</p>
          <div className="admin-toolbar">
            <input type="text" inputMode="numeric" autoComplete="one-time-code" className="search security-code" placeholder={t('auth.code')}
              aria-label={t('auth.code')} value={code} onChange={e => setCode(formatCode(e.target.value, true))} />
            <button type="button" className="cache-btn" onClick={verify} disabled={action.busy}>{t('phone.verify')}</button>
            <button type="button" className="cache-btn" onClick={send} disabled={action.busy}>{t('phone.resend')}</button>
            <button type="button" className="cache-btn" onClick={() => { setSent(null); setCode('') }} disabled={action.busy}>{t('security.cancel')}</button>
          </div>
        </>
      ) : (
        <>
          <div className="admin-toolbar">
            <select className="search security-country" aria-label={t('phone.country')} value={region} onChange={e => setRegion(e.target.value)}>
              {PHONE_COUNTRIES.map(c => <option key={c.region} value={c.region}>{phoneCountryLabel(c.region, locale)}</option>)}
            </select>
            <input type="tel" autoComplete="tel-national" className="search security-phone" placeholder={t('phone.placeholder')}
              aria-label={t('phone.number')} value={phone} onChange={e => setPhone(e.target.value)} />
            <button type="button" className="cache-btn" onClick={send} disabled={action.busy}>{t(status.verified ? 'phone.change' : 'phone.add')}</button>
          </div>
          {status.verified && <p className="admin-hint">{t('phone.changeNote')}</p>}
        </>
      )}
      <ActionStatus state={action} />
    </section>
  )
}