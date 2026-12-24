import { useEffect, useState } from 'react'
import type { Bet365Odds } from '../types'
import { getBet365Odds } from '../api'
import { bet365Markets } from '../Market'
import { useI18n } from '../i18n/useI18n'

/*
 * Bet365'in maç öncesi oranları; yalnızca Admin (uç da Admin dışına 403 döner). Oran yoksa bilgi satırı, istek başarısızsa hiçbir şey gösterilmez.
 * Angular karşılığı: frontend-angular/src/app/core/bet365-card.ts
 */
export default function Bet365Card({ matchId }: { matchId: number }) {
  const { t, locale } = useI18n()
  // undefined: yükleniyor ya da alınamadı; null: bet365 oran vermedi.
  const [odds, setOdds] = useState<Bet365Odds | null | undefined>(undefined)

  useEffect(() => {
    setOdds(undefined)
    let cancelled = false
    getBet365Odds(matchId).then(o => { if (!cancelled) setOdds(o ?? null) }).catch(() => { /* kart gizli kalır */ })

    return () => { cancelled = true }
  }, [matchId])

  if (odds === undefined)
    return null

  const text = (n: number | null) => n === null ? '–' : n.toLocaleString(locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 })

  return (
    <section className="market">
      <h3 className="section-title">
        {t('bet365.title')}
        <span className="absence-tag market-admin-tag">{t('bet365.adminOnly')}</span>
      </h3>
      {odds === null ? <p className="stats-note">{t('bet365.none')}</p> : (
        <>
          <div className="bet365-markets">
            {bet365Markets(odds).map(m => (
              <div key={m.key} className="bet365-market">
                <h4>{t(m.key)}</h4>
                <ul>
                  {m.options.map(x => (
                    <li key={x.label}>
                      <span>{x.label.length === 1 ? x.label : t(x.label as 'bet365.over')}</span>
                      <strong>{text(x.odd)}</strong>
                    </li>
                  ))}
                </ul>
              </div>
            ))}
          </div>
          {odds.updatedAt && (
            <p className="stats-note">{t('bet365.updated', { time: new Date(odds.updatedAt).toLocaleString(locale, { dateStyle: 'short', timeStyle: 'short' }) })}</p>
          )}
        </>
      )}
    </section>
  )
}
