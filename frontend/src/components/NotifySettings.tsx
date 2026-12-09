import { useEffect, useRef, useState } from 'react'
import { getNotificationSettings, getPendingFavorites, saveNotificationSettings } from '../api'
import type { NotificationSettings, NotifyStatus, PendingFavorite } from '../types'
import { kickoffDay } from '../Absences'
import { useI18n } from '../i18n/useI18n'

/*
 * Üst bardaki zil: favori maç bildirim tercihleri ve bildirimi bekleyen favoriler.
 * - Rozet: en az bir bildirimi bekleyen maç sayısı (yoksa gizli). Girişte ve favoriler değişince yeniden okunur.
 * - Tercihler (kadrolar açıklanınca / maç başlayınca): hesaba bağlı; her değişiklik hemen kaydedilir, başarısızsa geri alınır.
 * - Bekleyen liste: saat, takımlar, kadro / başlama durumu (gönderildi / bekliyor / kapalı). Satır maçı açar, × favoriden çıkarır.
 *   Panel her açılışta listeyi yeniden okur. Dışına tıklayınca veya Esc ile kapanır. Misafirde görünmez.
 * Angular karşılığı: frontend-angular/src/app/components/notify-settings.ts
 */
type Status = 'idle' | 'saved' | 'failed'

interface Props {
  favoriteIds: ReadonlySet<number>
  onOpenMatch: (id: number) => void
  onRemoveFavorite: (id: number) => void
}

export default function NotifySettings({ favoriteIds, onOpenMatch, onRemoveFavorite }: Props) {
  const { t, locale } = useI18n()
  const [open, setOpen] = useState(false)
  const [settings, setSettings] = useState<NotificationSettings | null>(null)
  const [pending, setPending] = useState<PendingFavorite[] | null>(null)
  const [status, setStatus] = useState<Status>('idle')
  const root = useRef<HTMLDivElement>(null)

  // Rozet ve liste: girişte, favoriler değişince ve panel her açıldığında.
  useEffect(() => {
    let cancelled = false
    getPendingFavorites().then(list => { if (!cancelled) setPending(list) }).catch(() => undefined)
    return () => { cancelled = true }
  }, [favoriteIds, open])

  // Tercihler ilk açılışta okunur; sonra bellekteki değer kullanılır.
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
      .then(saved => {
        setSettings(saved)
        setStatus('saved')
        return getPendingFavorites().then(setPending) // kapatılan tür listede "kapalı" görünsün
      })
      .catch(() => { setSettings(previous); setStatus('failed') })
  }

  const time = (iso: string) => {
    const clock = new Date(iso).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })
    const day = kickoffDay(iso, Date.now(), locale)
    return 'key' in day && day.key === 'fixture.today' ? clock : `${'key' in day ? t(day.key) : day.text} ${clock}`
  }

  const tag = (label: string, s: NotifyStatus) => (
    <span className={`notify-tag is-${s}`} title={`${label}: ${t(`notify.status.${s}`)}`}>{label}</span>
  )

  const count = pending?.length ?? 0

  return (
    <div className="notify" ref={root}>
      <button type="button" className="cache-btn notify-btn" aria-expanded={open} aria-haspopup="dialog"
        title={count > 0 ? `${t('notify.open')} · ${t('notify.badge', { n: count })}` : t('notify.open')}
        aria-label={count > 0 ? `${t('notify.open')} · ${t('notify.badge', { n: count })}` : t('notify.open')}
        onClick={() => { setOpen(v => !v); setStatus('idle') }}>
        <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
          <path d="M6 16V11a6 6 0 1 1 12 0v5l1.5 2h-15z" /><path d="M10 20.5a2 2 0 0 0 4 0" />
        </svg>
        {count > 0 && <span className="notify-badge" aria-hidden="true">{count}</span>}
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

          <section className="notify-pending">
            <div className="notify-pending-head">
              <h3>{t('notify.pendingTitle')}</h3>
              {count > 0 && <span>{t('notify.pendingCount', { n: count })}</span>}
            </div>
            {pending && count === 0 && <p className="notify-empty">{t('notify.empty')}</p>}
            {count > 0 && (
              <ul className="notify-list">
                {pending!.map(f => (
                  <li key={f.fixtureId} className="notify-item">
                    <span className="notify-time">{time(f.kickoff)}</span>
                    <button type="button" className="notify-match" title={t('notify.openMatch')}
                      onClick={() => { setOpen(false); onOpenMatch(f.fixtureId) }}>
                      <span className="notify-teams">{f.homeTeam} – {f.awayTeam}</span>
                      <span className="notify-tags">
                        {tag(t('notify.lineupsShort'), f.lineupsStatus)}
                        {tag(t('notify.kickoffShort'), f.kickoffStatus)}
                      </span>
                    </button>
                    <button type="button" className="notify-remove" title={t('notify.remove')} aria-label={t('notify.remove')}
                      onClick={() => { setPending(list => list?.filter(x => x.fixtureId !== f.fixtureId) ?? null); onRemoveFavorite(f.fixtureId) }}>✕</button>
                  </li>
                ))}
              </ul>
            )}
          </section>
          <p>{t('notify.deviceNote')}</p>
        </div>
      )}
    </div>
  )
}