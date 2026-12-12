import { useEffect, useState } from 'react'
import type { RefereeRecord as Record } from '../types'
import { getRefereeRecord } from '../api'
import { useI18n } from '../i18n/useI18n'
import { REFEREE_CATEGORY_KEYS, refereeRecordRows } from '../Absences'

/*
 * Hakemin bu sezon bu ligdeki maçları, iki takımın gücüne göre (tümü, büyük maç, güçlü – orta, güçlü – zayıf, orta – orta,
 * orta – zayıf, zayıf – zayıf): üst takımın sonuçları, maç başı sarı kart ve penaltı ile üst / alt takıma dağılımı.
 * Bu maçın türü vurgulanır.
 * Veri API-Football'dan (GET /api/matches/{id}/referee-record); hakem yoksa ya da istek başarısızsa tablo gösterilmez.
 * Angular karşılığı: frontend-angular/src/app/core/referee-record.ts
 */
export default function RefereeRecord({ matchId }: { matchId: number }) {
  const { t, locale } = useI18n()
  const [record, setRecord] = useState<Record | null>(null)

  useEffect(() => {
    setRecord(null)
    let cancelled = false
    getRefereeRecord(matchId).then(r => { if (!cancelled) setRecord(r ?? null) }).catch(() => { /* tablo gizli kalır */ })
    return () => { cancelled = true }
  }, [matchId])

  if (!record) return null
  const num = (n: number) => n.toLocaleString(locale, { maximumFractionDigits: 2 })
  const rows = refereeRecordRows(record, num)
  return (
    <div className="referee-record">
      <p className="referee-record-title">{t('refereeRecord.title', { league: record.league, n: rows[0]?.matches ?? 0 })}</p>
      <div className="referee-record-scroll">
        <table className="standings-table referee-record-table">
          <thead>
            <tr>
              <th className="standings-team">{t('refereeRecord.col.category')}</th>
              <th>{t('refereeRecord.col.matches')}</th>
              <th>{t('refereeRecord.col.results')}</th>
              <th>{t('refereeRecord.col.yellow')}</th>
              <th>{t('refereeRecord.col.penalties')}</th>
            </tr>
          </thead>
          <tbody>
            {rows.map(r => (
              <tr key={r.category} className={r.current ? 'is-match' : undefined}>
                <td className="standings-team">
                  {t(REFEREE_CATEGORY_KEYS[r.category])}
                  {r.current && <> <span className="referee-record-tag">{t('refereeRecord.thisMatch')}</span></>}
                </td>
                <td>{r.matches}</td>
                <td>{r.results}</td>
                <td>{r.yellow}{r.yellowSplit && <small className="referee-record-split">{r.yellowSplit}</small>}</td>
                <td>{r.penalties}{r.penaltySplit && <small className="referee-record-split">{r.penaltySplit}</small>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <p className="referee-matches">{t('refereeRecord.hint')}</p>
    </div>
  )
}