import { useEffect, useState } from 'react'
import type { LeagueStandings, MatchSummary } from '../types'
import { getMatchStandings } from '../api'
import { useI18n } from '../i18n/useI18n'
import { standingZone } from '../Absences'

/*
 * Seçili maçın liginin puan durumu (maçın grubu): geniş ekranda ayrıntının sağında, dar ekranda altında. Maçın iki takımı
 * vurgulu; sol şerit bölgeyi gösterir. Lig usulü olmayan turnuvada (kupa) ya da veri gelmezse bölüm görünmez.
 * Angular karşılığı: frontend-angular/src/app/core/league-table.ts
 */
export default function LeagueTable({ match }: { match: MatchSummary }) {
  const { t } = useI18n()
  const [standings, setStandings] = useState<LeagueStandings | null>(null)

  useEffect(() => {
    setStandings(null)
    let cancelled = false
    getMatchStandings(match.id).then(s => { if (!cancelled) setStandings(s ?? null) }).catch(() => { /* bölüm gizli kalır */ })
    return () => { cancelled = true }
  }, [match.id])

  if (!standings) return null
  const isMatchTeam = (team: string, id: number | null) =>
    (id !== null && (id === match.homeTeamId || id === match.awayTeamId)) || team === match.homeTeam || team === match.awayTeam

  return (
    <section className="standings" aria-label={t('standings.title')}>
      <h3 className="section-title">{t('standings.title')}</h3>
      <p className="standings-sub">{standings.league}{standings.group && ` · ${standings.group}`}</p>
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
                <td className={`standings-rank${zone ? ` zone-${zone}` : ''}`} title={r.description ?? undefined}>{r.rank}</td>
                <td className="standings-team">
                  <span>{r.logo && <img src={r.logo} alt="" loading="lazy" referrerPolicy="no-referrer" />}{r.team}</span>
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
      <p className="standings-meta">{t('standings.source')}</p>
    </section>
  )
}