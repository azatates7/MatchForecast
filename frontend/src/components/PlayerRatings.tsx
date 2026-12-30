import { useEffect, useState } from 'react'
import type { MatchPlayerRatings, MatchSummary, PlayerRating } from '../types'
import { getMatchRatings } from '../api'
import { useI18n } from '../i18n/useI18n'
import { POSITION_LABEL, POSITION_NAME, bestRated, isBlankImage, playerInitials, ratingText, ratingTone, ratingsTeams, shortName, transfermarktUrl } from '../Absences'
import { isFinished, isLive } from './MatchStatus'

/*
 * Canlı ve bitmiş maçta oyuncu puanları (herkese açık, Maçkolik kadro görünümü gibi): takım başına saha (ilk 11 dizilişe göre, kaleci üstte; puan rozeti adın altında) ve altında oyuna girenler (giriş sırasıyla). Diziliş yoksa ilk 11 de liste (kaleciden hücuma). Maçın oyuncusu ★. Oyuncu adı / fotoğrafı Transfermarkt'a gider. Maç başlamadıysa istenmez; puan yoksa ya da istek başarısızsa bölüm gizlenir. Canlıda maçın her 5 dakikasında yenilenir (API önbelleği 3 dk) ve not gösterilir. Angular karşılığı: frontend-angular/src/app/core/player-ratings.ts
 */
export default function PlayerRatings({ match }: { match: MatchSummary }) {
  const { t } = useI18n()
  const [ratings, setRatings] = useState<MatchPlayerRatings | null>(null)
  const finished = isFinished(match)
  const live = isLive(match)
  // Canlıda maçın her 5 dakikası yeni bir istek (liste her yenilendiğinde değil); bitince son kez.
  const tick = live ? Math.floor((match.elapsed ?? 0) / 5) : -1

  useEffect(() => {
    if (!finished && !live) {
      setRatings(null)

      return
    }

    let cancelled = false
    getMatchRatings(match.id).then(r => { if (!cancelled) setRatings(r ?? null) }).catch(() => { /* önceki puanlar kalır */ })

    return () => { cancelled = true }
  }, [match.id, finished, live, tick])

  useEffect(() => setRatings(null), [match.id])

  if ((!finished && !live) || !ratings)
    return null

  const best = bestRated(ratings)

  return (
    <section className="ratings lineups">
      <h3 className="section-title">{t('ratings.title')}</h3>
      {live && <p className="admin-hint">{t('ratings.live')}</p>}
      <div className="absences-grid">
        {ratingsTeams(match, ratings).map(team => (
          <div key={team.team} className="absences-team">
            <div className="lineup-head">
              <h4>{team.team}</h4>
              {team.formation && <span className="lineup-formation">{team.formation}</span>}
            </div>
            {team.pitch ? (
              <div className="pitch rating-pitch">
                {team.pitch.map((row, i) => (
                  <div key={i} className="pitch-row">
                    {row.map(p => <PitchPlayer key={p.playerId ?? p.name} p={p} best={p === best} />)}
                  </div>
                ))}
              </div>
            ) : (
              <ol className="rating-list">{team.starters.map(p => <RatingRow key={p.playerId ?? p.name} p={p} best={p === best} />)}</ol>
            )}
            {team.subs.length > 0 && (
              <>
                <h5>{t('ratings.subs')}</h5>
                <ol className="rating-list">{team.subs.map(p => <RatingRow key={p.playerId ?? p.name} p={p} best={p === best} />)}</ol>
              </>
            )}
          </div>
        ))}
      </div>
      <p className="absences-meta">{t('ratings.source')}</p>
    </section>
  )
}

function Badge({ p, best }: { p: PlayerRating; best: boolean }) {
  const { t } = useI18n()

  return (
    <span className={`rating-badge is-${ratingTone(p.rating)}`} title={best ? t('ratings.best') : undefined}>
      {best && '★ '}{ratingText(p.rating)}
    </span>
  )
}

// Sahadaki oyuncu: fotoğraf (gol ve kaptan işaretiyle), forma numarası + kısa ad, altında puan.
function PitchPlayer({ p, best }: { p: PlayerRating; best: boolean }) {
  const { t, locale } = useI18n()
  const label = t('links.transfermarkt', { name: p.name })

  return (
    <div className="pitch-player" title={p.position ? `${p.name} · ${t(POSITION_NAME[p.position])}` : p.name}>
      <a className="tm-link rating-photo" href={transfermarktUrl('player', p.playerId, p.name, locale)} target="_blank" rel="noopener noreferrer"
        title={label} aria-label={label}>
        <span className="absence-photo" aria-hidden="true">
          {playerInitials(p.name)}
          {p.photo && <img src={p.photo} alt="" loading="lazy" referrerPolicy="no-referrer" onError={e => { e.currentTarget.hidden = true }} onLoad={e => { e.currentTarget.hidden = isBlankImage(e.currentTarget) }} />}
        </span>
        {best && <span className="rating-motm" title={t('ratings.best')} aria-label={t('ratings.best')}>★</span>}
        {p.goals > 0 && <span className="rating-goal" title={t('ratings.goals')}>⚽{p.goals > 1 ? p.goals : ''}</span>}
        {p.captain && <span className="rating-captain" title={t('ratings.captain')}>{t('ratings.captainShort')}</span>}
        {p.subbedOff != null && (
          <span className="rating-off" title={t('ratings.subbedOff', { min: p.subbedOff })}>▼{p.subbedOff}′</span>
        )}
        {p.sentOff && <span className="rating-red" title={t('ratings.sentOff')} aria-label={t('ratings.sentOff')} />}
      </a>
      <span className="pitch-label">
        {p.number !== null && <span className="pitch-number">{p.number}</span>}
        <span>{shortName(p.name)}</span>
      </span>
      <Badge p={p} best={best} />
    </div>
  )
}

// Liste satırı (oyuna girenler; dizilişsiz ilk 11): puan, tam ad, gol / asist / kaptan, mevki, süre.
function RatingRow({ p, best }: { p: PlayerRating; best: boolean }) {
  const { t, locale } = useI18n()

  return (
    <li className="rating-row">
      <Badge p={p} best={best} />
      <a className="rating-name" href={transfermarktUrl('player', p.playerId, p.name, locale)} target="_blank" rel="noopener noreferrer"
        title={t('links.transfermarkt', { name: p.name })}>{p.name}</a>
      {best && <span className="rating-motm-inline" title={t('ratings.best')} aria-label={t('ratings.best')}>★</span>}
      <span className="rating-meta">
        {p.subbedOn != null && <span className="rating-on" title={t('ratings.subbedOn', { min: p.subbedOn })}>▲{p.subbedOn}′</span>}
        {p.subbedOff != null && <span className="rating-out" title={t('ratings.subbedOff', { min: p.subbedOff })}>▼{p.subbedOff}′</span>}
        {p.sentOff && <span className="rating-red-inline" title={t('ratings.sentOff')} aria-label={t('ratings.sentOff')} />}
        {p.goals > 0 && <span title={t('ratings.goals')}>⚽{p.goals > 1 ? `×${p.goals}` : ''}</span>}
        {p.assists > 0 && <span title={t('ratings.assists')}>🅰{p.assists > 1 ? `×${p.assists}` : ''}</span>}
        {p.captain && <span title={t('ratings.captain')}>({t('ratings.captainShort')})</span>}
        {p.position && <span title={t(POSITION_NAME[p.position])}>{t(POSITION_LABEL[p.position])}</span>}
        {p.minutes != null && <span>{t('ratings.minutes', { n: p.minutes })}</span>}
      </span>
    </li>
  )
}