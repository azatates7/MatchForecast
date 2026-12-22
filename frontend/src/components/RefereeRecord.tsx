import { useEffect, useState } from 'react'
import type { RefereeRecord as Record } from '../types'
import { getRefereeRecord } from '../api'
import { useI18n } from '../i18n/useI18n'
import {
  FORM_LABEL, REFEREE_CATEGORY_KEYS, STRICTNESS_CLASS, STRICTNESS_LABEL, hasHomeSplit, refereeGlance, refereeRecordRows, refereeRecordSummary, strictnessFromRecord,
  type RefereeSplit
} from '../Absences'

/*
 * Hakemin bu sezon bu ligdeki maçları, iki takımın gücüne göre (tümü, büyük maç, güçlü – orta, güçlü – zayıf, orta – orta, orta – zayıf, zayıf – zayıf): sonuçlar, maç başı sarı kart ve penaltı ile dağılımı.
 * Sonuç ve dağılım iki görünümde: ev sahibi – deplasman (varsayılan) ya da güçlü taraf – rakip; eski önbellek kaydında ev sahibi verisi yoksa güçlü taraf görünümü açılır ve seçici gizlenir.
 * Bu maçın türü vurgulanır.
 * Veri API-Football'dan (GET /api/matches/{id}/referee-record); hakem yoksa ya da istek başarısızsa tablo gösterilmez.
 * summary: web aramasından istatistik ve tarz gelmediyse tablonun üstünde bu verilerden kısa yorum (refereeRecordSummary) ve kartçılık etiketi (strictnessFromRecord) gösterilir.
 * Telefonda tablonun yerine 3 kutuluk özet (refereeGlance) görünür; tablo "Maç türlerine göre tablo" ile açılır. Genişte tablo hep açıktır.
 * Tablonun açıklaması uzun olduğundan "Tablo nasıl okunur ?" altında katlanır.
 * Angular karşılığı: frontend-angular/src/app/core/referee-record.ts
 */
export default function RefereeRecord({ matchId, summary = false }: { matchId: number; summary?: boolean }) {
  const { t, locale, leagueName } = useI18n()
  const [record, setRecord] = useState<Record | null>(null)
  const [split, setSplit] = useState<RefereeSplit>('home')
  const [tableOpen, setTableOpen] = useState(false)

  useEffect(() => {
    setRecord(null)
    setTableOpen(false)
    let cancelled = false
    getRefereeRecord(matchId).then(r => { if (!cancelled) setRecord(r ?? null) }).catch(() => { /* tablo gizli kalır */ })

    return () => { cancelled = true }
  }, [matchId])

  if (!record)
    return null

  const num = (n: number) => n.toLocaleString(locale, { maximumFractionDigits: 2 })
  const homeSplit = hasHomeSplit(record)
  const view: RefereeSplit = homeSplit ? split : 'stronger'
  const rows = refereeRecordRows(record, num, view)
  const lines = summary ? refereeRecordSummary(record, t, num) : []
  const strictness = summary ? strictnessFromRecord(record) : null
  const glance = refereeGlance(record)

  return (
    <div className="referee-record">
      {(lines.length > 0 || strictness) && (
        <div className="referee-summary">
          {strictness && (
            <span className={`absence-tag ${STRICTNESS_CLASS[strictness]}`} title={t('referee.strictnessHint')}>{t(STRICTNESS_LABEL[strictness])}</span>
          )}
          {lines.map(l => <p key={l}>{l}</p>)}
        </div>
      )}
      {(glance.current || glance.season || glance.home) && (
        <div className="referee-glance">
          {glance.current && (
            <div className="is-current">
              <span>{t('refereeGlance.current')}</span>
              <strong>{num(glance.current.yellow)}</strong>
              <small>{t('refereeGlance.yellow')} · {t('refereeGlance.matches', { n: glance.current.matches })}</small>
            </div>
          )}
          {glance.season && (
            <div>
              <span>{t('refereeGlance.season')}</span>
              <strong>{num(glance.season.yellow)}</strong>
              <small>{t('refereeGlance.yellow')} · {t('refereeGlance.matches', { n: glance.season.matches })}</small>
            </div>
          )}
          {glance.home && (
            <div>
              <span>{t('refereeGlance.home')}</span>
              <strong className="referee-wdl">
                <span className="is-W">{glance.home.w}{t(FORM_LABEL.W)}</span>
                <span className="is-D">{glance.home.d}{t(FORM_LABEL.D)}</span>
                <span className="is-L">{glance.home.l}{t(FORM_LABEL.L)}</span>
              </strong>
              <small>{t('refereeGlance.matches', { n: glance.home.w + glance.home.d + glance.home.l })}</small>
            </div>
          )}
        </div>
      )}
      <button type="button" className="link-btn referee-record-toggle" aria-expanded={tableOpen} onClick={() => setTableOpen(o => !o)}>
        {tableOpen ? t('refereeGlance.hideAll') : t('refereeGlance.showAll')}
      </button>
      <div className={`referee-record-body${tableOpen ? ' is-open' : ''}`}>
        <div className="referee-record-bar">
          <p className="referee-record-title">{t('refereeRecord.title', { league: leagueName(record.league), n: rows[0]?.matches ?? 0 })}</p>
          {homeSplit && (
            <div className="segmented" role="group" aria-label={t('refereeRecord.splitAria')}>
              {(['home', 'stronger'] as const).map(s => (
                <button key={s} type="button" aria-pressed={view === s} onClick={() => setSplit(s)}>{t(`refereeRecord.split.${s}`)}</button>
              ))}
            </div>
          )}
        </div>
        <div className="referee-record-scroll">
          <table className="standings-table referee-record-table">
            <thead>
              <tr>
                <th className="standings-team">{t('refereeRecord.col.category')}</th>
                <th>{t('refereeRecord.col.matches')}</th>
                <th>
                  <abbr title={t(view === 'home' ? 'refereeRecord.col.resultsHomeHint' : 'refereeRecord.col.resultsHint')}>
                    {t(view === 'home' ? 'refereeRecord.col.resultsHome' : 'refereeRecord.col.results')}
                  </abbr>
                </th>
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
        <details className="referee-record-help">
          <summary>{t('refereeRecord.hintToggle')}</summary>
          <p className="referee-matches">{t('refereeRecord.hint')}</p>
        </details>
      </div>
    </div>
  )
}