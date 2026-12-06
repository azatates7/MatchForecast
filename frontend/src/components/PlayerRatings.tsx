import { useEffect, useState } from 'react'
import type { MatchPlayerRatings, MatchSummary, PlayerRating } from '../types'
import { getMatchRatings } from '../api'
import { useI18n } from '../i18n/useI18n'
import { POSITION_LABEL, POSITION_NAME, bestRated, ratingTone, transfermarktUrl } from '../Absences'
import { isFinished } from './MatchStatus'

/*
 * Bitmiş maçta oyuncu puanları (herkese açık): iki takım yan yana, puana göre sıralı; maçın oyuncusu yıldızlı. Oyuncu
 * adı Transfermarkt'a gider. Maç bitmediyse istenmez; puan yoksa ya da istek başarısızsa bölüm gizlenir.
 * Angular karşılığı: frontend-angular/src/app/core/player-ratings.ts
 */
export default function PlayerRatings({ match }: { match: MatchSummary }) {
  const { t } = useI18n()
  const [ratings, setRatings] = useState<MatchPlayerRatings | null>(null)
  const finished = isFinished(match)

  useEffect(() => {
    setRatings(null)
    if (!finished) return
    let cancelled = false
    getMatchRatings(match.id).then(r => { if (!cancelled) setRatings(r ?? null) }).catch(() => { /* bölüm gizli kalır */ })
    return () => { cancelled = true }
  }, [match.id, finished])

  if (!finished || !ratings) return null
  const best = bestRated(ratings)

  return (
    <section className="ratings">
      <h3 className="section-title">{t('ratings.title')}</h3>
      <div className="absences-grid">
        {([[match.homeTeam, ratings.home], [match.awayTeam, ratings.away]] as const).map(([team, players]) => (
          <div key={team} className="absences-team">
            <h4>{team}</h4>
            <ol>{players.map(p => <RatingRow key={`${p.playerId ?? p.name}`} p={p} best={p === best} />)}</ol>
          </div>
        ))}
      </div>
      <p className="absences-meta">{t('ratings.source')}</p>
    </section>
  )
}

function RatingRow({ p, best }: { p: PlayerRating; best: boolean }) {
  const { t, locale } = useI18n()
  return (
    <li className={`rating-row${best ? ' is-best' : ''}`}>
      <span className={`rating-badge is-${ratingTone(p.rating)}`}>{p.rating.toFixed(1)}</span>
      <a className="rating-name" href={transfermarktUrl('player', p.playerId, p.name, locale)} target="_blank" rel="noopener noreferrer"
        title={t('links.transfermarkt', { name: p.name })}>{p.name}</a>
      {best && <span className="rating-best" title={t('ratings.best')} aria-label={t('ratings.best')}>★</span>}
      <span className="rating-meta">
        {p.goals > 0 && <span title={t('ratings.goals')}>⚽{p.goals > 1 ? `×${p.goals}` : ''}</span>}
        {p.assists > 0 && <span title={t('ratings.assists')}>🅰{p.assists > 1 ? `×${p.assists}` : ''}</span>}
        {p.captain && <span title={t('ratings.captain')}>(C)</span>}
        {p.substitute && <span>{t('ratings.sub')}</span>}
        {p.position && <span title={t(POSITION_NAME[p.position])}>{t(POSITION_LABEL[p.position])}</span>}
        {p.minutes != null && <span>{t('ratings.minutes', { n: p.minutes })}</span>}
      </span>
    </li>
  )
}