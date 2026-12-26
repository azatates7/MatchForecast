import { Fragment, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import type { AbsenceReport, AccuracySummary, ForecastResult, MarketComparison, MatchCoaches, MatchSummary, OutcomeProbabilities, RefereeInfo, ScoreChance, SecondHalfForecast, TeamMatchStats } from '../types'
import { createSecondHalf, getAccuracySummary, getMatchCoaches, getSavedForecast } from '../api'
import StatsTable from './StatsTable'
import { useI18n } from '../i18n/useI18n'
import { countdownText, countdownView } from '../Countdown'
import CountdownBar from './CountdownBar'
import {
  ABSENCE_LABEL, FORM_LABEL, POSITION_LABEL, POSITION_NAME, STRICTNESS_CLASS, STRICTNESS_LABEL, absenceFootnote, groupAbsences, hasAbsenceList,
  expectedGoals, hasRatings, kickoffDay, matchLineups, periodSummaries, lastName, pitchRows, ratingText, ratingTone, resultScores, sharedPitch, type SharedSide, playerInitials, rankLabel, refereeStats, countryLabel, flagUrl, shortName, squadValueText, teamLogo, transfermarktUrl, sourceLabel, teamContexts, updatedBeforeMatch, stampTime, type LineupView, type TeamContext,
  accuracyBadge, contextRows, forecastChange, forecastChangeCard, forecastChangeText, formTip, previousMatchText, squadShare, type ContextCell,
  LOADING_STEPS, REASON_ICONS, forecastReasons, loadingStepIndex, reasonText, reasonsFavorite, shareScore,
  absenceKeyLabel, favoriteDoubts, favoriteDoubtsText, officialLineupUpdate, swipeTeam, TEAM_TABS_QUERY, type Absence
} from '../Absences'
import { matchUrl } from '../MatchRoute'
import { shareForecast, type ShareResult } from '../ShareCard'
import Insights, { InsightRange } from './Insights'
import { favouriteOutcome, pickGroups, ringDash, titleCase } from '../Home'
import { MARKET_AGREEMENT, MARKET_DIVERGENCE, MARKET_LABEL, isDivergent, pickMarket } from '../Market'
import { analysisClosed, finalScore, isFinished, isLive, finishedLabel, halftimeScore, liveScore, minuteLabel, severeConditions, weatherInfo } from './MatchStatus'
import MatchEvents from './MatchEvents'
import MatchStats from './MatchStats'
import RecentForm from './RecentForm'
import PlayerRatings from './PlayerRatings'
import RefereeRecord from './RefereeRecord'
import Bet365Card from './Bet365Card'
import SectionNav from './SectionNav'
import TeamTabs from './TeamTabs'
import { useSwipe } from './UseSwipe'
import ForecastSettlement from './ForecastSettlement'
import { useGoalFlash } from './UseGoalFlash'

interface Props {
  match: MatchSummary | null
  forecast: ForecastResult | null
  loading: boolean
  error?: string
  onRetry: () => void
  /** false: hata sonrası "Tekrar dene" gizlenir (misafir) */
  canRetry?: boolean
  /** true: "Yeniden analiz et" gösterilir (yalnızca Admin; tahmini yeniden üretir, AI maliyeti var) */
  canReanalyze?: boolean
  /** true: analizi kapalı maçta (bitti, 60. dk geçti…) kayıtlı son tahmin istenebilir (accuracy.view; Admin) */
  canSeeSaved?: boolean
  /**
   * true: maç bilgisi güncel listeden geliyor; canlı skor ve dakika gösterilir. Tahmindeki maç bilgisi üretim anının kopyası olduğu için (ör. başka günün bağlantısı) eski skor/dakika gösterilmesin diye false verilir.
   */
  live?: boolean
  /** Adreste bir maç var (bağlantı / sayfa yenileme) ama bilgisi henüz gelmedi: boş ekran yerine "yükleniyor". */
  pending?: boolean
  /** İkinci yarı analizi üretilince güncel tahmini üst bileşene verir (ekrandaki tahmin yenilenir). */
  onForecastUpdate?: (forecast: ForecastResult) => void
  /** Dar ekranda "Maç ayrıntıları" içinde İlk 11'in altında gösterilen puan durumu (App verir; genişte sağ sütunda olduğu için verilmez). */
  standings?: ReactNode
  /** Maç listesinin çekildiği an ve ekran saati (ms): canlı maçın dakikasını ilerletmek için */
  fetchedAt?: number
  now?: number
}

/*
 * 1 / X / 2 olasılıkları tek çubukta; parçalar toplamı 100 olduğu için yan yana dizilir.
 * Dar parçaya yazı sığmadığı için (%12 altı) çubuğun altında üç değeri de gösteren bir satır her zaman bulunur.
 */
function ResultBar({ title, prefix, home, draw, away }: { title: string; prefix: string; home: number; draw: number; away: number }) {
  const { t, pct } = useI18n()
  const parts = [
    { key: '1', name: t('outcome.home'), value: home, className: 'seg-home' },
    { key: 'X', name: t('outcome.draw'), value: draw, className: 'seg-draw' },
    { key: '2', name: t('outcome.away'), value: away, className: 'seg-away' },
  ]

  return (
    <div className="result">
      <p className="result-title">{title}</p>
      <div className="result-bar" role="img" aria-label={`${title}: ${prefix} 1 ${pct(home)}, ${prefix} X ${pct(draw)}, ${prefix} 2 ${pct(away)}`}>
        {parts.map(p => (
          <span key={p.key} className={`result-seg ${p.className}`} style={{ flexGrow: p.value }}>
            {p.value >= 12 && `${prefix} ${p.key} ${pct(p.value)}`}
          </span>
        ))}
      </div>
      <p className="result-legend" aria-hidden="true">
        {parts.map(p => (
          <span key={p.key} className="legend-item">
            <i className={`legend-dot ${p.className}`} />
            {p.name} <strong>{pct(p.value)}</strong>
          </span>
        ))}
      </p>
    </div>
  )
}

// "1-1 %13 · 1-0 %11 · 2-0 %10"
function LikelyScores({ title, scores }: { title: string; scores: ScoreChance[] }) {
  const { t, pct } = useI18n()

  return (
    <p className="likely" title={t('outcome.likelyHint')}>
      <span className="likely-key">{title}</span>
      {scores.map(s => (
        <span key={`${s.home}-${s.away}`} className="likely-score"><strong>{s.home}-{s.away}</strong>{pct(s.percent)}</span>
      ))}
    </p>
  )
}

/*
 * İkinci yarı analizi. Devre arasında bir kez üretilir (sonra değişmez; kullanıcı ya da otomatik iş üretebilir):
 * - Üretildiyse: son güncelleme, ilk yarı istatistikleri, 2Y gol, güncel maç sonucu, sonraki gol, korner ve kart.
 * - Devre arasındaysa ve yoksa: "oluştur" düğmesi. İlk yarıda: "devre arasında açılır". Sonrasında: "üretilmedi".
 */
function SecondHalf({ match, forecast, onUpdate }: { match: MatchSummary; forecast: ForecastResult; onUpdate?: (f: ForecastResult) => void }) {
  const { t, locale } = useI18n()
  const [state, setState] = useState<{ loading: boolean; error?: string }>({ loading: false })
  const sh = forecast.secondHalf
  const status = match.status

  if (!sh) {
    if (status === '1H')
      return <p className="prematch-note">{t('secondHalf.opensAtHalfTime')}</p>

    if (status !== 'HT')
      return ['2H', 'ET', 'BT', 'P', 'FT', 'AET', 'PEN'].includes(status)
      ? <p className="prematch-note">{t('secondHalf.onlyAtHalfTime')}</p>
      : null

    const create = () => {
      setState({ loading: true })
      createSecondHalf(match.id)
        .then(f => { setState({ loading: false }); onUpdate?.(f) })
        .catch((e: Error) => setState({ loading: false, error: e.message }))
    }

    return (
      <section className="second-half">
        <h3 className="section-title">{t('secondHalf.title')}</h3>
        {state.error && <p className="note note-error">{state.error}</p>}
        <button type="button" className="cache-btn" onClick={create} disabled={state.loading}>
          {state.loading ? t('secondHalf.creating') : t('secondHalf.create')}
        </button>
      </section>
    )
  }

  const time = new Date(sh.generatedAt).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })

  return <SecondHalfCard match={match} sh={sh} time={time} />
}

function SecondHalfCard({ match, sh, time }: { match: MatchSummary; sh: SecondHalfForecast; time: string }) {
  const { t, pct, loc, locale } = useI18n()
  const num = (n: number, digits = 1) => n.toLocaleString(locale, { minimumFractionDigits: digits, maximumFractionDigits: digits })
  const line = (n: number) => n.toLocaleString(locale, { minimumFractionDigits: 1, maximumFractionDigits: 1 })
  const summary = loc(sh.summary)

  return (
    <section className="second-half outcomes">
      <h3 className="section-title">{t('secondHalf.title')}</h3>
      <p className="prematch-note">{t('secondHalf.updated', { time, score: `${sh.halftimeHome}-${sh.halftimeAway}` })}</p>
      {summary && <p className="summary">{summary}</p>}
      {sh.firstHalf && <FirstHalfStats home={sh.firstHalf.home} away={sh.firstHalf.away} />}

      <div className="likely-block">
        <p className="result-title">{t('secondHalf.goals')}</p>
        <p className="likely">
          <span className="likely-key">{t('secondHalf.expected')}</span>
          <span>{match.homeTeam} <strong>{num(sh.expectedHomeGoals, 2)}</strong> – <strong>{num(sh.expectedAwayGoals, 2)}</strong> {match.awayTeam}</span>
        </p>
        <p className="likely">
          <span className="likely-key">{t('secondHalf.goalYes')}</span><strong>{pct(sh.goalYes)}</strong>
          <span className="likely-key sh-gap">{t('secondHalf.over15')}</span><strong>{pct(sh.over15)}</strong>
        </p>
      </div>

      <ResultBar title={t('secondHalf.final')} prefix={t('outcome.fullTimeShort')} home={sh.finalHome} draw={sh.finalDraw} away={sh.finalAway} />
      <div className="likely-block">
        <LikelyScores title={t('secondHalf.likely')} scores={sh.likelyFinalScores} />
        <p className="likely">
          <span className="likely-key">{t('secondHalf.nextGoal')}</span>
          <span>{match.homeTeam} <strong>{pct(sh.nextGoalHome)}</strong></span>
          <span>{t('secondHalf.noMoreGoals')} <strong>{pct(sh.noMoreGoals)}</strong></span>
          <span>{match.awayTeam} <strong>{pct(sh.nextGoalAway)}</strong></span>
        </p>
      </div>
      <p className="btts">{t('secondHalf.btts')} <strong>{pct(sh.bothTeamsScore)}</strong></p>

      <div className="likely-block">
        <p className="result-title">{t('secondHalf.cornersCards')}</p>
        <p className="likely">
          <span className="likely-key">{t('secondHalf.corners', { line: line(sh.cornersLine) })}</span>
          <strong>{pct(sh.cornersOver)}</strong>
          <span className="sh-muted">({t('secondHalf.expectedValue', { value: num(sh.expectedCorners) })})</span>
        </p>
        <p className="likely">
          <span className="likely-key">{t('secondHalf.cards', { line: line(sh.yellowCardsLine) })}</span>
          <strong>{pct(sh.yellowCardsOver)}</strong>
          <span className="sh-muted">({t('secondHalf.expectedValue', { value: num(sh.expectedYellowCards) })})</span>
        </p>
      </div>
    </section>
  )
}

// İlk yarı istatistikleri, tek satırda "Şut 11-3 · İsabetli 5-1 · Topa sahip olma %62-38 · Korner 6-1 · xG 1,43-0,21".
function FirstHalfStats({ home, away }: { home: TeamMatchStats; away: TeamMatchStats }) {
  const { t, locale } = useI18n()
  const xg = (n: number) => n.toLocaleString(locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 })
  const rows: [string, string][] = []
  const add = (key: Parameters<typeof t>[0], h: number | null, a: number | null, f: (n: number) => string = String) => {
    if (h != null && a != null)
      rows.push([t(key), `${f(h)}-${f(a)}`])
  }
  add('secondHalf.stat.shots', home.shots, away.shots)
  add('secondHalf.stat.onTarget', home.shotsOnTarget, away.shotsOnTarget)
  add('secondHalf.stat.possession', home.possession, away.possession, n => `%${n}`)
  add('secondHalf.stat.corners', home.corners, away.corners)
  add('secondHalf.stat.xg', home.expectedGoals, away.expectedGoals, xg)
  if (rows.length === 0)
    return null

  return (
    <p className="likely sh-stats">
      <span className="likely-key">{t('secondHalf.firstHalf')}</span>
      {rows.map(([k, v]) => <span key={k}>{k} <strong>{v}</strong></span>)}
    </p>
  )
}

// Evet / hayır olasılığı: yüksek olan taraf kalın (eşitlikte "evet"). Angular karşılığı: forecast-panel.html #yesNo.
function YesNo({ yes, yesLabel, noLabel }: { yes: number; yesLabel: string; noLabel: string }) {
  const { pct } = useI18n()
  const yesText = `${yesLabel} ${pct(yes)}`
  const noText = `${noLabel} ${pct(100 - yes)}`

  return yes >= 50
    ? <><strong>{yesText}</strong> · {noText}</>
    : <>{yesText} · <strong>{noText}</strong></>
}

/*
 * Bir devrenin sonucu: 1 / X / 2 kutuları (en olası vurgulu), sağ üstte öne çıkan kartla aynı skor (en olası sonuçla uyumlu), altta diğer olası skorlar.
 */
function ResultCard({ title, f, values, scores }: { title: string; f: ForecastResult; values: { home: number; draw: number; away: number }; scores?: ScoreChance[] | null }) {
  const { t, pct } = useI18n()
  const fav = favouriteOutcome(values)
  const { main, top, rest, note } = resultScores(f, values, scores, t, pct)

  return (
    <div className="result-card">
      <div className="result-card-head">
        <h4>{title}</h4>
        {main && <span title={t('outcome.likelyHint')}>{t(top ? 'summary.likely' : 'summary.likelyScore', { score: `${main.home}-${main.away}` })} · {pct(main.percent)}</span>}
      </div>
      <dl className="result-boxes">
        {([['home', f.match.homeTeam], ['draw', t('outcome.draw')], ['away', f.match.awayTeam]] as const).map(([key, name]) => (
          <div key={key} className={fav === key ? 'is-fav' : undefined}><dt title={name}>{name}</dt><dd>{pct(values[key])}</dd></div>
        ))}
      </dl>
      {rest.length > 0 && (
        <p className="result-scores" title={t('outcome.likelyHint')}>
          {t('outcome.otherScores')}: {rest.map(s => <span key={`${s.home}-${s.away}`} className="likely-score"><strong>{s.home}-{s.away}</strong>{pct(s.percent)}</span>)}
        </p>
      )}
      {note && <p className="result-note">{note}</p>}
    </div>
  )
}

function Outcomes({ f }: { f: ForecastResult }) {
  const { t, pct, locale } = useI18n()
  const o: OutcomeProbabilities = f.outcomes
  const xg = expectedGoals(f.stats)
  const num = (n: number) => n.toLocaleString(locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 })

  return (
    <section className="outcomes" data-section="outcomes">
      <h3 className="section-title">{t('nav.outcomes')}</h3>
      {/* Zaman sırasıyla: önce ilk yarı, sonra maç sonucu */}
      <div className="result-cards">
        {o.firstHalfHome != null && o.firstHalfDraw != null && o.firstHalfAway != null && (
          <ResultCard title={t('outcome.firstHalf')} f={f} values={{ home: o.firstHalfHome, draw: o.firstHalfDraw, away: o.firstHalfAway }} scores={o.likelyFirstHalfScores} />
        )}
        <ResultCard title={t('outcome.fullTime')} f={f} values={o} scores={o.likelyScores} />
        {o.qualifyHome != null && o.qualifyAway != null && (
          <div className="result-card">
            <div className="result-card-head">
              <h4>{t(f.match.round === 'Final' ? 'outcome.trophy' : 'outcome.qualify')}</h4>
              <span>{t('outcome.qualifyHint')}</span>
            </div>
            <dl className="result-boxes is-two">
              <div className={o.qualifyHome >= o.qualifyAway ? 'is-fav' : undefined}><dt title={f.match.homeTeam}>{f.match.homeTeam}</dt><dd>{pct(o.qualifyHome)}</dd></div>
              <div className={o.qualifyAway > o.qualifyHome ? 'is-fav' : undefined}><dt title={f.match.awayTeam}>{f.match.awayTeam}</dt><dd>{pct(o.qualifyAway)}</dd></div>
            </dl>
          </div>
        )}
      </div>
      <div className="outcome-facts">
        {xg && (
          <p className="btts" title={t('outcome.xgHint')}>
            {t('outcome.xg')}: {f.match.homeTeam} <strong>{num(xg.home)}</strong> – <strong>{num(xg.away)}</strong> {f.match.awayTeam}
          </p>
        )}
        <p className="btts">
          {t('outcome.btts')} <YesNo yes={o.bttsYes} yesLabel={t('outcome.yes')} noLabel={t('outcome.no')} />
        </p>
        {o.penaltyYes != null && (
          <p className="btts">
            {t('outcome.penalty')} <YesNo yes={o.penaltyYes} yesLabel={t('outcome.penaltyYes')} noLabel={t('outcome.penaltyNo')} />
          </p>
        )}
      </div>
    </section>
  )
}

/*
 * Piyasa karşılaştırması: model, bahis piyasası ve harman olasılıkları. API bu alanı misafir dışında herkese gönderir (misafire yalnızca forecast.market yetkisiyle); alan yoksa bölüm hiç çıkmaz. Tahmin listesini değiştirmez.
 */
function Market({ m, officialLineups }: { m: MarketComparison; officialLineups: boolean }) {
  const { t, pct, locale } = useI18n()
  const odd = (n: number) => n.toLocaleString(locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 })
  // Oran hareketi yalnızca resmi 11 açıklandıktan (tahmin yenilendikten) sonra, ilk orandan değişen satırlar için gösterilir.
  const moves = officialLineups ? m.movement ?? [] : []
  const move = (key: string) => moves.find(x => x.key === key)

  return (
    <section className="market">
      <h3 className="section-title">
        {t('market.title')}
      </h3>
      <p className="absences-note">{t('market.note')}</p>
      <div className="stats-scroll">
        <table className="stats-table">
          <thead>
            <tr>
              <th scope="col">{t('market.option')}</th>
              <th scope="col" className="num">{t('market.model')}</th>
              <th scope="col" className="num">{t('market.market')}</th>
              <th scope="col" className="num">{t('market.odd')}</th>
              {moves.length > 0 && <th scope="col" className="num" title={t('market.movementHint', { time: new Date(moves[0].fromAt).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' }) })}>{t('market.movement')}</th>}
              <th scope="col" className="num">{t('market.blended')}</th>
            </tr>
          </thead>
          <tbody>
            {m.lines.map(l => (
              <tr key={l.key}>
                <th scope="row">
                  {t(MARKET_LABEL[l.key])}
                  {isDivergent(l) && (
                    <span className="absence-tag market-divergent" title={t('market.divergentHint', { n: MARKET_DIVERGENCE })}>
                      {t('market.divergent')}
                    </span>
                  )}
                </th>
                <td className="num">{pct(l.model)}</td>
                <td className="num">{pct(l.market)}</td>
                <td className="num">{odd(l.averageOdd)}</td>
                {moves.length > 0 && (
                  <td className={`num odds-move${move(l.key) ? (move(l.key)!.to < move(l.key)!.from ? ' is-down' : ' is-up') : ''}`}>
                    {move(l.key) ? `${odd(move(l.key)!.from)} => ${odd(move(l.key)!.to)} ${move(l.key)!.to < move(l.key)!.from ? '▼' : '▲'}` : '–'}
                  </td>
                )}
                <td className="num"><strong>{pct(l.blended)}</strong></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <p className="stats-note">{t('market.source', { n: m.bookmakers, w: m.marketWeightPercent })}</p>
    </section>
  )
}

/*
 * Maç bağlamı: iki sütunlu tablo (ev sahibi solda); satırlarda lig sırası, form (rozetin ipucunda maç), saha ve gol ortalamaları, kadro değeri, dinlenme. Altında iki takımın değeri biliniyorsa kadro değeri çubuğu. API-Football ve statik kadro değeri listesinden gelir; yalnızca bulunan bilgiler gösterilir, hiç bilgi yoksa bölüm çıkmaz. Angular karşılığı: forecast-panel.html (match-context).
 */
function MatchContext({ match, report }: { match: MatchSummary; report: AbsenceReport }) {
  const { t, locale, pct } = useI18n()
  const teams = teamContexts(report, match)
  if (teams.length === 0)
    return null

  const home = teams.find(c => c.home)
  const away = teams.find(c => !c.home)
  const rows = contextRows(home, away, t, locale)
  const squad = squadShare(home, away)
  const hasForm = teams.some(c => c.form.length > 0)
  const hasRest = teams.some(c => c.restDays !== null)
  const cell = (c: ContextCell | null, better: boolean) => (c
    ? <td className={better ? 'is-better' : undefined}>{c.text}{c.sub && <span className="context-sub">{c.sub}</span>}</td>
    : <td className="context-muted">–</td>)
  const rest = (c: TeamContext | undefined) => (c?.restDays != null
    ? <td>
        {t('context.days', { n: c.restDays })}
        {c.congested && <> <span className="absence-tag referee-strict" title={t('context.congestedHint')}>{t('context.congested')}</span></>}
        {previousMatchText(c, t) && <span className="context-sub">{previousMatchText(c, t)}</span>}
      </td>
    : <td className="context-muted">–</td>)

  return (
    <section className="match-context" data-section="context">
      <h3 className="section-title">{t('context.title')}</h3>
      <div className="context-card">
        <table className="context-table">
          <thead>
            <tr><th scope="col"><span className="sr-only">{t('context.title')}</span></th><th scope="col">{match.homeTeam}</th><th scope="col">{match.awayTeam}</th></tr>
          </thead>
          <tbody>
            {rows.filter(r => r.key === 'context.row.position').map(r => (
              <tr key={r.key}><th scope="row">{t(r.key)}</th>{cell(r.home, r.better === 'home')}{cell(r.away, r.better === 'away')}</tr>
            ))}
            {hasForm && (
              <tr>
                <th scope="row" title={t('context.formHint')}>{t('context.form')}</th>
                {[home, away].map((c, i) => <td key={i}>{c?.form.length ? <FormBadges c={c} /> : <span className="context-muted">–</span>}</td>)}
              </tr>
            )}
            {rows.filter(r => r.key !== 'context.row.position' && r.key !== 'context.row.next').map(r => (
              <tr key={r.key}><th scope="row">{t(r.key)}</th>{cell(r.home, r.better === 'home')}{cell(r.away, r.better === 'away')}</tr>
            ))}
            {hasRest && <tr><th scope="row">{t('context.rest')}</th>{rest(home)}{rest(away)}</tr>}
            {rows.filter(r => r.key === 'context.row.next').map(r => (
              <tr key={r.key}><th scope="row">{t(r.key)}</th>{cell(r.home, r.better === 'home')}{cell(r.away, r.better === 'away')}</tr>
            ))}
          </tbody>
        </table>
        {squad && home && away && (
          <div className="squad-bar">
            <div className="squad-bar-legend">
              <span><strong>{home.team}</strong> {squadValueText(home.squadValue!, locale)}</span>
              <span>{squadValueText(away.squadValue!, locale)} <strong>{away.team}</strong></span>
            </div>
            <div className="squad-bar-track" role="img" aria-label={`${t('context.row.squad')}: ${home.team} ${squadValueText(home.squadValue!, locale)}, ${away.team} ${squadValueText(away.squadValue!, locale)}`}>
              <span className="squad-bar-home" style={{ flexGrow: squad.homeShare }} />
              <span className="squad-bar-away" style={{ flexGrow: 100 - squad.homeShare }} />
            </div>
            {squad.diff > 0 && <p className="squad-bar-note">{t('context.squadDiff', { team: squad.richer, p: pct(squad.diff) })}</p>}
          </div>
        )}
      </div>
    </section>
  )
}

/*
 * Form rozetleri (en eski solda); her rozet odaklanabilir, üzerine gelince ya da dokununca ipucunda maçın rakibi, skoru, tarihi, sahası ve turnuvası (formTip). Maç bilgisi yoksa yalnızca sonucun adı.
 */
function FormBadges({ c }: { c: TeamContext }) {
  const { t, locale } = useI18n()

  return (
    <span className="form-results">
      {c.form.map((r, i) => {
        const tip = formTip(r, c.recent[i], t, locale)

        return <span key={i} className={`form-result is-${r}`} data-tip={tip} aria-label={tip} tabIndex={0}>{t(FORM_LABEL[r])}</span>
      })}
    </span>
  )
}

// Hakem ve kart eğilimi (maç günü aramasından). Yalnızca bulunan bilgiler gösterilir; hakem bulunamadıysa bölüm hiç çıkmaz.
// Altında hakemin bu sezonki maçlarının türe göre tablosu (API-Football; RefereeRecord).
function Referee({ referee, country, matchId }: { referee: RefereeInfo; country?: string | null; matchId: number }) {
  const { t, loc, locale } = useI18n()
  const stats = refereeStats(referee)
  const num = (n: number) => n.toLocaleString(locale, { maximumFractionDigits: 2 })
  const style = referee.style ? loc(referee.style) : ''

  return (
    <section className="referee" data-section="referee">
      <h3 className="section-title">{t('referee.title')}</h3>
      <div className="referee-card">
        <div className="referee-head">
          {referee.photo ? (
            <a className="referee-photo" href={referee.photoSource ?? referee.photo} target="_blank" rel="noopener noreferrer"
              title={t('referee.photoCredit')}>
              <span className="absence-photo referee-avatar" aria-hidden="true">
                {playerInitials(referee.name)}
                <img src={referee.photo} alt="" loading="lazy" onError={e => { e.currentTarget.hidden = true }} />
              </span>
            </a>
          ) : (
            <span className="absence-photo referee-avatar" aria-hidden="true">{playerInitials(referee.name)}</span>
          )}
          <span className="referee-name">{referee.name}</span>
          {country && (
            <span className="referee-country" title={countryLabel(country)}>
              <img className="referee-flag" src={flagUrl(country)} alt="" loading="lazy" />({countryLabel(country)})
            </span>
          )}
          {referee.strictness && (
            <span className={`absence-tag ${STRICTNESS_CLASS[referee.strictness]}`} title={t('referee.strictnessHint')}>
              {t(STRICTNESS_LABEL[referee.strictness])}
            </span>
          )}
        </div>
        {stats.length > 0 && (
          <p className="referee-stats">
            {t('referee.perMatch')}:{' '}
            {stats.map((s, i) => (
              <Fragment key={s.label}>
                {i > 0 && <span className="referee-sep" aria-hidden="true">·</span>}
                {t(s.label, { n: num(s.value) })}
              </Fragment>
            ))}
            {referee.matches !== null && <> <span className="referee-matches">{t('referee.matches', { n: referee.matches })}</span></>}
          </p>
        )}
        {style && <p className="referee-style">{style}</p>}
        {(referee.var || referee.avar) && (
          <p className="referee-var">
            {referee.var && <><span className="referee-var-key">{t('referee.var')}</span><strong>{referee.var}</strong></>}
            {referee.var && referee.avar && <span className="referee-sep" aria-hidden="true"> · </span>}
            {referee.avar && <span className="referee-matches"><span className="referee-var-key">{t('referee.avar')}</span>{referee.avar}</span>}
          </p>
        )}
        <RefereeRecord matchId={matchId} summary={stats.length === 0 && !style} />
      </div>
    </section>
  )
}

/*
 * Bir takımın eksik ya da şüpheli oyuncuları: fotoğraf | ad, mevki, kilit oyuncu etiketi (★ en golcü / kilit) ve altında neden | durum etiketi (sağda).
 */
function AbsenceList({ list }: { list: Absence[] }) {
  const { t, loc } = useI18n()

  return (
    <ul className="absence-list">
      {list.map(a => {
        const key = absenceKeyLabel(a, t)

        return (
          <li key={a.player}>
            <PlayerPhoto name={a.player} playerId={a.playerId} initials={a.initials} photo={a.photo} />
            <span className="absence-main">
              <span className="absence-name">
                <span>{a.player}</span>
                {a.position && (
                  <span className="absence-pos"
                    title={[t(POSITION_NAME[a.position]), a.number !== null ? t('absences.number', { n: a.number }) : ''].filter(Boolean).join(' · ')}>
                    {t(POSITION_LABEL[a.position])}
                  </span>
                )}
                {key && <span className="absence-key">★ {key}</span>}
              </span>
              {loc(a.reason) && <span className="absence-reason">{loc(a.reason)}</span>}
            </span>
            <span className={`absence-tag absence-${a.kind}`}>{t(ABSENCE_LABEL[a.kind])}</span>
          </li>
        )
      })}
    </ul>
  )
}

// Modelin dikkate aldığı eksik oyuncular: maç günü resmi açıklamalardan; maç gününden önce şu ana kadar açıklananlar ("maç günü yeniden kontrol edilecek" notuyla). Ön bilgi kapalıysa "maç günü netleşir".
// officialAt: maç öncesi resmi 11'le yenilenme anı (officialLineupUpdate); tarama saatinin yanında gösterilir.
function Absences({ match, report, officialAt }: { match: MatchSummary; report: AbsenceReport; officialAt?: string | null }) {
  const { t, locale } = useI18n()
  // Telefonda tek takım görünür (sekme); genişte iki takım yan yana, sekmeler gizli.
  const [active, setActive] = useState(0)
  const groups = groupAbsences(match, report.players, report.form)
  // Telefonda sola / sağa kaydırınca diğer takım; uçta hareket bölüm geçişine kalır.
  const swipe = useSwipe<HTMLElement>(dir => {
    const next = matchMedia(TEAM_TABS_QUERY).matches ? swipeTeam(active, groups.length, dir) : null
    if (next !== null)
      setActive(next)

    return next !== null
  })
  const counts = (list: Absence[]) => {
    const out = list.filter(a => a.kind !== 'doubtful').length
    const doubtful = list.length - out

    return [out > 0 ? t('absences.countOut', { n: out }) : null, doubtful > 0 ? t('absences.countDoubtful', { n: doubtful }) : null].filter(Boolean).join(' · ')
  }

  return (
    <section className="absences" data-section="absences" ref={swipe}>
      <h3 className="section-title">{t('absences.title')}</h3>
      {report.state === 'Preliminary' && <p className="absences-note">{t('absences.preliminary')}</p>}
      {report.state === 'Pending' ? <p className="absences-none">{t('absences.pending')}</p>
        : !hasAbsenceList(report) ? <p className="absences-none">{t('absences.unavailable')}</p>
        : report.players.length === 0 ? <p className="absences-none">{t('absences.none')}</p>
        : (
          <>
            <TeamTabs teams={groups.map(g => ({ name: g.team, badge: g.absences.length || null }))} active={active} onChange={setActive} label={t('absences.teamTabs')} />
            <div className="absences-grid">
              {groups.map((g, i) => {
                const out = g.absences.filter(a => a.kind !== 'doubtful')
                const doubtful = g.absences.filter(a => a.kind === 'doubtful')

                return (
                  <div key={g.team} className={`absences-team${i === active ? '' : ' is-inactive'}`}>
                    <h4>{g.team}{g.absences.length > 0 && <span className="absences-count">{counts(g.absences)}</span>}</h4>
                    {g.absences.length === 0 ? <p className="absences-none">{t('absences.teamNone')}</p> : (
                      <>
                        {out.length > 0 && <AbsenceList list={out} />}
                        {doubtful.length > 0 && (
                          <>
                            <p className="absences-sub">{t('absences.doubtful')}</p>
                            <AbsenceList list={doubtful} />
                          </>
                        )}
                      </>
                    )}
                  </div>
                )
              })}
            </div>
          </>
        )}
      {hasAbsenceList(report) && (
        <p className="absences-meta">
          {officialAt && <strong className="absences-updated">{t('absences.officialUpdated', { time: stampTime(officialAt, locale) })}</strong>}
          {officialAt && report.checkedAt && ' · '}
          {report.checkedAt && t(officialAt ? 'absences.firstScan' : 'absences.checkedAt', { time: stampTime(report.checkedAt, locale) })}
          {report.sources.length > 0 && (
            <>
              {report.checkedAt && ' · '}
              {t('absences.sources')}:{' '}
              {report.sources.map((src, i) => (
                <Fragment key={src.url}>
                  {i > 0 && ', '}
                  <a href={src.url} target="_blank" rel="noopener noreferrer">{sourceLabel(src)}</a>
                </Fragment>
              ))}
            </>
          )}
        </p>
      )}
    </section>
  )
}

/*
 * İlk 11: takım başına resmi 11 (API-Football, maçtan ~30 dk önce) ya da yoksa basının muhtemel 11'i. Oyuncu fotoğrafı, numarası ve mevkisi kadrodan; eşleşmeyen oyuncuda baş harfler. Hiç 11 yoksa bölüm çıkmaz.
 */
// Maç başlığının altında maç sonucu olasılıkları (1-X-2); bitmiş maçta gösterilmez.
function HeadOutcomes({ f }: { f: ForecastResult }) {
  const { t, pct } = useI18n()
  const { home, draw, away } = f.outcomes
  const fav = favouriteOutcome(f.outcomes)

  return (
    <div className="fixture-outcomes" role="group" aria-label={t('outcome.fullTime')}>
      <span className="home-bar" aria-hidden="true">
        <span className="home-bar-home" style={{ width: `${home}%` }} />
        <span className="home-bar-draw" style={{ width: `${draw}%` }} />
        <span className="home-bar-away" style={{ width: `${away}%` }} />
      </span>
      {([['home', f.match.homeTeam, home], ['draw', t('outcome.draw'), draw], ['away', f.match.awayTeam, away]] as const).map(([key, name, value]) => (
        <span key={key} className={`fixture-outcome${fav === key ? ' is-fav' : ''}`}><span title={name}>{name}</span> <b>{pct(value)}</b></span>
      ))}
    </div>
  )
}

function Lineups({ lineups, started }: { lineups: LineupView[]; started: boolean }) {
  const { t } = useI18n()
  const shared = sharedPitch(lineups)
  // Tek saha kurulamazsa takım başına kart: telefonda tek takımın 11'i (sekme, sola / sağa kaydırma), genişte iki takım yan yana.
  const [active, setActive] = useState(0)
  const swipe = useSwipe<HTMLElement>(dir => {
    const next = !shared && matchMedia(TEAM_TABS_QUERY).matches ? swipeTeam(active, lineups.length, dir) : null
    if (next !== null)
      setActive(next)

    return next !== null
  })

  // İki takımın da 11'i yoksa boş takım kutuları yerine tek bilgi kutusu.
  if (lineups.every(l => l.kind === null))
    return (
      <section className="absences lineups" data-section="lineups">
        <h3 className="section-title">{t('lineups.title')}</h3>
        <div className="lineups-empty">
          <span className="lineups-empty-icon" aria-hidden="true">11</span>
          <p>
            <strong>{t(started ? 'lineups.missing' : 'lineups.noneTitle')}</strong>
            {!started && <small>{t('lineups.none')}</small>}
          </p>
        </div>
      </section>
    )

  return (
    <section className="absences lineups" data-section="lineups" ref={swipe}>
      <h3 className="section-title">{t('lineups.title')}</h3>
      {lineups.some(l => l.kind === 'Probable') && <p className="absences-note">{t(started ? 'lineups.probableStarted' : 'lineups.probableNote')}</p>}
      {hasRatings(lineups) && <p className="absences-note">{t('lineups.ratingNote')}</p>}
      {shared ? <SharedPitch sides={shared} /> : <LineupCards lineups={lineups} active={active} onChange={setActive} />}
    </section>
  )
}

/*
 * İki takım tek sahada: ev sahibi solda (dar kartta üstte), deplasman karşısında; altında iki takımın yedekleri.
 * Dairede oyuncunun fotoğrafı ve köşesinde forma numarası (fotoğraf yoksa numara, o da yoksa baş harfler), sol üstünde sezon ortalama puanı, altında soyadı; tıklanınca oyuncunun Transfermarkt sayfası. Angular karşılığı: forecast-panel.html (shared-lineups).
 */
function SharedPitch({ sides }: { sides: SharedSide[] }) {
  const { t, locale } = useI18n()
  const side = (i: number) => (i === 1 ? ' is-away' : '')

  return (
    <div className="shared-lineups">
      <div className="shared-heads">
        {sides.map(({ view }, i) => (
          <div key={view.team} className={`shared-head${side(i)}`}>
            <h4>{view.team}</h4>
            <span className="lineup-formation">{view.formation}</span>
            <span className={`absence-tag ${view.kind === 'Official' ? 'lineup-official' : 'absence-doubtful'}`}>
              {t(view.kind === 'Official' ? 'lineups.official' : 'lineups.probable')}
            </span>
          </div>
        ))}
      </div>
      <div className="shared-pitch">
        {sides.map(({ view, rows }, i) => (
          <div key={view.team} className={`shared-side${side(i)}`}>
            {rows.map((row, k) => (
              <div key={k} className="shared-row">
                {row.map(p => (
                  <a key={p.name} className="shared-player" href={transfermarktUrl('player', p.playerId, p.name, locale)} target="_blank" rel="noopener noreferrer"
                    title={p.position ? `${p.name} · ${t(POSITION_NAME[p.position])}` : p.name} aria-label={t('links.transfermarkt', { name: p.name })}>
                    <span className="shared-face">
                      <span className="shared-number">{p.number ?? p.initials}</span>
                      {p.photo && <img src={p.photo} alt="" loading="lazy" referrerPolicy="no-referrer" onError={e => { e.currentTarget.hidden = true }} />}
                      {p.photo && p.number !== null && <span className="shared-badge" aria-hidden="true">{p.number}</span>}
                      <SeasonRating rating={p.rating} />
                    </span>
                    <span className="shared-name">{lastName(p.name)}</span>
                  </a>
                ))}
              </div>
            ))}
          </div>
        ))}
      </div>
      {sides.some(({ view }) => view.substitutes.length > 0) && (
        <div className="shared-bench">
          <h4 className="lineup-bench-title">{t(sides.some(({ view }) => view.kind === 'Official') ? 'lineups.bench' : 'lineups.probableBench')}</h4>
          {sides.map(({ view }, i) => <BenchList key={view.team} view={view} className={side(i)} />)}
        </div>
      )}
    </div>
  )
}

// Oyuncunun sezon ortalama puanı; bilinmiyorsa hiçbir şey.
function SeasonRating({ rating }: { rating: number | null }) {
  const { t } = useI18n()

  return rating === null ? null
    : <span className={`rating-badge is-${ratingTone(rating)}`} title={t('lineups.rating', { rating: ratingText(rating) })}>{ratingText(rating)}</span>
}

// Yedekler: numara, ad, mevki ve sezon ortalama puanı.
function BenchList({ view, className = '' }: { view: LineupView; className?: string }) {
  const { t } = useI18n()

  return (
    <ul className={`lineup-bench-list${className}`} aria-label={view.team}>
      {view.substitutes.map(p => (
        <li key={p.name}>
          <span className="lineup-number">{p.number ?? ''}</span>
          <span title={p.name}>{p.name}</span>
          {p.position && (
            <span className="absence-pos" title={t(POSITION_NAME[p.position])}>{t(POSITION_LABEL[p.position])}</span>
          )}
          <SeasonRating rating={p.rating} />
        </li>
      ))}
    </ul>
  )
}

// Takım başına kart: takımlardan birinin 11'i yoksa ya da dizilişi bilinmiyorsa.
function LineupCards({ lineups, active, onChange }: { lineups: LineupView[]; active: number; onChange: (team: number) => void }) {
  const { t } = useI18n()

  return (
    <>
      <TeamTabs teams={lineups.map(l => ({ name: l.team, badge: l.formation }))} active={active} onChange={onChange} label={t('absences.teamTabs')} />
      <div className="absences-grid">
        {lineups.map((l, i) => (
          <div key={l.team} className={`absences-team${i === active ? '' : ' is-inactive'}`}>
            <div className="lineup-head">
              <h4>{l.team}</h4>
              {l.formation && <span className="lineup-formation">{l.formation}</span>}
              {l.kind && (
                <span className={`absence-tag ${l.kind === 'Official' ? 'lineup-official' : 'absence-doubtful'}`}>
                  {t(l.kind === 'Official' ? 'lineups.official' : 'lineups.probable')}
                </span>
              )}
            </div>
            {l.kind === null && <p className="absences-none">{t('lineups.teamNone')}</p>}
            {pitchRows(l.formation, l.players) ? (
              // Saha görünümü: kaleci üstte, hatlar dizilişe göre (Maçkolik tarzı)
              <div className="pitch">
                {pitchRows(l.formation, l.players)!.map((row, i) => (
                  <div key={i} className="pitch-row">
                    {row.map(p => (
                      <div key={p.name} className="pitch-player" title={p.position ? `${p.name} · ${t(POSITION_NAME[p.position])}` : p.name}>
                        <PlayerPhoto name={p.name} playerId={p.playerId} initials={p.initials} photo={p.photo} />
                        <span className="pitch-label">
                          {p.number !== null && <span className="pitch-number">{p.number}</span>}
                          <SeasonRating rating={p.rating} />
                          <span>{shortName(p.name)}</span>
                        </span>
                      </div>
                    ))}
                  </div>
                ))}
              </div>
            ) : l.players.length > 0 && (
            <ol className="lineup-list">
              {l.players.map(p => (
                <li key={p.name}>
                  <span className="lineup-number">{p.number ?? ''}</span>
                  <PlayerPhoto name={p.name} playerId={p.playerId} initials={p.initials} photo={p.photo} />
                  <span>{p.name}</span>
                  {p.position && (
                    <span className="absence-pos" title={t(POSITION_NAME[p.position])}>{t(POSITION_LABEL[p.position])}</span>
                  )}
                  <SeasonRating rating={p.rating} />
                </li>
              ))}
            </ol>
            )}
            {l.substitutes.length > 0 && (
              // Resmi maç kadrosunun yedekleri (kadroda 11 + yedek olmayan oyuncu oynamaz); muhtemel 11'de son maçlardan muhtemel yedekler.
              <div className="lineup-bench">
                <h4 className="lineup-bench-title">{t(l.kind === 'Official' ? 'lineups.bench' : 'lineups.probableBench')}</h4>
                <BenchList view={l} />
              </div>
            )}
          </div>
        ))}
      </div>
    </>
  )
}

// Oyuncu fotoğrafı (yoksa baş harfler); tıklanınca oyuncunun Transfermarkt sayfası yeni sekmede açılır.
function PlayerPhoto({ name, playerId, initials, photo }: { name: string; playerId: number | null; initials: string; photo: string | null }) {
  const { t, locale } = useI18n()
  const label = t('links.transfermarkt', { name })

  return (
    <a className="tm-link" href={transfermarktUrl('player', playerId, name, locale)} target="_blank" rel="noopener noreferrer" title={label} aria-label={label}>
      <span className="absence-photo" aria-hidden="true">
        {initials}
        {photo && <img src={photo} alt="" loading="lazy" referrerPolicy="no-referrer" onError={e => { e.currentTarget.hidden = true }} />}
      </span>
    </a>
  )
}

// Sabit başlıktaki küçük logo: baş harfler, üstünde logo (yüklenemezse gizlenir).
function StickyLogo({ name, teamId }: { name: string; teamId?: number | null }) {
  const logo = teamLogo(teamId)

  return (
    <span className="fixture-sticky-logo">
      {playerInitials(name)}
      {logo && <img src={logo} alt="" loading="lazy" referrerPolicy="no-referrer" onError={e => { e.currentTarget.hidden = true }} />}
    </span>
  )
}

/*
 * Başlıktaki takım sütunu: logo (yoksa baş harfler) + lig sırası rozeti, takım adı, teknik direktör ve son 5 maç.
 * Standart boy (CSS .fixture-team-name / .fixture-coach): takım adına her zaman iki satır, hocaya tek satır ayrılır; uzun ad "…" ile kısalır, tamamı ipucunda. İki sütunun satırları böylece hizalı kalır.
 * Sıra ve form eksik oyuncu aramasından gelir; tahmin yüklenmeden önce yalnızca logo ve ad görünür.
 */
function TeamSide({ name, teamId, context, coach, showCoach }: {
  name: string; teamId?: number | null; context?: TeamContext; coach: string | null; showCoach: boolean
}) {
  const { t, locale } = useI18n()
  const logo = teamLogo(teamId)

  return (
    <span className="fixture-side">
      {/* Logo tıklanınca kulübün Transfermarkt sayfası (yeni sekme) */}
      <a className="fixture-logo tm-link" href={transfermarktUrl('team', teamId, name, locale)} target="_blank" rel="noopener noreferrer"
        title={t('links.transfermarkt', { name })} aria-label={t('links.transfermarkt', { name })}>
        <span className="fixture-logo-initials" aria-hidden="true">{playerInitials(name)}</span>
        {logo && <img src={logo} alt="" loading="lazy" referrerPolicy="no-referrer" onError={e => { e.currentTarget.hidden = true }} />}
        {context?.position != null && <span className="fixture-rank" aria-hidden="true">{rankLabel(context.position, locale)}</span>}
      </a>
      <span className="fixture-team-name" title={name}>{name}</span>
      {showCoach && (
        <span className="fixture-coach" title={t('fixture.coachTitle')}>
          {/* Hoca adı Transfermarkt'a gider: elle girilmiş profil varsa o, yoksa ada göre arama (yeni sekme). */}
          {coach
            ? <a className="tm-link" href={transfermarktUrl('coach', null, coach, locale)} target="_blank" rel="noopener noreferrer"
                title={t('links.transfermarkt', { name: coach })}>{coach}</a>
            : <span className="fixture-coach-unknown">{t('fixture.coachUnknown')}</span>}
        </span>
      )}
      {!!context?.form.length && <FormBadges c={context} />}
    </span>
  )
}

/*
 * Öne çıkan tahmin kartının altında, iki sütunu kaplayan küçük kutu; dönem başına bir parça (skor sonuçla uyumlu):
 * "İlk Yarı Beraberlik %44 · En Olası 0-0" / "Maç Sonucu Amed %53 · Muhtemel Skor 0-1".
 */
function PeriodBox({ f }: { f: ForecastResult }) {
  const { t, pct } = useI18n()
  const periods = periodSummaries(f)
  const label = (o: 'home' | 'draw' | 'away') => (o === 'home' ? f.match.homeTeam : o === 'away' ? f.match.awayTeam : t('outcome.draw'))
  if (periods.length === 0)
    return null

  return (
    <div className="highlight-periods">
      {periods.map(p => (
        <div key={p.period} className="highlight-period">
          <span className="highlight-period-key">{t(p.period === 'firstHalf' ? 'highlight.firstHalf' : 'highlight.fullTime')}</span>
          <strong>{label(p.outcome)} {pct(p.percent)}</strong>
          {p.score && <span className="highlight-period-score">{t(p.scoreTop ? 'summary.likely' : 'summary.likelyScore', { score: p.score })}</span>}
        </div>
      ))}
    </div>
  )
}

/*
 * Özetin altında tek kart (paylaşılan alan): solda öne çıkan tahmin (en güçlü seçim, olasılık halkası, muhtemel skor, altında kartın altında ilk yarı / maç sonu kutusu), sağda favorinin gerekçesi ("Juventus neden favori ?") en belirgin 3 bilgi simgeleriyle; Paylaş başlık satırında. Dar ekranda alt alta. Ayrıntılar aşağıda, her zaman açık. Angular karşılığı: forecast-panel.html (highlight).
 */
const RING_R = 30

// İsabet özeti (ana sayfa şeridiyle aynı uç) sayfa başına bir kez okunur; backend 1 saat önbellekte tutar. Hata: rozet yok.
let accuracyRequest: Promise<AccuracySummary | null> | null = null
function useAccuracySummary(): AccuracySummary | null {
  const [summary, setSummary] = useState<AccuracySummary | null>(null)
  useEffect(() => {
    let cancelled = false
    accuracyRequest ??= getAccuracySummary().catch(() => null)
    accuracyRequest.then(s => { if (!cancelled) setSummary(s) })

    return () => { cancelled = true }
  }, [])

  return summary
}

/*
 * Maç öncesi yenilemede (resmi 11'le) tahmin değişti mi: değiştiyse önce / şimdi kartı (favori, muhtemel skor, 1-X-2 kayması), değişmediyse tek satırlık sade not.
 */
function ForecastChange({ f }: { f: ForecastResult }) {
  const { t, pct } = useI18n()
  const card = forecastChangeCard(f, t, pct)
  if (!card)
    return <p className="forecast-unchanged">{forecastChangeText(f, t, pct)}</p>

  return (
    <section className="forecast-change" aria-label={forecastChangeText(f, t, pct) ?? undefined}>
      <h3 className="change-title">{t('forecast.change.title')}</h3>
      <div className="change-sides">
        {([['before', card.before], ['after', card.after]] as const).map(([key, side]) => (
          <div className={`change-side is-${key}`} key={key}>
            <span className="change-when">{t(`forecast.change.${key}`)}</span>
            {side.score && <strong className="change-score">{side.score}</strong>}
            <span className="change-name">{side.name} <b>{side.percent}</b></span>
          </div>
        ))}
      </div>
      <ul className="change-shifts">
        {card.shifts.map(s => (
          <li key={s.key}>
            <b>{s.label}</b> {s.before} {'=>'} {s.after}
            {s.delta !== 0 && <span className={s.delta > 0 ? 'is-up' : 'is-down'}>{s.delta > 0 ? '▲' : '▼'} {Math.abs(s.delta)}</span>}
          </li>
        ))}
      </ul>
    </section>
  )
}

function Highlight({ f }: { f: ForecastResult }) {
  const { t, loc, pct } = useI18n()
  const accuracy = accuracyBadge(useAccuracySummary(), f.predictions[0])
  const reasons = forecastReasons(f)
  const doubts = favoriteDoubts(f)
  const top = f.predictions[0]
  const score = shareScore(f)
  const favorite = reasonsFavorite(f).team
  const reasonsTitle = favorite ? t('reasons.titleTeam', { team: favorite }) : t('reasons.titleDraw')
  if (!top && reasons.length === 0 && !doubts)
    return null

  return (
    <section className={`highlight${top && (reasons.length > 0 || doubts) ? '' : ' is-single'}`} data-section="highlight">
      <div className="highlight-head">
        <p className="highlight-kicker">{top ? t('highlight.title') : reasonsTitle}</p>
        <ShareButton f={f} />
      </div>
      {top && (
        <div className="highlight-top">
          <svg className="highlight-ring" viewBox="0 0 76 76" role="img" aria-label={t('forecast.probabilityAria', { p: pct(top.confidence) })}>
            <circle className="highlight-ring-bg" cx="38" cy="38" r={RING_R} />
            <circle className="highlight-ring-fill" cx="38" cy="38" r={RING_R} strokeDasharray={ringDash(top.confidence, 100, RING_R)} />
            <text x="38" y="43" textAnchor="middle">{pct(top.confidence)}</text>
          </svg>
          <div>
            <p className="highlight-pick">{loc(top.label)}</p>
            {/* Parçalar dar ekranda alt alta (muhtemel skor ayrı satırda), genişte " · " ile yan yana. */}
            <p className="highlight-meta">
              {[score ? t('highlight.score', { score }) : null, f.predictions.length > 1 ? t('highlight.ofN', { n: f.predictions.length }) : null]
                .filter(Boolean).map((part, i) => (
                  <span key={i} className="highlight-meta-part">{i > 0 && <span className="highlight-dot"> · </span>}{part}</span>
                ))}
            </p>
            {accuracy && (
              <p className="highlight-accuracy" title={t('highlight.accuracyHint', { n: accuracy.picks, days: accuracy.days })}>
                ✓ {t(accuracy.kind === 'market' ? 'highlight.accuracyMarket' : 'highlight.accuracyAll', { p: pct(accuracy.rate), days: accuracy.days })}
              </p>
            )}
          </div>
        </div>
      )}
      {(reasons.length > 0 || doubts) && (
        <div className="highlight-reasons">
          {top && <h3 className="section-title">{reasonsTitle}</h3>}
          <ul className="reason-list">
            {reasons.map(r => (
              <li key={r.kind}>
                <span className="reason-icon" aria-hidden="true">
                  <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"><path d={REASON_ICONS[r.kind]} /></svg>
                </span>
                <span>{reasonText(r, t)}</span>
              </li>
            ))}
          </ul>
          {/* Favorinin şüpheli kilit oyuncuları: gerekçe değil, maç günü netleşecek uyarısı. */}
          {doubts && (
            <p className="reason-doubt">
              <span className="reason-icon is-warn" aria-hidden="true">
                <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"><path d="M12 4 2.5 20h19zM12 10v4M12 17.2v.1" /></svg>
              </span>
              <span><strong>{t('reasons.doubtLabel')}:</strong> {favoriteDoubtsText(doubts, t)}</span>
            </p>
          )}
        </div>
      )}
      <PeriodBox f={f} />
    </section>
  )
}

/*
 * En olası tahminler: kapalıyken tek satır (başlık ve "Detaylar için tıklayınız…"), açılınca gol ve diğerleri olarak gruplanmış kartlar (Home.pickGroups).
 * Piyasa verisi varsa (misafir dışında herkes) her tahminin altında piyasa oranı / olasılığı ve modelle farkı (pickMarket).
 */
function Picks({ f }: { f: ForecastResult }) {
  const { t, loc, pct, locale } = useI18n()
  const odd = (n: number) => n.toLocaleString(locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 })
  const anyMarket = f.predictions.some(p => pickMarket(p, f.market))

  return (
    <details className="picks" data-section="picks">
      <summary>
        <h3 className="section-title">{t('forecast.top', { n: f.predictions.length })}</h3>
        <span className="picks-hint">{t('picks.openHint')}</span>
      </summary>
      {pickGroups(f.predictions).map(g => (
        <section key={g.key} className="pick-group">
          <h4>{t(`picks.${g.key}`)}</h4>
          <ul className="pick-cards">
            {g.items.map(p => {
              const m = pickMarket(p, f.market)

              return (
                <li key={`${p.market}-${p.selection}`} className="pick-card">
                  <div className="pick-card-head">
                    <h5>{loc(p.label)}</h5>
                    <strong>{pct(p.confidence)}</strong>
                  </div>
                  <div className="meter" role="img" aria-label={t('forecast.probabilityAria', { p: pct(p.confidence) })}>
                    <span className="meter-fill" style={{ width: `${p.confidence}%` }} />
                  </div>
                  {loc(p.reasoning) && <p className="pick-reason">{loc(p.reasoning)}</p>}
                  {m && (
                    <p className="pick-market">
                      {m.odd != null
                        ? <>{t('market.pickOddLabel')} <strong>{odd(m.odd)}</strong> · {t('market.pickProb', { p: pct(m.market) })}</>
                        : t('market.pickProbOnly', { p: pct(m.market) })}
                      <span className={`pick-market-tag${Math.abs(m.diff) < MARKET_AGREEMENT ? '' : m.diff > 0 ? ' is-up' : ' is-down'}`}>
                        {Math.abs(m.diff) < MARKET_AGREEMENT ? t('market.pickAgree') : t('market.pickDiff', { n: `${m.diff > 0 ? '+' : '−'}${Math.abs(m.diff)}` })}
                      </span>
                    </p>
                  )}
                </li>
              )
            })}
          </ul>
        </section>
      ))}
      {anyMarket && f.market && <p className="stats-note">{t('market.pickNote', { n: f.market.bookmakers })}</p>}
    </details>
  )
}

/*
 * Paylaş (ShareCard): telefonda tahmin görseli, metin ve bağlantı sistemin paylaşım menüsüne verilir (WhatsApp, mesaj…; Web Share API); menü yoksa görsel indirilir, metin ve bağlantı panoya kopyalanır.
 * Metin (Absences.shareText): maç adı, bugün / yarın ve saat, muhtemel maç sonu skoru. Bağlantıyı açanın yetkisini API denetler (misafir yalnızca bugünün maçlarını açar).
 */
function ShareButton({ f }: { f: ForecastResult }) {
  const tools = useI18n()
  const { t } = tools
  const [state, setState] = useState<'busy' | ShareResult | null>(null)
  const share = async () => {
    setState('busy')
    const result = await shareForecast(f, matchUrl(f.match.id), tools).catch(() => null)
    setState(result === 'shared' ? null : result)
    if (result && result !== 'shared')
      setTimeout(() => setState(null), 2500)
  }

  return (
    <button type="button" className="share-btn" onClick={share} disabled={state === 'busy'} title={t('share.shareTitle')}>
      <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
        <circle cx="18" cy="5" r="2.5" /><circle cx="6" cy="12" r="2.5" /><circle cx="18" cy="19" r="2.5" /><path d="m8.2 10.8 7.6-4.4M8.2 13.2l7.6 4.4" />
      </svg>
      <span className="share-btn-text">{t(state === 'busy' ? 'share.preparing' : state === 'saved' ? 'share.imageSaved' : state === 'copied' ? 'share.copied' : 'share.button')}</span>
    </button>
  )
}

// Analiz sürerken (henüz tahmin yokken): tipik sürelere göre ilerleyen adımlar ve tahmin sayfasının iskeleti.
function ForecastLoading() {
  const { t } = useI18n()
  const [start] = useState(() => Date.now())
  const [elapsed, setElapsed] = useState(0)
  useEffect(() => {
    const timer = window.setInterval(() => setElapsed(Date.now() - start), 1000)

    return () => window.clearInterval(timer)
  }, [start])
  const active = loadingStepIndex(elapsed)

  return (
    <section className="loading-card" aria-busy="true">
      <h3 className="section-title">{t('loading.title')}</h3>
      <p className="note">{t('loading.note')}</p>
      <ol className="loading-steps" aria-live="polite">
        {LOADING_STEPS.map((step, i) => (
          <li key={step.key} className={`loading-step${i < active ? ' is-done' : i === active ? ' is-active' : ''}`}>
            {t(`loading.step.${step.key}`)}
          </li>
        ))}
      </ol>
      <div className="skeleton" aria-hidden="true">
        <span /><span /><span /><span className="skeleton-bar" /><span className="skeleton-pick" /><span className="skeleton-pick" />
      </div>
    </section>
  )
}

export default function ForecastPanel({ match, forecast, loading, error, onRetry, canRetry = true, canReanalyze = false, canSeeSaved = false, live = false, pending = false, onForecastUpdate, fetchedAt, now, standings }: Props) {
  const { t, loc, locale, leagueName } = useI18n()
  const time = (iso: string) => new Date(iso).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })
  // Canlı skor değişince başlıktaki skor birkaç saniye büyüyüp küçülür ve "Gol!" rozeti görünür.
  const goal = useGoalFlash(useMemo(() => (match && live ? [match] : []), [match, live])).size > 0
  // Teknik direktör tahminden bağımsız okunur (bitmiş / analizi kapalı / tahmini olmayan maçta da görünür). Maç başlayınca bir kez daha okunur: resmi 11'deki ad (maça özel) API-Football'un kariyer kaydından önce gelir.
  const [coaches, setCoaches] = useState<MatchCoaches | null>(null)
  // Analizi kapalı maçta (bitti, 60. dk geçti…) Admin'in istediği kayıtlı son tahmin, maç numarasıyla (maç değişince geçersiz).
  // f null: kayıt yok; loading: istek sürüyor.
  const [savedState, setSavedState] = useState<{ id: number; f: ForecastResult | null; loading: boolean } | null>(null)
  const coachMatchId = match?.id
  // Maç başlığı ekranın üstünden çıkmaya başlar başlamaz (aşağı kaydırma başlayınca) üstte küçük sabit başlık gösterilir (CSS telefonda ve geniş masaüstünde görünür kılar). threshold 1: başlığın tamamı görünürken gizli.
  const headRef = useRef<HTMLElement>(null)
  const [stuck, setStuck] = useState(false)
  const hasMatch = !!match
  useEffect(() => {
    const el = headRef.current
    if (!el || typeof IntersectionObserver === 'undefined')
      return

    const io = new IntersectionObserver(([e]) => setStuck(e.intersectionRatio < 1 && e.boundingClientRect.top < 0), { threshold: [0, 1] })
    io.observe(el)

    return () => { io.disconnect(); setStuck(false) }
  }, [hasMatch, coachMatchId])
  const started = !!match && match.status !== 'NS' && match.status !== 'TBD'
  useEffect(() => {
    if (coachMatchId === undefined)
      return

    let cancelled = false
    getMatchCoaches(coachMatchId).then(c => { if (!cancelled) setCoaches(c ?? null) }).catch(() => { /* tahmindeki ad kalır */ })

    return () => { cancelled = true; setCoaches(null) }
  }, [coachMatchId, started])

  // Bağlantıyla açılan maç: bilgisi tahminle gelir; o ana kadar yükleniyor/hata mesajı gösterilir.
  if (!match && (loading || error)) {
    return (
      <div className="empty">
        {loading && <p className="note pulse">{t('forecast.loading')}</p>}
        {error && <p className="note note-error">{error}</p>}
      </div>
    )
  }

  // Bağlantıyla açılış / sayfa yenileme: maç bilgisi gelene kadar "Bir maç seçin" yerine bu görünür.
  if (!match && pending) {
    return (
      <div className="empty">
        <p className="note pulse">{t('forecast.matchLoading')}</p>
      </div>
    )
  }

  if (!match) {
    return (
      <div className="empty">
        <p className="empty-title">{t('forecast.emptyTitle')}</p>
        <p>{t('forecast.emptyText')}</p>
      </div>
    )
  }

  const score = live ? liveScore(match) : null
  // Bitmiş / ertelenmiş / 60. dakikayı geçmiş maçta analiz yok: yalnızca olaylar ve not; düğmeler gizlenir.
  const closed = analysisClosed(match, now ?? Date.now())
  const retryable = canRetry && !closed
  const savedFor = savedState?.id === match.id ? savedState : null
  const saved = closed && savedFor?.f ? savedFor.f : null
  // Gösterilen tahmin: açık maçta güncel tahmin, kapalı maçta (yalnızca Admin isterse) kayıtlı son tahmin.
  const shown = closed ? saved : forecast
  const dateTime = (iso: string) => new Date(iso).toLocaleString(locale, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })
  const summary = shown ? loc(shown.summary) : ''
  // Bitmiş maç: saat yerine skor, altında "MS" ve İY skoru (canlı durumundan bağımsız; bağlantıyla açılan maçta da).
  const final = finalScore(match)
  const weather = forecast?.weather ?? null
  const contexts = forecast?.absences ? teamContexts(forecast.absences, forecast.match) : []
  const day = kickoffDay(match.kickoff, now ?? Date.now(), locale)
  // Başlamamış maçta kalan süre ve analizin durumu; resmi 11 maça 45 dk kala gelir, tahmin o zaman yenilenir.
  const untilKickoff = final || score ? null : countdownText(match.kickoff, now ?? Date.now(), t)
  const official = (forecast?.lineups ?? []).some(l => l.kind === 'Official')
  const countdown = match.status === 'NS' || match.status === 'TBD'
    ? countdownView(match.kickoff, now ?? Date.now(), t, { ready: !!forecast, loading, published: official, updated: official && !forecast?.lineupsAfterForecast })
    : null

  return (
    <article className="forecast">
      <header className={`fixture-head${countdown?.left ? ' has-countdown' : ''}`} ref={headRef}>
        {/* Başlıkta yalnızca lig adı; bağlantı kopyalama alttaki işlemlerde, fikstür ID'si (Admin) maç listesinde. */}
        <p className="fixture-league">{leagueName(match.league, match.country)}</p>
        <h2 className="fixture-board" aria-label={`${match.homeTeam} – ${match.awayTeam}`}>
          <TeamSide name={match.homeTeam} teamId={match.homeTeamId} context={contexts.find(c => c.home)}
            coach={(coaches ?? forecast?.coaches)?.home ?? null} showCoach={!!forecast || !!coaches} />
          <span className="fixture-center">
            {/* Stat saatin / skorun üstünde; başlık kopyalanınca karışmasın diye seçilemez (aria-hidden: başlık adı takımlar). */}
            {match.venueName && (
              <span className="fixture-venue" aria-hidden="true" title={t('fixture.venueTitle')}>
                🏟️ {match.venueName}{match.venueCity ? `, ${match.venueCity}` : ''}
              </span>
            )}
            {final
              ? <span className="fixture-score" aria-label={t('matches.score', { home: final[0], away: final[1] })}>{final[0]} – {final[1]}</span>
              : score
                ? <span className={`fixture-score${goal ? ' is-goal' : ''}`} aria-label={t('matches.score', { home: score[0], away: score[1] })}>{score[0]} – {score[1]}</span>
                : <span className="fixture-time">{time(match.kickoff)}</span>}
            {/* Bitmişte "MS"; canlıda skorun altında dakika / İY (liste yenilendikçe güncellenir); değilse gün. */}
            {final
              ? <span className="fixture-day fixture-final">{finishedLabel(match)}</span>
              : score
                ? <span className="fixture-day match-live" title={t('forecast.liveNote')}>
                    {minuteLabel(match, fetchedAt ?? Date.now(), now ?? Date.now())}
                    {goal && <span className="goal-badge" role="status">{t('matches.goal')}</span>}
                  </span>
                : <span className="fixture-day">{'key' in day ? t(day.key) : day.text}</span>}
            {(final || score) && halftimeScore(match) && <span className="fixture-ht">{t('fixture.halftime', { score: halftimeScore(match)! })}</span>}
            {/* Bitmiş maçta başlangıç tarihi ve saati (canlı / başlamamışta gün zaten yazar). */}
            {final && <span className="fixture-start">{new Date(match.kickoff).toLocaleDateString(locale, { day: 'numeric', month: 'long', year: 'numeric' })} · {time(match.kickoff)}</span>}
          </span>
          <TeamSide name={match.awayTeam} teamId={match.awayTeamId} context={contexts.find(c => !c.home)}
            coach={(coaches ?? forecast?.coaches)?.away ?? null} showCoach={!!forecast || !!coaches} />
        </h2>
        {countdown && <CountdownBar view={countdown} />}
        {shown && !final && <HeadOutcomes f={shown} />}
        {/* Yayıncı ve başlama saatindeki hava (başlığın dışında: başlık kopyalanınca karışmasın). */}
        {(weather || forecast?.absences?.broadcast) && (
          <p className="fixture-meta">
            {forecast?.absences?.broadcast && (
              <span className="fixture-broadcast" title={t('fixture.broadcastTitle')}>
                <svg className="tv-icon" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8"
                  strokeLinecap="round" strokeLinejoin="round"><rect x="3" y="7" width="18" height="12" rx="2.5" /><path d="m8.5 3 3.5 4 3.5-4" /></svg>
                {forecast.absences.broadcast}
              </span>
            )}
            {weather && (
              <span className="fixture-weather" title={t('weather.title')}>
                {weatherInfo(weather.weatherCode).icon} {Math.round(weather.temperature)}°C · {t(weatherInfo(weather.weatherCode).key)}
                {' · '}{t('weather.wind', { speed: Math.round(weather.windSpeed) })}
                {weather.precipitation > 0 && <>{' · '}{t('weather.rain', { mm: weather.precipitation.toLocaleString(locale) })}</>}
              </span>
            )}
            {weather?.severe && (
              <span className="weather-severe" title={t('weather.severeNote', { conditions: severeConditions(weather) })}>
                ⚠️ {t('weather.severe')}: {titleCase(severeConditions(weather), locale)}
              </span>
            )}
          </p>
        )}
      </header>
      {/* Bölüm gezinme çubuğu: tahmin gösterilirken (kapalı maçta kayıtlı tahmin istenince de). */}
      {shown && <SectionNav matchId={shown.match.id} />}
      {stuck && (
        <div className="fixture-sticky">
          {/* Takım (logo ve ad) başlıktaki logo gibi kulübün Transfermarkt sayfasını yeni sekmede açar. */}
          <a className="fixture-sticky-team tm-link" href={transfermarktUrl('team', match.homeTeamId, match.homeTeam, locale)} target="_blank" rel="noopener noreferrer"
            title={t('links.transfermarkt', { name: match.homeTeam })}>
            <StickyLogo name={match.homeTeam} teamId={match.homeTeamId} /><span>{match.homeTeam}</span>
          </a>
          <span className="fixture-sticky-center">
            <strong>{final ? `${final[0]} – ${final[1]}` : score ? `${score[0]} – ${score[1]}` : time(match.kickoff)}</strong>
            <small>{final ? finishedLabel(match) : score ? minuteLabel(match, fetchedAt ?? Date.now(), now ?? Date.now()) : untilKickoff ?? ('key' in day ? t(day.key) : day.text)}</small>
          </span>
          <a className="fixture-sticky-team is-away tm-link" href={transfermarktUrl('team', match.awayTeamId, match.awayTeam, locale)} target="_blank" rel="noopener noreferrer"
            title={t('links.transfermarkt', { name: match.awayTeam })}>
            <span>{match.awayTeam}</span><StickyLogo name={match.awayTeam} teamId={match.awayTeamId} />
          </a>
        </div>
      )}

      {/* Canlı / bitmiş maçta olaylar (gol, kart, değişiklik, penaltı, VAR); kendi verisini dakikada bir yeniler. */}
      <MatchEvents match={match} />

      {/* Olayların hemen altında takım istatistikleri: canlı (devre arası ve duraklama dahil) ya da bitmiş maçta herkese açık. */}
      {(isLive(match) || isFinished(match)) && <MatchStats match={match} />}

      {/* Canlı maçta oyuncu puanları istatistiklerin altında (analiz bölümleri sürerken de); bitmiş maçta aşağıda, tahmin sonucunun üstünde. */}
      {isLive(match) && <PlayerRatings match={match} />}

      {/* Bitmiş maçta önce oyuncu puanları, altında tahminin sonucu (tahmini olan maçta), en altta "Bu maç bitti…" notu.
          Veri yoksa bölüm görünmez. Diğer kapanışlarda (60'ı geçti, ertelendi) yalnızca not. */}
      {closed === 'finished' && <PlayerRatings match={match} />}
      {closed === 'finished' && <ForecastSettlement match={match} />}
      {closed && <p className="note">{t(`forecast.closed.${closed}`)}</p>}
      {/* Admin: kapalı maçta kayıtlı son tahmin istenince aşağıda tahmin bölümleri onunla gösterilir (salt okunur). */}
      {closed && canSeeSaved && (!savedFor || savedFor.loading) && (
        <button type="button" className="link-btn" disabled={!!savedFor?.loading} onClick={() => {
          const id = match.id
          setSavedState({ id, f: null, loading: true })
          const done = (f: ForecastResult | null) => setSavedState(cur => (cur?.id === id ? { id, f, loading: false } : cur))
          getSavedForecast(id).then(r => done(r ?? null), () => done(null))
        }}>{t(savedFor?.loading ? 'forecast.saved.loading' : 'forecast.saved.show')}</button>
      )}
      {closed && savedFor && !savedFor.loading && !savedFor.f && <p className="note">{t('forecast.saved.none')}</p>}
      {closed && saved && <p className="prematch-note">{t('forecast.saved.note', { time: dateTime(saved.generatedAt) })}</p>}

      {!closed && forecast && <SecondHalf match={match} forecast={forecast} onUpdate={onForecastUpdate} />}

      {/* İlk analizde adımlar + iskelet; yeniden analizde mevcut tahmin görünür kalır, üstte kısa not. */}
      {!closed && loading && (forecast ? <p className="note pulse">{t('forecast.loading')}</p> : <ForecastLoading />)}

      {!closed && error && (
        <div className="note note-error">
          <p>{error}</p>
          {retryable && <button type="button" className="link-btn" onClick={onRetry}>{t('forecast.retry')}</button>}
        </div>
      )}

      {shown && (
        <>
          {!closed && (shown.preMatchRefreshAt
            ? <p className="prematch-note">{t('forecast.preMatchPlanned', { time: time(shown.preMatchRefreshAt) })}</p>
            : updatedBeforeMatch(shown) && countdown?.stage !== 'official' && <p className="prematch-note">{t('forecast.preMatchUpdated', { time: time(shown.generatedAt) })}</p>)}
          {!closed && forecastChange(shown) && <ForecastChange f={shown} />}
          {summary && <p className="summary">{summary}</p>}
          <Highlight f={shown} />
          <Insights f={shown} />

          {/* Tahminler ayrıntılardan önce: olasılıklar ve en olası tahminler. */}
          <Outcomes f={shown} />
          <Bet365Card matchId={shown.match.id} />

          <Picks key={`picks-${shown.match.id}`} f={shown} />

          {/* Maç ayrıntıları (bağlam, son maçlar, hakem, eksikler, kadrolar) her zaman açık; katlanır başlık yok. */}
          <div className="forecast-details">
            {shown.absences && <MatchContext match={shown.match} report={shown.absences} />}
            <RecentForm matchId={shown.match.id} />
            {shown.absences?.referee && <Referee referee={shown.absences.referee} country={shown.match.refereeCountry ?? match?.refereeCountry ?? shown.absences.referee.country} matchId={shown.match.id} />}
            {shown.absences && <Absences match={shown.match} report={shown.absences} officialAt={officialLineupUpdate(shown)} />}
            <Lineups lineups={matchLineups(shown)} started={Date.parse(match.kickoff) <= (now ?? Date.now())} />
            {standings}
          </div>

          <StatsTable stats={shown.stats} />
          {shown.market && <Market m={shown.market} officialLineups={(shown.lineups ?? []).some(l => l.kind === 'Official')} />}

          <InsightRange f={shown} />

          <footer className="forecast-foot">
            <span>{t(absenceFootnote(shown.absences))}</span>
            {canReanalyze && !closed && (
              <span className="forecast-actions">
                <button type="button" className="link-btn" onClick={onRetry}>{t('forecast.reanalyze')}</button>
              </span>
            )}
          </footer>
        </>
      )}
    </article>
  )
}