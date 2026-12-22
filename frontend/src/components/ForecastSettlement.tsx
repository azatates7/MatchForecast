import { useEffect, useState } from 'react'
import type { MatchSettlement, MatchSummary } from '../types'
import { getMatchSettlement } from '../api'
import { useI18n } from '../i18n/useI18n'
import { pickState, ringDash, settledOutcomeRows } from '../Home'
import { isFinished } from './MatchStatus'

/*
 * Bitmiş maçta "Tahmin nasıl sonuçlandı ?": kayıtlı tahminin seçenekleri tek tek tuttu / tutmadı (isabet raporuyla aynı kural), halkada tutan / değerlendirilen. Tahmin maç başladıktan sonra yenilenmişse not düşülür. Tahmini olmayan maçta, skor henüz yokken ya da istek başarısızsa bölüm görünmez. Angular karşılığı: frontend-angular/src/app/core/forecast-settlement.ts preloaded: sonuç hazır verilir (giriş ekranı, token yok); istek atılmaz.
 * Skor satırının altında maç öncesi SKOR TAHMİNİ yazar ("İY 1-1 · Maç sonu 2-1", kayıtlı beklenen skorlar); gerçek devre arası skoru skorun yanında parantezle görünür. Tahmin saati yalnızca giriş ekranı dışında (preloaded yok) eklenir; giriş ekranında saat yazılmaz. Eski kayıtta beklenen skor yoksa giriş dışında eski "Maç öncesi tahmin: saat" satırı kalır.
 * limit: tabloda en çok bu kadar seçenek gösterilir, altında onMore düğmesi ("Daha fazlası için giriş yap") çıkar; halkadaki sayım tüm seçenekleri kapsar.
 */
type SettlementMatch = Pick<MatchSummary, 'id' | 'homeTeam' | 'awayTeam' | 'status'>

const RING_R = 26

export default function ForecastSettlement({ match, preloaded, limit, onMore }: { match: SettlementMatch; preloaded?: MatchSettlement; limit?: number; onMore?: () => void }) {
  const { t, pct, loc, locale } = useI18n()
  const [fetched, setS] = useState<MatchSettlement | null>(null)
  const s = preloaded ?? fetched
  const finished = isFinished(match)

  useEffect(() => {
    setS(null)
    if (!finished || preloaded)
      return

    let cancelled = false
    getMatchSettlement(match.id).then(r => { if (!cancelled) setS(r ?? null) }).catch(() => { /* bölüm gizli kalır */ })

    return () => { cancelled = true }
  }, [match.id, finished, preloaded])

  if (!finished || !s || s.picks.length === 0)
    return null

  const time = new Date(s.generatedAt).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })
  const ht = s.halfTimeHomeGoals != null && s.halfTimeAwayGoals != null ? `${s.halfTimeHomeGoals}-${s.halfTimeAwayGoals}` : null
  const num = (v: number) => v.toLocaleString(locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 })
  const hasPending = s.picks.some(p => p.hit == null)
  const shownPicks = limit ? s.picks.slice(0, limit) : s.picks
  const login = preloaded != null
  const predicted = [
    s.firstHalf?.score ? t('settlement.halfTime', { score: s.firstHalf.score }) : null,
    s.fullTime?.score ? t('settlement.fullTimeShort', { score: s.fullTime.score }) : null
  ].filter(Boolean).join(' · ')

  return (
    <section className="settlement">
      <h3 className="section-title">{t('settlement.title')}</h3>
      <div className="settlement-head">
        <svg className="settlement-ring" viewBox="0 0 64 64" role="img" aria-label={t('settlement.ringAria', { hits: s.hits, total: s.settled })}>
          <circle cx="32" cy="32" r={RING_R} className="settlement-ring-track" />
          <circle cx="32" cy="32" r={RING_R} className="settlement-ring-fill" strokeDasharray={ringDash(s.hits, s.settled, RING_R)} />
          <text x="32" y="32" textAnchor="middle" dominantBaseline="central">{s.hits}/{s.settled}</text>
        </svg>
        <div>
          <p className="settlement-score">{match.homeTeam} {s.homeGoals} – {s.awayGoals} {match.awayTeam}{ht && <small> ({t('settlement.halfTime', { score: ht })})</small>}</p>
          {predicted ? (
            <p className="settlement-meta">
              {t('settlement.predictedScore')}: {predicted}
              {!login && <> · {t('settlement.generatedAt', { time })}</>}
              {s.withLineups && <> ({t('settlement.withLineups')})</>}
            </p>
          ) : !login && (
            <p className="settlement-meta">
              {t('settlement.generated', { time })}{s.withLineups && <> ({t('settlement.withLineups')})</>}
            </p>
          )}
        </div>
      </div>
      {!s.beforeKickoff && <p className="note">{t('settlement.afterKickoff')}</p>}
      <table className="settlement-table">
        <thead>
          <tr>
            <th>{t('settlement.col.pick')}</th>
            <th className="usage-num">{t('settlement.col.probability')}</th>
            <th>{t('settlement.col.result')}</th>
          </tr>
        </thead>
        {/* Beklenen ilk yarı / maç sonucu: halkadaki sayıma girmez, seçeneklerden ayrı gövdede. */}
        <tbody className="settlement-outcomes">
          {settledOutcomeRows(s, match.homeTeam, match.awayTeam, t('outcome.draw')).map(o => {
            const state = pickState(o)

            return (
              <tr key={o.key}>
                {/* "Maç Sonucu Fenerbahçe · Beklenen Skor 2-1"; olasılık seçenekler gibi Olasılık sütununda. */}
                <td>
                  <span className="settlement-outcome-key">{t(o.key)}</span> {o.name}
                  {o.score && <> · {t('settlement.expectedScore', { score: o.score })}</>}
                </td>
                <td className="usage-num">{pct(o.probability)}</td>
                <td>
                  <span className={`settlement-badge is-${state}`}>
                    <span aria-hidden="true">{state === 'hit' ? '✓' : state === 'miss' ? '✕' : '…'}</span> {t(`settlement.${state}`)}
                  </span>
                </td>
              </tr>
            )
          })}
        </tbody>
        <tbody>
          {shownPicks.map(p => {
            const state = pickState(p)

            return (
              <tr key={`${p.market}-${p.selection}`}>
                <td>{loc(p.label)}</td>
                <td className="usage-num">{pct(p.confidence)}</td>
                <td>
                  <span className={`settlement-badge is-${state}`} title={state === 'pending' ? t('settlement.pendingHint') : undefined}>
                    <span aria-hidden="true">{state === 'hit' ? '✓' : state === 'miss' ? '✕' : '…'}</span> {t(`settlement.${state}`)}
                  </span>
                </td>
              </tr>
            )
          })}
        </tbody>
      </table>
      {onMore && shownPicks.length < s.picks.length && (
        <button type="button" className="link-btn settlement-more" onClick={onMore}>{t('login.more')}</button>
      )}
      {s.expectedHome != null && s.expectedAway != null && (
        <p className="settlement-meta">
          {t('settlement.expected', { home: num(s.expectedHome), away: num(s.expectedAway), score: `${s.homeGoals} – ${s.awayGoals}` })}
        </p>
      )}
      {hasPending && <p className="settlement-meta">{t('settlement.pendingHint')}</p>}
    </section>
  )
}