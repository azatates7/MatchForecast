import { useEffect, useMemo, useState } from 'react'
import { getAccuracySummary, getFeatured } from '../api'
import { accuracyRate, featuredCards, teamInitials } from '../Home'
import { useI18n } from '../i18n/useI18n'
import type { MessageKey } from '../i18n/messages'
import type { AccuracySummary, FeaturedOutcome, MatchSummary } from '../types'

/*
 * Maç seçilmemişken sağ panel: nasıl çalışır adımları, günün öne çıkan maçları (hazır tahminin 1/X/2 olasılıkları,
 * tıklanınca analiz açılır) ve son 30 günün isabet şeridi. Veriler AI çağırmaz; alınamazsa ilgili bölüm gizlenir.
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
  // Misafirde false: öne çıkan maçlar popüler maçlardan seçilir, misafir popüler maçları görmez.
  showFeatured: boolean
  onSelect: (id: number) => void
}

export default function HomePanel({ date, matches, now, showFeatured, onSelect }: Props) {
  const { t, pct, loc, locale } = useI18n()
  const [outcomes, setOutcomes] = useState<FeaturedOutcome[]>([])
  const [summary, setSummary] = useState<AccuracySummary | null>(null)

  useEffect(() => {
    if (!showFeatured) {
      setOutcomes([])
      return
    }
    let cancelled = false
    getFeatured(date).then(data => { if (!cancelled) setOutcomes(data) }).catch(() => { if (!cancelled) setOutcomes([]) })
    return () => { cancelled = true }
  }, [date, showFeatured])

  useEffect(() => {
    let cancelled = false
    getAccuracySummary().then(data => { if (!cancelled) setSummary(data) }).catch(() => {})
    return () => { cancelled = true }
  }, [])

  const cards = useMemo(() => featuredCards(matches, outcomes, now), [matches, outcomes, now])
  const rate = accuracyRate(summary)
  const time = (iso: string) => new Date(iso).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })

  const team = (name: string, logo: string | null) => (
    <div className="home-team">
      {logo
        ? <img className="home-logo" src={logo} alt="" loading="lazy" />
        : <span className="home-initials" aria-hidden="true">{teamInitials(name)}</span>}
      {name}
    </div>
  )

  return (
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

      {cards.length > 0 && (
        <section>
          <div className="home-head">
            <h2 className="home-title">{t('home.featuredTitle')}</h2>
            <p className="home-hint">{t('home.featuredHint')}</p>
          </div>
          <div className="home-cards">
            {cards.map(({ match: m, outcome: o, live, homeLogo, awayLogo }) => (
              <button type="button" className="home-card" key={m.id} onClick={() => onSelect(m.id)}>
                <span className="home-card-top">
                  <span>{m.league}</span>
                  <span className={`home-card-time${live ? ' home-card-live' : ''}`}>{live ? `● ${t('home.live')}` : time(m.kickoff)}</span>
                </span>
                {team(m.homeTeam, homeLogo)}
                {team(m.awayTeam, awayLogo)}
                <span className="home-bar" aria-hidden="true">
                  <span className="home-bar-home" style={{ width: `${o.home}%` }} />
                  <span className="home-bar-draw" style={{ width: `${o.draw}%` }} />
                  <span className="home-bar-away" style={{ width: `${o.away}%` }} />
                </span>
                <span className="home-bar-legend">
                  <span>1 <b>{pct(o.home)}</b></span>
                  <span>X <b>{pct(o.draw)}</b></span>
                  <span>2 <b>{pct(o.away)}</b></span>
                </span>
              </button>
            ))}
          </div>
        </section>
      )}

      {summary && rate !== null && (
        <p className="home-accuracy" aria-label={t('home.accuracyAria', { days: summary.days, picks: summary.picks })}>
          <span><span className="home-accuracy-rate">{pct(rate)}</span>{t('home.accuracy', { days: summary.days })}</span>
          {summary.markets.length > 0 && (
            <span className="home-hint">
              {summary.markets.map(mk => `${loc(mk.label)} ${pct(Math.round(mk.hitRate ?? 0))}`).join(' · ')}
            </span>
          )}
        </p>
      )}
    </div>
  )
}