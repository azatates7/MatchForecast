import { useEffect, useState } from 'react'
import type { MatchEvent, MatchSummary } from '../types'
import { getMatchEvents } from '../api'
import { useI18n } from '../i18n/useI18n'
import { isFinished, isLive, timelineRows, type TimelineIcon } from './MatchStatus'

// Canlı maçta olaylar bu aralıkla yeniden sorulur (backend 60 sn önbellekler; maç başına dakikada en fazla 1 API isteği).
const EVENTS_REFRESH_MS = 60_000

/*
 * Maç olayları (Maçkolik tarzı zaman çizelgesi): gol (skor, asist), kart, oyuncu değişikliği, penaltı, VAR.
 * Yalnızca canlı veya bitmiş maçta gösterilir; canlıda dakikada bir yenilenir. Hata olursa bölüm sessizce gizlenir (tahmin ekranının geri kalanı etkilenmez).
 */
export default function MatchEvents({ match }: { match: MatchSummary }) {
  const { t } = useI18n()
  const [events, setEvents] = useState<MatchEvent[] | null>(null)
  const active = isLive(match) || isFinished(match)
  const live = isLive(match)

  useEffect(() => {
    setEvents(null)
    if (!active) return
    let cancelled = false
    const load = () => getMatchEvents(match.id).then(e => { if (!cancelled) setEvents(e) }).catch(() => { /* bölüm gizli kalır */ })
    load()
    const timer = live ? setInterval(load, EVENTS_REFRESH_MS) : undefined
    return () => { cancelled = true; clearInterval(timer) }
  }, [match.id, active, live])

  if (!active || events === null) return null
  const rows = timelineRows(match, events)

  return (
    <section className="events">
      <h3 className="section-title">{t('events.title')}</h3>
      {events.length === 0 && <p className="absences-note">{t('events.empty')}</p>}
      <ol className="events-timeline">
        {rows.map(r => r.kind === 'divider'
          ? <li key={r.key} className="event-divider"><span>{r.label}</span></li>
          : (
            <li key={r.key} className={`event-row side-${r.side}${r.goal ? ' is-goal' : ''}`}>
              <span className="event-minute">{r.minute}</span>
              <span className="event-card">
                <EventIcon icon={r.icon} />
                <span className="event-text">
                  {r.score && <span className="event-score">{r.score}</span>}
                  <span className="event-main">{r.icon === 'sub' && <span className="ev-in" aria-label={t('events.subIn')}>▲ </span>}{r.main}</span>
                  {r.sub && <span className="event-sub">{r.icon === 'sub' && <span className="ev-out" aria-label={t('events.subOut')}>▼ </span>}{r.sub}</span>}
                </span>
              </span>
            </li>
          ))}
      </ol>
    </section>
  )
}

function EventIcon({ icon }: { icon: TimelineIcon }) {
  const { t } = useI18n()
  switch (icon) {
    case 'goal': return <span className="event-icon" aria-hidden="true">⚽</span>
    case 'missedPenalty': return <span className="event-icon ev-miss" title={t('events.missedPenalty')}>✕</span>
    case 'yellow': return <span className="event-icon" title={t('events.yellow')}><span className="ev-card is-yellow" /></span>
    case 'red': return <span className="event-icon" title={t('events.red')}><span className="ev-card is-red" /></span>
    case 'secondYellow':
      return <span className="event-icon" title={t('events.secondYellow')}><span className="ev-card is-yellow" /><span className="ev-card is-red" /></span>
    case 'sub': return <span className="event-icon" aria-hidden="true">⇅</span>
    default: return <span className="event-icon"><span className="ev-var">{t('events.var')}</span></span>
  }
}