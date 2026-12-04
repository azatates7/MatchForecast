import { useEffect, useState } from 'react'
import type { MatchStatistics, MatchSummary } from '../types'
import { getMatchStatistics } from '../api'
import { useI18n } from '../i18n/useI18n'
import { isFinished, isLive, statisticsRows } from './MatchStatus'

// Canlı maçta istatistikler bu aralıkla yeniden sorulur (backend önbelleği maç olaylarıyla aynı; dakikada en fazla 1 API isteği).
const STATS_REFRESH_MS = 60_000

/*
 * Maç istatistikleri (kadroların altında): iki takımı karşılaştıran çubuklar (topa sahip olma, şut, xG, korner, faul,
 * kart). Şimdilik yalnızca Admin (App canStats verir; API de diğerlerine 403 döner). Canlı ya da bitmiş maçta
 * gösterilir, canlıda dakikada bir yenilenir. Hata olursa veya veri yoksa bölüm gizli kalır.
 * Angular karşılığı: frontend-angular/src/app/components/match-stats.ts
 */
export default function MatchStats({ match }: { match: MatchSummary }) {
  const { t } = useI18n()
  const [stats, setStats] = useState<MatchStatistics | null>(null)
  const active = isLive(match) || isFinished(match)
  const live = isLive(match)

  useEffect(() => {
    setStats(null)
    if (!active) return
    let cancelled = false
    const load = () => getMatchStatistics(match.id).then(s => { if (!cancelled) setStats(s ?? null) }).catch(() => { /* bölüm gizli kalır */ })
    load()
    const timer = live ? setInterval(load, STATS_REFRESH_MS) : undefined
    return () => { cancelled = true; clearInterval(timer) }
  }, [match.id, active, live])

  if (!active || stats === null) return null
  const rows = statisticsRows(stats)
  if (rows.length === 0) return null

  return (
    <section className="match-stats">
      <h3 className="section-title">
        {t('liveStats.title')} <span className="admin-only-tag">{t('liveStats.adminOnly')}</span>
      </h3>
      <div className="match-stats-head">
        <span>{match.homeTeam}</span>
        <span>{match.awayTeam}</span>
      </div>
      {rows.map(r => (
        <div key={r.key} className="match-stat-row">
          <span className="match-stat-value">{r.home}</span>
          <span className="match-stat-bar is-home"><span style={{ width: `${r.homePct}%` }} /></span>
          <span className="match-stat-label">{t(r.key)}</span>
          <span className="match-stat-bar is-away"><span style={{ width: `${r.awayPct}%` }} /></span>
          <span className="match-stat-value is-away">{r.away}</span>
        </div>
      ))}
      {live && <p className="match-stats-note">{t('liveStats.live')}</p>}
    </section>
  )
}