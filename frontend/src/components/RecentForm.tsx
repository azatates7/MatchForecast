import { useEffect, useState } from 'react'
import type { MatchRecentForm, TeamRecentMatch } from '../types'
import { getRecentForm } from '../api'
import { useI18n } from '../i18n/useI18n'
import { FORM_LABEL, FORM_NAME } from '../Absences'

/*
 * Son 5 maç (yalnızca Admin; Piyasa bölümündeki gibi "Yalnızca admin" etiketi ve notuyla): iki takımın bu maçtan önceki son 5
 * resmi maçı (tarih, saha, rakip, skor, sonuç). Veri API-Football'dan, formla aynı önbellekli istekten gelir; AI çağrılmaz. Asıl yetki kontrolü API'dedir (üyeye 403). Hata ya da veri yoksa bölüm çıkmaz.
 * Angular karşılığı: recent-form.ts
 */
export default function RecentForm({ matchId }: { matchId: number }) {
  const { t, locale } = useI18n()
  const [data, setData] = useState<MatchRecentForm | null>(null)

  useEffect(() => {
    let alive = true
    setData(null)
    getRecentForm(matchId).then(d => { if (alive) setData(d ?? null) }).catch(() => { if (alive) setData(null) })
    return () => { alive = false }
  }, [matchId])

  if (!data) return null

  const day = (iso: string) => new Date(iso).toLocaleDateString(locale, { day: '2-digit', month: '2-digit' })
  const rows = (matches: TeamRecentMatch[]) => matches.length === 0
    ? <p className="jobs-meta">{t('recentForm.empty')}</p>
    : (
      <ol className="recent-form-list">
        {matches.map(m => (
          <li key={`${m.fixtureId}-${m.kickoff}`} title={m.competition}>
            <span className="recent-form-date">{day(m.kickoff)}</span>
            <span className="recent-form-side" title={m.isHome === null ? undefined : t(m.isHome ? 'recentForm.vsHome' : 'recentForm.vsAway')}>
              {m.isHome === null ? '' : m.isHome ? 'vs' : '@'}
            </span>
            <span className="recent-form-opp">{m.opponent ?? m.competition}</span>
            <span className="recent-form-score">{m.goalsFor !== null && m.goalsAgainst !== null ? `${m.goalsFor}-${m.goalsAgainst}` : ''}</span>
            <span className={`form-result is-${m.result}`} title={t(FORM_NAME[m.result])} aria-label={t(FORM_NAME[m.result])}>{t(FORM_LABEL[m.result])}</span>
          </li>
        ))}
      </ol>
    )

  return (
    <section className="absences recent-form">
      <h3 className="section-title">
        {t('recentForm.title')}
        <span className="absence-tag market-admin-tag">{t('market.adminOnly')}</span>
      </h3>
      <p className="absences-note">{t('recentForm.note')}</p>
      <div className="absences-grid">
        {[data.home, data.away].map(form => (
          <div key={form.team} className="absences-team">
            <h4>{form.team}</h4>
            {rows(form.last)}
          </div>
        ))}
      </div>
    </section>
  )
}