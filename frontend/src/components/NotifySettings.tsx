import { useEffect, useRef, useState } from 'react'
import { getNotificationSettings, saveNotificationSettings } from '../api'
import type { NotificationSettings } from '../types'
import { useI18n } from '../i18n/useI18n'

/*
 * Üst bardaki zil: favori maç bildirim tercihleri (kadrolar açıklanınca / maç başlayınca). Tercih hesaba bağlıdır; her
 * değişiklik hemen kaydedilir (başarısızsa geri alınır). Panel dışına tıklayınca veya Esc ile kapanır. Misafirde görünmez.
 * Angular karşılığı: frontend-angular/src/app/components/notify-settings.ts
 */
type Status = 'idle' | 'saved' | 'failed'

export default function NotifySettings() {
  const { t } = useI18n()
  const [open, setOpen] = useState(false)
  const [settings, setSettings] = useState<NotificationSettings | null>(null)
  const [status, setStatus] = useState<Status>('idle')
  const root = useRef<HTMLDivElement>(null)

  // İlk açılışta okunur; sonra bellekteki değer kullanılır.
  useEffect(() => {
    if (!open || settings) return
    getNotificationSettings().then(setSettings).catch(() => setStatus('failed'))
  }, [open, settings])

  useEffect(() => {
    if (!open) return
    const onClick = (e: MouseEvent) => { if (!root.current?.contains(e.target as Node)) setOpen(false) }
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false) }
    document.addEventListener('mousedown', onClick)
    document.addEventListener('keydown', onKey)
    return () => {
      document.removeEventListener('mousedown', onClick)
      document.removeEventListener('keydown', onKey)
    }
  }, [open])

  const change = (key: keyof NotificationSettings, value: boolean) => {
    if (!settings) return
    const previous = settings
    const next = { ...settings, [key]: value }
    setSettings(next)
    saveNotificationSettings(next)
      .then(saved => { setSettings(saved); setStatus('saved') })
      .catch(() => { setSettings(previous); setStatus('failed') })
  }

  return (
    <div className="notify" ref={root}>
      <button type="button" className="cache-btn notify-btn" aria-expanded={open} aria-haspopup="dialog"
        title={t('notify.open')} aria-label={t('notify.open')} onClick={() => { setOpen(v => !v); setStatus('idle') }}>
        <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
          <path d="M6 16V11a6 6 0 1 1 12 0v5l1.5 2h-15z" /><path d="M10 20.5a2 2 0 0 0 4 0" />
        </svg>
      </button>
      {open && (
        <div className="notify-panel" role="dialog" aria-label={t('notify.title')}>
          <h2>{t('notify.title')}</h2>
          <p>{t('notify.intro')}</p>
          <label>
            <input type="checkbox" checked={settings?.lineups ?? true} disabled={!settings}
              onChange={e => change('lineups', e.target.checked)} />
            {t('notify.lineups')}
          </label>
          <label>
            <input type="checkbox" checked={settings?.kickoff ?? true} disabled={!settings}
              onChange={e => change('kickoff', e.target.checked)} />
            {t('notify.kickoff')}
          </label>
          <p className={`notify-status${status === 'failed' ? ' is-error' : ''}`} role="status">
            {status === 'saved' ? t('notify.saved') : status === 'failed' ? t('notify.failed') : ''}
          </p>
          <p>{t('notify.deviceNote')}</p>
        </div>
      )}
    </div>
  )
}