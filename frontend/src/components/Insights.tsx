import { isBlankImage } from '../Absences'
import type { ForecastResult } from '../types'
import { aiScoreRows, impactRows, insightFacts, rangeView, scorerRows } from '../Insights'
import { useI18n } from '../i18n/useI18n'
import BrandLogo from './BrandLogo'

function Logo({ src }: { src: string | null }) {
  return src ? <img className="insight-logo" src={src} alt="" loading="lazy" referrerPolicy="no-referrer" onError={e => { e.currentTarget.hidden = true }} onLoad={e => { e.currentTarget.hidden = isBlankImage(e.currentTarget) }} /> : null
}

/*
 * Yapay zekaların skor tahmini: sitenin kendi skoru ve cevap veren modeller, logolarıyla yan yana; haberden alınan skorun altında kaynağı yazar. Hiçbir modelin skoru yoksa çıkmaz.
 * Angular karşılığı: frontend-angular/src/app/components/insights-panel.ts.
 */
function AiScores({ f }: { f: ForecastResult }) {
  const { t } = useI18n()
  const rows = aiScoreRows(f, t)
  if (rows.length === 0)
    return null

  return (
    <section className="insight insight-ai">
      <h3>{t('insights.ai.title')}</h3>
      <p className="insight-note">{t(rows.some(r => r.url) ? 'insights.ai.newsNote' : 'insights.ai.note')}</p>
      <ul className="ai-scores">
        {rows.map(r => (
          <li key={r.key} className={r.own ? 'is-own' : undefined}>
            <span className="ai-score-logo" style={{ color: r.color }} aria-hidden="true">
              {r.own && <BrandLogo />}
              {r.path && <svg viewBox="0 0 24 24" fill="currentColor"><path d={r.path} /></svg>}
              {r.image && <img src={r.image} alt="" loading="lazy" referrerPolicy="no-referrer" onError={e => { e.currentTarget.hidden = true }} onLoad={e => { e.currentTarget.hidden = isBlankImage(e.currentTarget) }} />}
            </span>
            <span className="ai-score-name">{r.name}</span>
            <strong>{r.score}</strong>
            {r.url && <a className="ai-score-source" href={r.url} target="_blank" rel="noopener noreferrer nofollow">{r.source}</a>}
          </li>
        ))}
      </ul>
    </section>
  )
}

/** Tahminin yanındaki ek bilgi kartları (ForecastResult.insights); verisi olmayan kart çıkmaz, eski tahminlerde hiçbiri yoktur. */
export default function Insights({ f }: { f: ForecastResult }) {
  const { t, pct, locale } = useI18n()
  const scorers = scorerRows(f, t)
  const impacts = impactRows(f, t, pct)
  const facts = insightFacts(f, t, locale)
  if (!f.insights)
    return null

  return (
    <div className="insights" data-section="insights">
      <AiScores f={f} />
      {scorers.length > 0 && (
        <section className="insight">
          <h3>{t('insights.scorers.title')}</h3>
          <p className="insight-note">{t('insights.scorers.note')}</p>
          <ul className="insight-rows">
            {scorers.map(s => (
              <li key={s.key}>
                <Logo src={s.logo} />
                <div className="insight-main">
                  <p className="insight-name">{s.player}{s.doubtful && <span className="insight-badge is-Medium">{t('insights.doubtful')}</span>}</p>
                  <p className="insight-detail">{s.detail}</p>
                  <div className="meter" aria-hidden="true"><span className="meter-fill" style={{ width: `${s.percent}%` }} /></div>
                </div>
                <strong>{pct(s.percent)}</strong>
              </li>
            ))}
          </ul>
        </section>
      )}
      {impacts.length > 0 && (
        <section className="insight">
          <h3>{t('insights.impact.title')}</h3>
          <p className="insight-note">{t('insights.impact.note')}</p>
          {impacts.map(i => (
            <div key={i.key} className="impact">
              <div className="impact-head">
                <Logo src={i.logo} />
                <div className="insight-main">
                  <p className="insight-name">{i.player}{i.doubtful && <span className="insight-badge is-Medium">{t('insights.doubtful')}</span>}</p>
                  <p className="insight-detail">{i.detail}</p>
                </div>
              </div>
              <dl className="impact-boxes">
                <div className="is-with"><dt>{t('insights.impact.with')}</dt><dd>{pct(i.with)}</dd></div>
                <div><dt>{t('insights.impact.without')}</dt><dd>{pct(i.without)}</dd></div>
              </dl>
            </div>
          ))}
        </section>
      )}
      {facts.map(fact => (
        <section key={fact.key} className="insight">
          <h3>{fact.title}</h3>
          <p className="insight-note">{fact.note}</p>
          <ul className="insight-rows">
            {fact.rows.map(r => (
              <li key={r.team}>
                <Logo src={r.logo} />
                <div className="insight-main">
                  <p className="insight-name">{r.team}{r.badge && <span className={`insight-badge is-${r.level}`}>{r.badge}</span>}</p>
                  <p className="insight-detail">{r.detail}</p>
                </div>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  )
}

/** Tahminin belirsizlik aralığı; sayfanın en altında durur. Angular karşılığı: insights-panel.ts InsightRange. */
export function InsightRange({ f }: { f: ForecastResult }) {
  const { t, pct } = useI18n()
  const range = rangeView(f, t)
  if (!range)
    return null

  return (
    <section className="insight insight-range">
      <h3>{t('insights.range.title')}</h3>
      <p className="insight-note">{t('insights.range.note')}</p>
      <ul className="insight-ranges">
        {range.rows.map(r => (
          <li key={r.key}>
            <span className="insight-range-name">{r.name}</span>
            <span className="insight-range-bar" aria-hidden="true">
              <i style={{ left: `${r.low}%`, width: `${r.high - r.low}%` }} /><b style={{ left: `${r.value}%` }} />
            </span>
            <strong>{pct(r.low)} – {pct(r.high)}</strong>
          </li>
        ))}
      </ul>
      <p className="insight-detail">{range.summary}</p>
    </section>
  )
}
