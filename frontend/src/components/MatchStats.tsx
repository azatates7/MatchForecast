import { useEffect, useState } from 'react'
import type { MatchStatistics, MatchSummary } from '../types'
import { getMatchStatistics } from '../api'
import { useI18n } from '../i18n/useI18n'
import { isFinished, isLive, statisticsRows } from './MatchStatus'
import { visibleInterval } from '../Visibility'

// Canlı maçta istatistikler bu aralıkla yeniden sorulur (backend önbelleği maç olaylarıyla aynı; dakikada en fazla 1 API isteği).
const STATS_REFRESH_MS = 60_000

/*
 * Maç istatistikleri (maç olaylarının altında): iki takımı karşılaştıran çubuklar (topa sahip olma, şut, xG, korner, faul, kart); satırda baskın olan tarafın çubuğu bordodur (eşitlikte ikisi de nötr). Canlı (devre arası ve duraklama dahil) ya da bitmiş maçta herkese açık; canlıda dakikada bir yenilenir.
 * Veri gelmezse "henüz yok" notu çıkar. Panel yalnızca canlı / bitmiş maçta ekler; "maç başlayınca görünecek" notu başka bir yerden başlamamış maçla çağrılırsa diye kalır.
 * Angular karşılığı: frontend-angular/src/app/components/match-stats.ts
 */
export default function MatchStats({ match }: { match: MatchSummary }) {
  const { t } = useI18n()
  const [stats, setStats] = useState<MatchStatistics | null>(null)
  const [loaded, setLoaded] = useState(false)
  const active = isLive(match) || isFinished(match)
  const live = isLive(match)

  useEffect(() => {
    setStats(null)
    setLoaded(false)
    if (!active)
      return

    let cancelled = false
    const load = () => getMatchStatistics(match.id)
      .then(s => { if (!cancelled) setStats(s ?? null) })
      .catch(() => { /* "henüz yok" notu gösterilir */ })
      .finally(() => { if (!cancelled) setLoaded(true) })
    load()
    const stopPolling = live ? visibleInterval(load, STATS_REFRESH_MS) : undefined

    return () => { cancelled = true; stopPolling?.() }
  }, [match.id, active, live])

  const rows = stats ? statisticsRows(stats) : []
  const title = (
    <h3 className="section-title">
      {t('liveStats.title')}
    </h3>
  )
  if (!active || rows.length === 0) {
    if (active && !loaded)
      return null

    return (
      <section className="match-stats">
        {title}
        <p className="match-stats-note">{t(active ? 'liveStats.noData' : 'liveStats.notStarted')}</p>
      </section>
    )
  }

  return (
    <section className="match-stats">
      {title}
      <div className="match-stats-head">
        <span>{match.homeTeam}</span>
        <span>{match.awayTeam}</span>
      </div>
      {rows.map(r => (
        <div key={r.key} className="match-stat-row">
          <span className="match-stat-value">{r.home}</span>
          <span className={`match-stat-bar is-home${r.homePct > r.awayPct ? ' is-lead' : ''}`}><span style={{ width: `${r.homePct}%` }} /></span>
          <span className="match-stat-label">{t(r.key)}</span>
          <span className={`match-stat-bar is-away${r.awayPct > r.homePct ? ' is-lead' : ''}`}><span style={{ width: `${r.awayPct}%` }} /></span>
          <span className="match-stat-value is-away">{r.away}</span>
        </div>
      ))}
      {live && <p className="match-stats-note">{t('liveStats.live')}</p>}
    </section>
  )
}