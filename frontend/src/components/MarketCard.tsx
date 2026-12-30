import { useEffect, useState } from 'react'
import type { ForecastResult, MarketOdds } from '../types'
import { getMarketOdds } from '../api'
import { isDivergent, marketGroups, widestGap, type MarketOption } from '../Market'
import { useI18n } from '../i18n/useI18n'

/*
 * Piyasa oranları: bahis şirketlerinin ortalama oranı, piyasa olasılığı ve tahminimiz. Oran yoksa bilgi satırı; istek başarısızsa tahminle saklanan ortalamalar, onlar da yoksa hiçbir şey gösterilmez.
 * Angular karşılığı: frontend-angular/src/app/core/market-card.ts
 */
export default function MarketCard({ f }: { f: ForecastResult }) {
  const { t, pct, locale } = useI18n()
  // undefined: yükleniyor ya da alınamadı; null: bu maça oran yok.
  const [odds, setOdds] = useState<MarketOdds | null | undefined>(undefined)
  const id = f.match.id

  // Tahmin yenilenince (resmi 11 sonrası) oranlar da yeniden okunur.
  useEffect(() => {
    setOdds(undefined)
    let cancelled = false
    getMarketOdds(id).then(o => { if (!cancelled) setOdds(o ?? null) }).catch(() => { /* saklanan ortalamalar kalır */ })

    return () => { cancelled = true }
  }, [id, f.generatedAt])

  const groups = marketGroups(f, odds)
  if (odds === undefined && groups.length === 0)
    return null

  const text = (n: number | null) => n === null ? '–' : n.toLocaleString(locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 })
  const label = (x: MarketOption) => x.label.length === 1 ? x.label : t(x.label as 'market.over')
  const gap = widestGap(groups)
  const bookmakers = odds?.bookmakers ?? f.market?.bookmakers

  return (
    <section className="market">
      <h3 className="section-title">{t('market.title')}</h3>
      <p className="stats-note">{groups.length > 0 && bookmakers ? `${bookmakers > 1 ? t('market.average', { n: bookmakers }) : t('market.averageOnly')} · ` : ''}{t('market.note')}</p>
      {groups.length === 0 ? <p className="stats-note">{t('market.none')}</p> : (
        <>
          <div className="market-groups">
            {groups.map(g => (
              <div key={g.key} className="market-group">
                <h4>{t(g.key)}</h4>
                <ul>
                  {g.options.map(x => (
                    <li key={x.label} className={isDivergent(x) ? 'is-divergent' : undefined}>
                      <span>{label(x)}</span>
                      <strong>{text(x.odd)}</strong>
                      {x.move && (
                        <small className={`odds-move ${x.move.to < x.move.from ? 'is-down' : 'is-up'}`} title={t('market.movementHint', { time: new Date(x.move.fromAt).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' }) })}>
                          {text(x.move.from)} {x.move.to < x.move.from ? '▼' : '▲'}
                        </small>
                      )}
                      {x.market !== null && <small>{t('market.prob', { p: pct(x.market) })}</small>}
                      {x.ours !== null && <b>{t('market.ours', { p: pct(x.ours) })}</b>}
                    </li>
                  ))}
                </ul>
              </div>
            ))}
          </div>
          {gap && <p className="market-gap">{t(gap.diff > 0 ? 'market.gapHigher' : 'market.gapLower', { market: t(gap.group.key), option: label(gap.option), n: Math.abs(gap.diff) })}</p>}
          <p className="stats-note">
            {t('market.source')}
            {odds?.updatedAt && ` ${t('market.updated', { time: new Date(odds.updatedAt).toLocaleString(locale, { dateStyle: 'short', timeStyle: 'short' }) })}`}
          </p>
        </>
      )}
    </section>
  )
}
