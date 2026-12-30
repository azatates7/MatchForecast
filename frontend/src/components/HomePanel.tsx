import { isBlankImage } from '../Absences'
import { useEffect, useMemo, useRef, useState, type KeyboardEvent as ReactKeyboardEvent, type PointerEvent as ReactPointerEvent } from 'react'
import { getAccuracyRecent, getAccuracySummary } from '../api'
import { countdownView } from '../Countdown'
import CountdownBar from './CountdownBar'
import { FEATURED_COUNT, STRONGEST_COUNT, accuracyRate, confidenceGap, favouriteOutcome, featuredCards, rateText, strongestPicks, teamInitials, trendPath, trendPoints } from '../Home'
import { minuteLabel } from './MatchStatus'
import { isPlainClick, matchPath } from '../MatchRoute'
import { useI18n } from '../i18n/useI18n'
import type { MessageKey } from '../i18n/messages'
import type { AccuracyDay, AccuracyMatch, AccuracySummary, FeaturedOutcome, MatchSummary } from '../types'

/*
 * Maç seçilmemişken sağ panel: günün en güçlü 3 tahmini, günün öne çıkan maçları (hazır tahminin 1/X/2 olasılıkları, tıklanınca analiz açılır); yanda (geniş ekranda sağ sütun, maç sayfasındaki puan durumu gibi; dar ekranda altta) son değerlendirilen maçlar ve altında son 30 günün isabet kartı. Veriler AI çağırmaz; alınamazsa ilgili bölüm gizlenir.
 * Angular karşılığı: frontend-angular/src/app/components/home-panel.ts/.html (seçim mantığı ortak: Home.ts).
 */
const STEPS: [MessageKey, MessageKey][] = [
  ['home.step1Title', 'home.step1Text'],
  ['home.step2Title', 'home.step2Text'],
  ['home.step3Title', 'home.step3Text'],
]

interface Props {
  // Hazır tahminlerin 1/X/2 olasılıkları (App çeker; maç listesindeki şerit de kullanır). null: yükleniyor.
  outcomes: FeaturedOutcome[] | null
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

export default function HomePanel({ outcomes, matches, now, fetchedAt, showFeatured, linkRecent, onSelect }: Props) {
  const { t, loc, pct, locale, leagueName } = useI18n()
  const [summary, setSummary] = useState<AccuracySummary | null>(null)

  useEffect(() => {
    let cancelled = false
    getAccuracySummary().then(data => { if (!cancelled) setSummary(data) }).catch(() => {})

    return () => { cancelled = true }
  }, [])

  const cards = useMemo(() => featuredCards(matches, outcomes ?? [], now), [matches, outcomes, now])
  const best = useMemo(() => strongestPicks(matches, outcomes ?? [], now), [matches, outcomes, now])
  const featuredLoading = showFeatured && outcomes === null
  const rate = accuracyRate(summary)
  const time = (iso: string) => new Date(iso).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })

  const team = (name: string, logo: string | null, goals: number | null) => (
    <div className="home-team">
      <HomeLogo src={logo} name={name} />
      <span className="home-team-name" title={name}>{name}</span>
      {goals !== null && <span className="home-team-score">{goals}</span>}
    </div>
  )

  return (
    <div className="match-view">
    <div className="home">
      {/* "Bir maç seçin" ve adımlar yalnızca öne çıkan maç yokken; listede maç da yoksa hiç gösterilmez (seçilecek maç yok). */}
      {matches.length > 0 && !featuredLoading && cards.length === 0 && (
        <>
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
        </>
      )}

      {best.length > 0 && (
        <section>
          <div className="home-head">
            <h2 className="home-title">{best.length > 1 ? t('home.strongestN', { n: best.length }) : t('home.strongest')}</h2>
          </div>
          <div className="home-bests">
            {best.map(({ match: m, pick }) => (
              <a href={matchPath(m.id)} className="home-best" key={m.id} onClick={e => { if (isPlainClick(e)) onSelect(m.id) }}>
                <small>{leagueName(m.league, m.country)} · {time(m.kickoff)}</small>
                <strong className="home-best-teams">{m.homeTeam} – {m.awayTeam}</strong>
                <span className="home-best-pick"><i aria-hidden="true">★</i> <b>{loc(pick.label)}</b></span>
                <span className="home-best-rate">{pct(pick.confidence)}<small>{t('home.confidence')}</small></span>
              </a>
            ))}
          </div>
        </section>
      )}

      {featuredLoading && (
        <div className="home-bests" aria-hidden="true">
          {Array.from({ length: STRONGEST_COUNT }, (_, i) => <div className="home-best skeleton" key={i} />)}
        </div>
      )}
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
            {/* Gece analizi ve hazır analizler misafire açık değil: açıklama yalnızca üyeye gösterilir. */}
            {showFeatured && <p className="home-hint">{t('home.featuredHint')}</p>}
          </div>
          <div className="home-cards">
            {cards.map(({ match: m, outcome: o, live, score, homeLogo, awayLogo }) => {
              const fav = favouriteOutcome(o)
              // Başlamamış maçta köşe rozeti ve aşama çubuğu (12 saatten uzakta ya da canlıda yok).
              const countdown = live ? null : countdownView(m.kickoff, now, t, { ready: true, updated: o.withLineups })

              return (
              <a href={matchPath(m.id)} className={`home-card${countdown?.left ? ' has-countdown' : ''}`} key={m.id} onClick={e => { if (isPlainClick(e)) onSelect(m.id) }}>
                <span className="home-card-top">
                  <span>{leagueName(m.league, m.country)}</span>
                  <span className={`home-card-time${live ? ' home-card-live' : ''}`}>{live ? `● ${minuteLabel(m, fetchedAt, now)}` : time(m.kickoff)}</span>
                </span>
                {team(m.homeTeam, homeLogo, score?.[0] ?? null)}
                {team(m.awayTeam, awayLogo, score?.[1] ?? null)}
                {countdown && <CountdownBar view={countdown} compact />}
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
                  <span className="home-card-broadcast" title={`${t('fixture.broadcastTitle')}: ${o.broadcast}`}>
                    <svg className="tv-icon" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8"
                      strokeLinecap="round" strokeLinejoin="round"><rect x="3" y="7" width="18" height="12" rx="2.5" /><path d="m8.5 3 3.5 4 3.5-4" /></svg>
                    <span className="home-card-channel">{o.broadcast}</span>
                  </span>
                )}
              </a>
              )
            })}
          </div>
        </section>
      )}

      {/* Öne çıkan maçların altında isabet tabloları (Ortalamalar, Tahmin türüne göre); seçilmiş tahmin azsa gizli. */}
      {summary && rate !== null && <AccuracyTables summary={summary} />}
    </div>

    {summary && (summary.recent.length > 0 || rate !== null) && (
      <aside className="match-aside home-aside">
        {summary.recent.length > 0 && <RecentMatches summary={summary} linkRecent={linkRecent} />}
        {rate !== null && <AccuracyCard summary={summary} rate={rate} />}
      </aside>
    )}
    </div>
  )
}

// Biten maçta tahmin etiketi: tuttuysa yeşil, tutmadıysa kırmızı.
function RecentTag({ hit, title, text, rate }: { hit: boolean; title: string; text: string; rate: string }) {
  const { t } = useI18n()

  return (
    <span className={`recent-tag${hit ? '' : ' is-miss'}`} title={`${title}: ${t(hit ? 'accuracy.topHit' : 'accuracy.topMiss')}`}>
      <b aria-hidden="true">{hit ? '✓' : '✗'}</b><span className="sr-only">{title}, {t(hit ? 'accuracy.topHit' : 'accuracy.topMiss')}: </span>
      {text} <small>{rate}</small>
    </span>
  )
}

/*
 * Son değerlendirilen maçlar: üyede 5'erli, misafirde 10'arlı sayfalar (sayıyı API belirler); altta "Önceki" (ilk sayfada yok), sayfa numarası ve "Sonraki" (son sayfada yok).
 * İlk sayfa özetle gelir. Sayfalama imleçlidir: her sayfa bir önceki sayfanın son satırından sonrasını ister (backend AccuracySummaryController.Page).
 * Açılan sayfaların imleçleri saklanır; "Önceki" bu imleçle sayfayı yeniden ister. Bu arada yeni maç değerlendirildiyse yalnızca ilk sayfaya eklenir, diğer sayfalar kaymaz; silinen satır yalnızca kendi sayfasından düşer.
 * İstek başarısız olursa mevcut sayfa kalır.
 */
function RecentMatches({ summary, linkRecent }: { summary: AccuracySummary; linkRecent: boolean }) {
  const { t, pct, loc, locale, leagueName } = useI18n()
  const ref = useRef<HTMLElement>(null)
  const [page, setPage] = useState<{ items: AccuracyMatch[]; next: string | null }>({ items: summary.recent, next: summary.recentNext ?? null })
  // cursors[i]: (i + 1). sayfayı isteyen imleç; ilk sayfanınki null.
  const [cursors, setCursors] = useState<(string | null)[]>([null])
  const [loading, setLoading] = useState(false)
  const dayMonth = (iso: string) => new Date(iso).toLocaleDateString(locale, { day: '2-digit', month: '2-digit' })

  // Özet yenilenince ilk sayfaya dönülür.
  useEffect(() => {
    setPage({ items: summary.recent, next: summary.recentNext ?? null })
    setCursors([null])
  }, [summary])

  const load = (stack: (string | null)[]) => {
    setLoading(true)
    getAccuracyRecent(stack[stack.length - 1])
      .then(p => {
        setPage({ items: p.items, next: p.nextCursor })
        setCursors(stack)
        // Uzun sayfanın altındaki düğmeye basıldıysa tablonun başı görünür kalsın.
        if ((ref.current?.getBoundingClientRect().top ?? 0) < 0)
          ref.current?.scrollIntoView({ block: 'start' })
      })
      .catch(() => { /* mevcut sayfa kalır */ })
      .finally(() => setLoading(false))
  }

  return (
    <section className="home-recent" ref={ref} aria-busy={loading}>
      <h2 className="home-title">{t('accuracy.recent')}</h2>
      <ul className="recent-cards">
        {page.items.map(m => (
          <li key={m.fixtureId} className="recent-card">
            <div className="recent-card-title">
              {/* Maç ayrıntısı (olaylar, puanlar, istatistikler) yeni sekmede /match/<id> ile açılır; misafire kapalı. */}
              {linkRecent
                ? <a className="home-recent-link" href={matchPath(m.fixtureId)} target="_blank" rel="noopener"
                    title={t('accuracy.openMatch', { match: `${m.homeTeam} – ${m.awayTeam}` })}>{m.homeTeam} – {m.awayTeam}</a>
                : <>{m.homeTeam} – {m.awayTeam}</>}
            </div>
            <span className="recent-card-score" title={t('accuracy.col.score')}><b>{m.score}</b>{m.halfTimeScore && <> ({m.halfTimeScore})</>}</span>
            <div className="recent-card-meta"><time dateTime={m.kickoff}>{dayMonth(m.kickoff)}</time> · {leagueName(m.league)}</div>
            <div className="recent-card-foot">
              <RecentTag hit={m.resultHit} title={t('outcome.fullTime')} text={t(`accuracy.outcome.${m.predictedResult}`)} rate={pct(m.predictedProbability)} />
              {m.topPick && <RecentTag hit={m.topPick.hit} title={t('highlight.title')} text={loc(m.topPick.label)} rate={pct(m.topPick.confidence)} />}
              <span className="recent-card-count" role="img" aria-label={`${t('accuracy.col.picksHit')}: ${m.pickHits} / ${m.picks}`} title={t('accuracy.col.picksHit')}>
                <span className="recent-card-bar"><i style={{ width: `${m.picks > 0 ? Math.round((m.pickHits / m.picks) * 100) : 0}%` }} /></span>
                {m.pickHits}/{m.picks}
              </span>
            </div>
          </li>
        ))}
      </ul>
      {(cursors.length > 1 || page.next) && (
        <nav className="pager" aria-label={t('accuracy.pagerAria')}>
          {cursors.length > 1
            ? <button type="button" className="pager-btn" disabled={loading} onClick={() => load(cursors.slice(0, -1))}>‹ {t('accuracy.prev')}</button>
            : <span />}
          <span className="pager-page">{t('accuracy.page', { n: cursors.length })}</span>
          {page.next
            ? <button type="button" className="pager-btn" disabled={loading} onClick={() => load([...cursors, page.next])}>{t('accuracy.next')} ›</button>
            : <span />}
        </nav>
      )}
    </section>
  )
}

/*
 * "Tahminlerimiz ne kadar isabetli ?": son 30 günün seçilmiş tahmin isabeti, son 14 günün günlük çizgisi, maç sonucu (1X2) isabeti, en çok tahmin yapılan türlerin isabeti ve kalibrasyon cümlesi ("%70–79 güvenle verilenlerin gerçekleşmesi %72"). Çizgi az veride gizlenir.
 */
const TREND_W = 160
const TREND_H = 44

function AccuracyCard({ summary, rate }: { summary: AccuracySummary; rate: number }) {
  const { t, pct, loc, locale } = useI18n()
  const path = trendPath(summary.daily, TREND_W, TREND_H)
  const days = summary.daily?.length ?? 0
  const values = (summary.daily ?? []).map(d => (d.hitRate == null ? '–' : pct(Math.round(d.hitRate)))).join(', ')
  const cal = summary.calibration

  return (
    <section className="home-accuracy" aria-label={t('home.accuracyAria', { days: summary.days, picks: summary.picks })}>
      <h2 className="home-title">{t('home.accuracyTitle')}</h2>
      <p className="home-hint">{t('home.accuracyMeta', { days: summary.days, picks: summary.picks.toLocaleString(locale) })}</p>
      <div className="home-accuracy-main">
        <span className="home-accuracy-rate">{pct(rate)}</span>
        {path && <AccuracyTrend daily={summary.daily ?? []} path={path} ariaLabel={t('home.accuracyTrendAria', { days, values })} caption={t('home.accuracyTrend', { days })} />}
      </div>
      {summary.resultAccuracy != null && (
        <p className="home-accuracy-result">
          {t('home.accuracyResult')} <b>{pct(Math.round(summary.resultAccuracy))}</b> · {t('home.accuracyResultMatches', { n: summary.resultMatches ?? 0 })}
        </p>
      )}
      {summary.markets.length > 0 && (
        <ul className="home-accuracy-chips">
          {summary.markets.map(mk => <li key={mk.market}>{loc(mk.label)} <b>{pct(Math.round(mk.hitRate ?? 0))}</b></li>)}
        </ul>
      )}
      {cal?.hitRate != null && (
        <p className="home-hint">{t('home.accuracyCalibration', { from: cal.from, to: cal.to, rate: pct(Math.round(cal.hitRate)) })}</p>
      )}
    </section>
  )
}

/*
 * İsabet kartındaki günlük çizgi ve değer ipucu: fare, dokunma veya ←/→ tuşlarıyla gezilen günün noktası işaretlenir, balonda tarih ve tek ondalıklı oran (%72,6) görünür.
 * Konum, SVG'nin ekran dönüşümüyle (getScreenCTM) hesaplanır; kutu oranı değişse de en yakın gün doğru seçilir. Tüm değerler aria etiketinde de bulunur, balon yalnızca görsel ipucudur.
 */
function AccuracyTrend({ daily, path, ariaLabel, caption }: { daily: AccuracyDay[]; path: string; ariaLabel: string; caption: string }) {
  const { t, locale, lang } = useI18n()
  const points = useMemo(() => trendPoints(daily, TREND_W, TREND_H), [daily])
  const figRef = useRef<HTMLElement>(null)
  const svgRef = useRef<SVGSVGElement>(null)
  const [tip, setTip] = useState<{ index: number; left: number } | null>(null)

  // Dokunmayla açılan balon, çizginin dışına dokununca kapanır (fare ayrılınca zaten kapanır).
  useEffect(() => {
    if (!tip)
      return

    const close = (e: PointerEvent) => { if (!figRef.current?.contains(e.target as Node)) setTip(null) }
    document.addEventListener('pointerdown', close)

    return () => document.removeEventListener('pointerdown', close)
  }, [tip])

  const show = (index: number) => {
    const svg = svgRef.current
    const fig = figRef.current
    const ctm = svg?.getScreenCTM()
    const p = points[index]
    if (!svg || !fig || !ctm || !p)
      return

    const pt = svg.createSVGPoint()
    pt.x = p.x
    pt.y = p.y ?? TREND_H
    const rect = fig.getBoundingClientRect()
    // Balon kartın dışına taşmasın: yarı genişliği kadar içeride tutulur.
    setTip({ index, left: Math.min(Math.max(pt.matrixTransform(ctm).x - rect.left, 80), Math.max(80, rect.width - 80)) })
  }

  const showAt = (e: ReactPointerEvent<SVGSVGElement>) => {
    const svg = svgRef.current
    const ctm = svg?.getScreenCTM()
    if (!svg || !ctm || points.length < 2)
      return

    const pt = svg.createSVGPoint()
    pt.x = e.clientX
    pt.y = e.clientY
    const x = pt.matrixTransform(ctm.inverse()).x
    show(Math.min(points.length - 1, Math.max(0, Math.round(x / (TREND_W / (points.length - 1))))))
  }

  const onKeyDown = (e: ReactKeyboardEvent<HTMLElement>) => {
    const last = points.length - 1
    const current = tip?.index ?? last
    const next = e.key === 'ArrowLeft' ? current - 1 : e.key === 'ArrowRight' ? current + 1 : e.key === 'Home' ? 0 : e.key === 'End' ? last : null
    if (e.key === 'Escape')
      setTip(null)

    if (next === null)
      return

    e.preventDefault()
    show(Math.min(last, Math.max(0, next)))
  }

  const point = tip ? points[tip.index] : undefined
  const date = point ? new Date(`${point.day.date}T00:00:00`).toLocaleDateString(locale, { day: '2-digit', month: '2-digit' }) : ''

  return (
    <figure className="home-accuracy-trend" ref={figRef} tabIndex={0} onKeyDown={onKeyDown} onFocus={() => { if (!tip) show(points.length - 1) }} onBlur={() => setTip(null)}>
      <svg ref={svgRef} viewBox={`-3 -3 ${TREND_W + 6} ${TREND_H + 6}`} role="img" aria-label={ariaLabel}
        onPointerMove={showAt} onPointerDown={showAt} onPointerLeave={e => { if (e.pointerType === 'mouse') setTip(null) }}>
        <path d={path} />
        {point && point.y !== null && <circle className="home-accuracy-dot" cx={point.x} cy={point.y} r={3} />}
      </svg>
      {point && tip && (
        <div className="home-accuracy-tip" style={{ left: tip.left }} aria-hidden="true">
          {point.day.hitRate == null
            ? t('home.accuracyTipFew', { date, picks: point.day.picks })
            : t('home.accuracyTip', { date, rate: rateText(point.day.hitRate, locale, lang), hits: point.day.hits, picks: point.day.picks })}
        </div>
      )}
      <figcaption>{caption}</figcaption>
    </figure>
  )
}

/*
 * "Günün öne çıkan maçları"nın altında iki tablo: "Ortalamalar" (güven aralığına göre ortalama güven ve gerçekleşme; yönetimdeki kalibrasyon) ve "Tahmin türüne göre". Sayılar isabet özetinden (son 30 gün); seçilmiş tahmin azsa gösterilmez.
 */
function AccuracyTables({ summary }: { summary: AccuracySummary }) {
  const { t, pct, loc, locale, lang } = useI18n()
  const num = (n: number) => n.toLocaleString(locale)
  // 74.6 => "%74,6" (tr) / "74.6%" (en); örnek yoksa "–".
  const rate = (v: number | null) => {
    if (v === null)
      return '–'

    const n = v.toLocaleString(locale, { maximumFractionDigits: 1 })

    return lang === 'en' ? `${n}%` : `%${n}`
  }
  const buckets = summary.buckets ?? []
  const markets = summary.marketStats ?? []

  return (
    <>
      {buckets.length > 0 && (
        <section>
          <div className="home-head">
            <h2 className="home-title">{t('home.averages')}</h2>
            <p className="home-hint">{t('home.averagesHint', { days: summary.days })}</p>
          </div>
          <div className="admin-table-wrap">
            <table className="admin-table home-acc-table">
              <thead>
                <tr>
                  <th>{t('home.col.range')}</th>
                  <th className="usage-num">{t('home.col.picks')}</th>
                  <th className="usage-num">{t('home.col.confidence')}</th>
                  <th className="usage-num">{t('home.col.rate')}</th>
                  <th className="usage-num">{t('home.col.diff')}</th>
                </tr>
              </thead>
              <tbody>
                {buckets.map(b => {
                  const gap = confidenceGap(b.hitRate, b.averageConfidence)

                  return (
                    <tr key={b.from}>
                      <td className="admin-nowrap">{pct(b.from)} – {pct(b.to)}</td>
                      <td className="usage-num">{num(b.picks)}</td>
                      <td className="usage-num">{rate(b.averageConfidence)}</td>
                      <td className="usage-num">{rate(b.hitRate)}</td>
                      <td className={`usage-num ${gap?.cls ?? ''}`}>{gap ? `${gap.gap > 0 ? '+' : ''}${gap.gap.toLocaleString(locale)}` : '–'}</td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        </section>
      )}
      {markets.length > 0 && (
        <section>
          <div className="home-head">
            <h2 className="home-title">{t('home.byMarket')}</h2>
          </div>
          <div className="admin-table-wrap">
            <table className="admin-table home-acc-table">
              <thead>
                <tr>
                  <th>{t('home.col.market')}</th>
                  <th className="usage-num">{t('home.col.picks')}</th>
                  <th className="usage-num">{t('home.col.confidence')}</th>
                  <th className="usage-num">{t('home.col.rate')}</th>
                  <th className="usage-num">{t('home.col.diff')}</th>
                </tr>
              </thead>
              <tbody>
                {markets.map(m => {
                  // Gerçekleşme − ortalama güven (puan), Ortalamalar tablosuyla aynı: negatif = fazla iddialı, pozitif = temkinli.
                  const gap = confidenceGap(m.hitRate, m.averageConfidence)

                  return (
                    <tr key={m.market}>
                      <td>{loc(m.label)}</td>
                      <td className="usage-num">{num(m.picks)}</td>
                      <td className="usage-num">{rate(m.averageConfidence)}</td>
                      <td className="usage-num">{rate(m.hitRate)}</td>
                      <td className={`usage-num ${gap?.cls ?? ''}`}>{gap ? `${gap.gap > 0 ? '+' : ''}${gap.gap.toLocaleString(locale)}` : '–'}</td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        </section>
      )}
    </>
  )
}

// Logo yüklenemezse baş harfler (listedeki TeamLogo gibi); bozuk resim simgesi görünmez.
function HomeLogo({ src, name }: { src: string | null; name: string }) {
  const [failed, setFailed] = useState(false)

  return src && !failed
    ? <img className="home-logo" src={src} alt="" loading="lazy" referrerPolicy="no-referrer" onError={() => setFailed(true)} onLoad={e => setFailed(isBlankImage(e.currentTarget))} />
    : <span className="home-initials" aria-hidden="true">{teamInitials(name)}</span>
}