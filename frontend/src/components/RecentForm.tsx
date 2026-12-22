import { useEffect, useState } from 'react'
import type { MatchRecentForm, TeamRecentMatch } from '../types'
import { getRecentForm } from '../api'
import { useI18n } from '../i18n/useI18n'
import TeamTabs from './TeamTabs'
import { useSwipe } from './UseSwipe'
import { swipeTeam, TEAM_TABS_QUERY, FORM_LABEL, FORM_NAME, TRAVEL_ICONS, TRAVEL_TITLE_KEYS, travelOf } from '../Absences'

/*
 * Son 5 maç (herkese açık; misafir yalnızca bugünün izinli maçlarında): iki takımın bu maçtan önceki son 5 resmi maçı (tarih, saha, rakip, skor, sonuç); en eski üstte, en yeni en altta (form rozetleriyle aynı yön: eskiden yeniye). Veri API-Football'dan, formla aynı önbellekli istekten gelir; AI çağrılmaz. Asıl yetki kontrolü API'dedir (üyeye 403). Hata ya da veri yoksa bölüm çıkmaz.
 * Angular karşılığı: recent-form.ts
 */
export default function RecentForm({ matchId }: { matchId: number }) {
  const { t, locale, leagueName } = useI18n()
  const [data, setData] = useState<MatchRecentForm | null>(null)
  // Telefonda tek takımın maçları (sekme, sola / sağa kaydırma); genişte iki takım yan yana.
  const [active, setActive] = useState(0)
  const swipe = useSwipe<HTMLElement>(dir => {
    const next = matchMedia(TEAM_TABS_QUERY).matches ? swipeTeam(active, 2, dir) : null
    if (next !== null)
      setActive(next)

    return next !== null
  })

  useEffect(() => {
    let alive = true
    setData(null)
    getRecentForm(matchId).then(d => { if (alive) setData(d ?? null) }).catch(() => { if (alive) setData(null) })

    return () => { alive = false }
  }, [matchId])

  if (!data)
    return null

  const day = (iso: string) => new Date(iso).toLocaleDateString(locale, { day: '2-digit', month: '2-digit' })
  const rows = (matches: TeamRecentMatch[]) => matches.length === 0
    ? <p className="jobs-meta">{t('recentForm.empty')}</p>
    : (
      <ol className="recent-form-list">
        {[...matches].reverse().map(m => (
          <li key={`${m.fixtureId}-${m.kickoff}`} title={leagueName(m.competition)}>
            <span className="recent-form-date">{day(m.kickoff)}</span>
            <TravelIcon m={m} />
            <span className="recent-form-opp">{m.opponent ?? leagueName(m.competition)}</span>
            <span className="recent-form-score">{m.goalsFor !== null && m.goalsAgainst !== null ? `${m.goalsFor}-${m.goalsAgainst}` : ''}</span>
            <span className={`form-result is-${m.result}`} title={t(FORM_NAME[m.result])} aria-label={t(FORM_NAME[m.result])}>{t(FORM_LABEL[m.result])}</span>
          </li>
        ))}
      </ol>
    )

  return (
    <section className="absences recent-form" data-section="recent" ref={swipe}>
      <h3 className="section-title">{t('recentForm.title')}</h3>
      <TeamTabs teams={[{ name: data.home.team }, { name: data.away.team }]} active={active} onChange={setActive} label={t('absences.teamTabs')} />
      <div className="absences-grid">
        {[data.home, data.away].map((form, i) => (
          <div key={form.team} className={`absences-team${i === active ? '' : ' is-inactive'}`}>
            <h4>{form.team}</h4>
            {rows(form.last)}
          </div>
        ))}
      </div>
    </section>
  )
}

// Saha simgesi: iç saha ev, yakın deplasman otobüs, uzak deplasman uçak; mesafe bilinmeyen deplasmanda "@".
function TravelIcon({ m }: { m: TeamRecentMatch }) {
  const { t } = useI18n()
  const travel = travelOf(m)
  if (!travel)
    return <span className="recent-form-side" title={m.isHome === false ? t('recentForm.vsAway') : undefined}>{m.isHome === false ? '@' : ''}</span>

  return (
    <span className={`recent-form-side is-${travel}`} title={t(TRAVEL_TITLE_KEYS[travel])} role="img" aria-label={t(TRAVEL_TITLE_KEYS[travel])}>
      <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><path d={TRAVEL_ICONS[travel]} /></svg>
    </span>
  )
}