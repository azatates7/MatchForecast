import { useEffect, useRef, useState } from 'react'
import type { LeagueStandings, MatchSummary } from '../types'
import { getMatchStandings } from '../api'
import { useI18n } from '../i18n/useI18n'
import { liveScoreTone, standingZone, standingZones } from '../Absences'
import { isLive } from './MatchStatus'
import { visibleInterval } from '../Visibility'

/*
 * Seçili maçın liginin puan durumu (maçın grubu): geniş ekranda ayrıntının sağında, dar ekranda altında. Maçın iki takımı vurgulu; sol şerit bölgeyi gösterir. Lig usulü olmayan turnuvada (kupa) ya da veri gelmezse bölüm görünmez.
 * Canlı puan durumu: ligde oynanan maç varsa backend anlık skorları işler (live); oynayan takımın yanında skor rozeti, sıra değişiminde ok görünür. Tablo canlıyken ya da seçili maç oynanırken dakikada bir, seçili maçın skoru / durumu değişince hemen yeniden okunur (ilk istek canlı skorlar işlenmeden dönmüş olsa da tablo yakalar).
 * Kaynak notu (API-Football · 15 dk) yalnızca Admin'e; canlı notu herkese.
 * Angular karşılığı: frontend-angular/src/app/core/league-table.ts
 */
// Canlı puan durumunun yenilenme aralığı (backend maç listesi canlıyken 1 dk önbellekli).
const LIVE_STANDINGS_MS = 60_000

export default function LeagueTable({ match, showSource = false }: { match: MatchSummary; showSource?: boolean }) {
  const { t, leagueName } = useI18n()
  // undefined: yükleniyor (iskelet); null: puan durumu yok (kupa / veri yok), bölüm gizli
  const [standings, setStandings] = useState<LeagueStandings | null | undefined>(undefined)
  const shownId = useRef<number | null>(null)
  const scoreKey = `${match.status}|${match.homeGoals ?? ''}|${match.awayGoals ?? ''}`
  const live = standings?.live ?? false
  const playing = isLive(match)

  // Maç değişince tablo boşaltılıp yüklenir; aynı maçta skor değişince ya da canlıyken dakikada bir yerinde yenilenir.
  useEffect(() => {
    if (shownId.current !== match.id)
      setStandings(undefined)

    shownId.current = match.id
    let cancelled = false
    const load = () => getMatchStandings(match.id).then(s => { if (!cancelled) setStandings(s ?? null) })
      .catch(() => { if (!cancelled) setStandings(prev => prev ?? null) /* ilk yükleme başarısızsa bölüm gizlenir */ })
    load()
    const stopPolling = live || playing ? visibleInterval(load, LIVE_STANDINGS_MS) : undefined

    return () => { cancelled = true; stopPolling?.() }
  }, [match.id, scoreKey, live, playing])

  if (standings === undefined)
    return (
      <section className="standings skeleton" aria-busy="true" aria-label={t('standings.title')}>
        {Array.from({ length: 12 }, (_, i) => <span className="skeleton-line" key={i} style={{ width: i === 0 ? '40%' : '100%' }} />)}
      </section>
    )

  if (!standings)
    return null

  const zones = standingZones(standings.rows.map(r => r.description))
  const isMatchTeam = (team: string, id: number | null) =>
    (id !== null && (id === match.homeTeamId || id === match.awayTeamId)) || team === match.homeTeam || team === match.awayTeam

  return (
    <section className="standings" aria-label={t('standings.title')} data-section="standings">
      <h3 className="section-title">
        {t('standings.title')}
        {live && <span className="standings-live-pill"> {t('standings.live')}</span>}
      </h3>
      <p className="standings-sub">{leagueName(standings.league)}{standings.group && ` · ${standings.group}`}</p>
      <table className="standings-table">
        <thead>
          <tr>
            <th>{t('standings.rank')}</th>
            <th className="standings-team">{t('standings.team')}</th>
            <th title={t('standings.playedTitle')}>{t('standings.played')}</th>
            <th title={t('standings.winTitle')}>{t('standings.win')}</th>
            <th title={t('standings.drawTitle')}>{t('standings.draw')}</th>
            <th title={t('standings.loseTitle')}>{t('standings.lose')}</th>
            <th title={t('standings.goalsTitle')}>{t('standings.goals')}</th>
            <th title={t('standings.diffTitle')}>{t('standings.diff')}</th>
            <th title={t('standings.pointsTitle')}>{t('standings.points')}</th>
          </tr>
        </thead>
        <tbody>
          {standings.rows.map(r => {
            const zone = standingZone(r.description)

            return (
              <tr key={`${r.rank}-${r.team}`} className={isMatchTeam(r.team, r.teamId) ? 'is-match' : undefined}>
                <td className={`standings-rank${zone ? ` zone-${zone}` : ''}`} title={r.description ?? undefined}>
                  {r.rank}
                  {!!r.rankChange && (
                    <span className={`standings-move ${r.rankChange > 0 ? 'is-up' : 'is-down'}`}
                      title={t(r.rankChange > 0 ? 'standings.up' : 'standings.down', { n: Math.abs(r.rankChange) })}>
                      {r.rankChange > 0 ? '▲' : '▼'}
                    </span>
                  )}
                </td>
                <td className="standings-team">
                  <span>
                    {r.logo && <img src={r.logo} alt="" loading="lazy" referrerPolicy="no-referrer" />}{r.team}
                    {r.liveScore && (
                      <span className={`standings-score is-${liveScoreTone(r.liveScore)}`}
                        title={t('standings.liveTitle', { team: r.team, score: r.liveScore, vs: r.liveVs ?? '', min: r.liveMinute ?? '' })}>
                        {r.liveScore}
                      </span>
                    )}
                  </span>
                </td>
                <td>{r.played}</td>
                <td>{r.win}</td>
                <td>{r.draw}</td>
                <td>{r.lose}</td>
                <td>{r.goalsFor}:{r.goalsAgainst}</td>
                <td>{r.goalsDiff > 0 ? `+${r.goalsDiff}` : r.goalsDiff}</td>
                <td className="standings-points">{r.points}</td>
              </tr>
            )
          })}
        </tbody>
      </table>
      {zones.length > 0 && (
        <ul className="standings-legend" aria-label={t('standings.legend')}>
          {zones.map(z => <li key={z}><span className={`zone-dot zone-${z}`} aria-hidden="true" />{t(`standings.zone.${z}`)}</li>)}
        </ul>
      )}
      {live ? <p className="standings-meta">{t('standings.liveNote')}</p>
        : showSource && <p className="standings-meta">{t('standings.source')}</p>}
    </section>
  )
}