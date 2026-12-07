import { useEffect, useMemo, useState } from 'react'
import { getAccuracySummary, getFeatured } from '../api'
import { FEATURED_COUNT, accuracyRate, favouriteOutcome, featuredCards, teamInitials } from '../Home'
import { minuteLabel } from './MatchStatus'
import { matchHash } from '../MatchRoute'
import { useI18n } from '../i18n/useI18n'
import type { MessageKey } from '../i18n/messages'
import type { AccuracySummary, FeaturedOutcome, MatchSummary } from '../types'

/*
 * Maç seçilmemişken sağ panel: nasıl çalışır adımları, günün öne çıkan maçları (hazır tahminin 1/X/2 olasılıkları,
 * tıklanınca analiz açılır); yanda (geniş ekranda sağ sütun, maç sayfasındaki puan durumu gibi; dar ekranda altta)
 * son değerlendirilen maçlar ve son 30 günün isabet şeridi. Veriler AI çağırmaz; alınamazsa ilgili bölüm gizlenir.
 * Angular karşılığı: frontend-angular/src/app/components/home-panel.ts/.html (seçim mantığı ortak: Home.ts).
 */
const STEPS: [MessageKey, MessageKey][] = [
  ['home.step1Title', 'home.step1Text'],
  ['home.step2Title', 'home.step2Text'],
  ['home.step3Title', 'home.step3Text'],
]

interface Props {
  date: string
  matches: MatchSummary[]
  now: number
  // Listenin son çekilme zamanı: canlı dakika yenilemeler arasında da ilerlesin (minuteLabel).
  fetchedAt: number
  // Misafirde false: öne çıkan maçlar popüler maçlardan seçilir, misafir popüler maçları görmez.
  showFeatured: boolean
  // Son değerlendirilen maçlar yeni sekmede açılabilir mi (misafir başka günün maçını açamaz)
  linkRecent: boolean
  onSelect: (id: number) => void
}

export default function HomePanel({ date, matches, now, fetchedAt, showFeatured, linkRecent, onSelect }: Props) {
  const { t, pct, loc, locale } = useI18n()
  // null: yükleniyor (kart iskeletleri gösterilir)
  const [outcomes, setOutcomes] = useState<FeaturedOutcome[] | null>(null)
  const [summary, setSummary] = useState<AccuracySummary | null>(null)

  useEffect(() => {
    if (!showFeatured) {
      setOutcomes([])
      return
    }
    setOutcomes(null)
    let cancelled = false
    getFeatured(date).then(data => { if (!cancelled) setOutcomes(data) }).catch(() => { if (!cancelled) setOutcomes([]) })
    return () => { cancelled = true }
  }, [date, showFeatured])

  useEffect(() => {
    let cancelled = false
    getAccuracySummary().then(data => { if (!cancelled) setSummary(data) }).catch(() => {})
    return () => { cancelled = true }
  }, [])

  const cards = useMemo(() => featuredCards(matches, outcomes ?? [], now), [matches, outcomes, now])
  const featuredLoading = showFeatured && outcomes === null
  const rate = accuracyRate(summary)
  const time = (iso: string) => new Date(iso).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })
  const dayMonth = (iso: string) => new Date(iso).toLocaleDateString(locale, { day: '2-digit', month: '2-digit' })

  const team = (name: string, logo: string | null, goals: number | null) => (
    <div className="home-team">
      {logo
        ? <img className="home-logo" src={logo} alt="" loading="lazy" />
        : <span className="home-initials" aria-hidden="true">{teamInitials(name)}</span>}
      {name}
      {goals !== null && <span className="home-team-score">{goals}</span>}
    </div>
  )

  return (
    <div className="match-view">
    <div className="home">
      <div className="empty">
        <p className="empty-title">{t('forecast.emptyTitle')}</p>
      </div>

      <ol className="home-steps">
        {STEPS.map(([title, text], i) => (
          <li className="home-step" key={title}>
            <span className="home-step-n" aria-hidden="true">{i + 1}</span>
            <h3>{t(title)}</h3>
            <p>{t(text)}</p>
          </li>
        ))}
      </ol>

      {featuredLoading && (
        <section aria-busy="true">
          <div className="home-head">
            <h2 className="home-title">{t('home.featuredTitle')}</h2>
          </div>
          <div className="home-cards">
            {Array.from({ length: FEATURED_COUNT }, (_, i) => (
              <div className="home-card skeleton" key={i} aria-hidden="true">
                <span className="skeleton-line" style={{ width: '45%' }} />
                <span className="skeleton-line" style={{ width: '70%', height: '1rem' }} />
                <span className="skeleton-line" style={{ width: '62%', height: '1rem' }} />
                <span className="skeleton-line" style={{ width: '100%', height: '0.5rem' }} />
                <span className="skeleton-line" style={{ width: '80%' }} />
              </div>
            ))}
          </div>
        </section>
      )}

      {cards.length > 0 && (
        <section>
          <div className="home-head">
            <h2 className="home-title">{t('home.featuredTitle')}</h2>
            <p className="home-hint">{t('home.featuredHint')}</p>
          </div>
          <div className="home-cards">
            {cards.map(({ match: m, outcome: o, live, score, homeLogo, awayLogo }) => {
              const fav = favouriteOutcome(o)
              return (
              <button type="button" className="home-card" key={m.id} onClick={() => onSelect(m.id)}>
                <span className="home-card-top">
                  <span>{m.league}</span>
                  <span className={`home-card-time${live ? ' home-card-live' : ''}`}>{live ? `● ${minuteLabel(m, fetchedAt, now)}` : time(m.kickoff)}</span>
                </span>
                {team(m.homeTeam, homeLogo, score?.[0] ?? null)}
                {team(m.awayTeam, awayLogo, score?.[1] ?? null)}
                <span className="home-bar" aria-hidden="true">
                  <span className="home-bar-home" style={{ width: `${o.home}%` }} />
                  <span className="home-bar-draw" style={{ width: `${o.draw}%` }} />
                  <span className="home-bar-away" style={{ width: `${o.away}%` }} />
                </span>
                <span className="home-bar-legend">
                  <span className={fav === 'home' ? 'is-fav' : undefined}>1 <b>{pct(o.home)}</b></span>
                  <span className={fav === 'draw' ? 'is-fav' : undefined}>X <b>{pct(o.draw)}</b></span>
                  <span className={fav === 'away' ? 'is-fav' : undefined}>2 <b>{pct(o.away)}</b></span>
                </span>
                {o.broadcast && (
                  <span className="home-card-broadcast" title={t('fixture.broadcastTitle')}>
                    <svg className="tv-icon" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8"
                      strokeLinecap="round" strokeLinejoin="round"><rect x="3" y="7" width="18" height="12" rx="2.5" /><path d="m8.5 3 3.5 4 3.5-4" /></svg>
                    {o.broadcast}
                  </span>
                )}
              </button>
              )
            })}
          </div>
        </section>
      )}
    </div>

    {summary && (summary.recent.length > 0 || rate !== null) && (
      <aside className="match-aside home-aside">
      {summary.recent.length > 0 && (
        <section className="home-recent">
          <h2 className="home-title">{t('accuracy.recent')}</h2>
          <div className="admin-table-wrap">
            <table className="admin-table">
              <thead>
                <tr>
                  <th>{t('accuracy.col.match')}</th>
                  <th>{t('accuracy.col.score')}</th>
                  <th>{t('accuracy.col.predicted')}</th>
                  <th className="usage-num">{t('accuracy.col.picksHit')}</th>
                </tr>
              </thead>
              <tbody>
                {summary.recent.map(m => (
                  <tr key={m.fixtureId}>
                    <td>
                      {/* Maç ayrıntısı (olaylar, puanlar, istatistikler) yeni sekmede #match/<id> ile açılır; misafire kapalı. */}
                      {linkRecent
                        ? <a className="home-recent-link" href={matchHash(m.fixtureId)} target="_blank" rel="noopener"
                            title={t('accuracy.openMatch', { match: `${m.homeTeam} – ${m.awayTeam}` })}>{m.homeTeam} – {m.awayTeam}</a>
                        : <>{m.homeTeam} – {m.awayTeam}</>}
                      <div className="admin-sub">{dayMonth(m.kickoff)} · {m.league}</div>
                    </td>
                    <td className="admin-nowrap">{m.score}{m.halfTimeScore && <span className="admin-sub"> ({m.halfTimeScore})</span>}</td>
                    <td className="admin-nowrap">
                      <span className={m.resultHit ? 'acc-hit' : 'acc-miss'} aria-hidden="true">{m.resultHit ? '✓' : '✗'}</span>{' '}
                      {t(`accuracy.outcome.${m.predictedResult}`)} {pct(m.predictedProbability)}
                    </td>
                    <td className="usage-num">{m.pickHits} / {m.picks}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}

      {rate !== null && (
        <p className="home-accuracy" aria-label={t('home.accuracyAria', { days: summary.days, picks: summary.picks })}>
          <span><span className="home-accuracy-rate">{pct(rate)}</span>{t('home.accuracy', { days: summary.days })}</span>
          {summary.markets.length > 0 && (
            <span className="home-hint">
              {summary.markets.map(mk => `${loc(mk.label)} ${pct(Math.round(mk.hitRate ?? 0))}`).join(' · ')}
            </span>
          )}
        </p>
      )}
      </aside>
    )}
    </div>
  )
}