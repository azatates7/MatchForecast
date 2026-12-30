import { useState } from 'react'
import type { ListOutcome, MatchSummary } from '../types'
import { finalScore, finishedLabel, groupByLeague, isFinished, isLive, liveScore, minuteLabel } from './MatchStatus'
import { isPlainClick, matchPath } from '../MatchRoute'
import { useI18n } from '../i18n/useI18n'
import { isBlankImage, teamLogo } from '../Absences'
import { OUTCOME_SIGN, favouriteOutcome, favoriteLeaguesFirst, initialsHue, leagueOpen, listedFavorites, teamInitials, timeZoneNote } from '../Home'
import { useGoalFlash } from './UseGoalFlash'

interface Props {
  matches: MatchSummary[]
  loading: boolean
  error?: string
  selectedId: number | null
  onSelect: (id: number) => void
  /** Listenin API'den çekildiği an (ms); canlı dakikayı ilerletmek için */
  fetchedAt: number
  /** Ekrandaki saat (ms); App tarafından periyodik güncellenir */
  now: number
  /** Liste boşken gösterilecek metin (misafir gün/lig seçemediği için ona özel metin verilir) */
  emptyText?: string
  /** Tahmini önbellekte hazır (anında açılan) maçlar; sağda küçük bir işaretle gösterilir */
  analyzedIds?: ReadonlySet<number>
  /** Admin: takım adının yanında API-Football takım numarası (Popüler takımlar listesine eklemek için) */
  showTeamIds?: boolean
  /** Favori maçlar (yıldız dolu). onToggleFavorite yoksa (misafir) yıldız gösterilmez. */
  favoriteIds?: ReadonlySet<number>
  /** Misafir: yıldız soluk, dokununca favori yerine üyelik notu (App) */
  favoriteGuest?: boolean
  onToggleFavorite?: (id: number) => void
  /** Listenin günü (yyyy-mm-dd). Gece yarısını geçen, dünden devam eden maçların ligi en üstte gösterilir. */
  day?: string
  /** Hazır tahmini olan maçların 1/X/2 olasılıkları ve en güçlü tahmini (fixtureId => özet): takımların altında. */
  outcomes?: ReadonlyMap<number, ListOutcome>
  /**
   * Başlığına tıklanıp varsayılanın tersine çevrilmiş ligler (başlık metni; Home.leagueOpen). onToggleLeague yoksa başlık düz metindir, ligler hep açıktır.
   */
  collapsedLeagues?: ReadonlySet<string>
  /** Kullanıcının favori ligleri ("Ülke / Lig"): listede önce gelir ve açık başlar; favori varsa diğer ligler katlı başlar. */
  favoriteLeagues?: readonly string[]
  onToggleLeague?: (league: string) => void
  /** Arama yapılırken katlanmış ligler de açık gösterilir (sonuç gizlenmesin). */
  expandAll?: boolean
}

/*
 * Dünden devam eden maç: başlama günü listenin gününden önce (backend MatchDay, gece 06:00'ya kadar ve yalnızca bitmemişken ekler). Başlama saati API'den İstanbul ofsetiyle gelir ("2026-12-08T23:00:00+03:00"), ilk 10 karakter günüdür.
 * Satırda başlama saati yerine canlı dakika / İY zaten gösterilir; bitince bir sonraki yenilemede listeden düşer.
 */
const carriedOver = (m: MatchSummary, day?: string) => !!day && m.kickoff.slice(0, 10) < day

const time = (iso: string, locale: string) =>
  new Date(iso).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })

/** "Turkey / Süper Lig" => ad: Süper Lig, ülke: Turkey (başlıkta ad büyük, ülke küçük gösterilir; gruplama anahtarı değişmez). */
const splitLeague = (league: string) => {
  const i = league.indexOf(' / ')

  return i > 0 ? { country: league.slice(0, i), name: league.slice(i + 3) } : { country: '', name: league }
}

export default function MatchList({ matches, loading, error, selectedId, onSelect, fetchedAt, now, emptyText, analyzedIds, showTeamIds, favoriteIds, onToggleFavorite, favoriteGuest = false, day, outcomes, collapsedLeagues, onToggleLeague, expandAll = false, favoriteLeagues = [] }: Props) {
  const { t, loc, locale, pct, leagueName } = useI18n()
  // Skoru değişen canlı maç satırı birkaç saniye parlar (hook erken dönüşlerden önce çağrılmalı).
  const goals = useGoalFlash(matches)
  // İlk yüklemede yazı yerine listenin iskeleti (lig başlığı + satırlar); ekran okuyucu yine "Maçlar yükleniyor" duyar.
  if (loading) return (
    <div className="list-skeleton" aria-busy="true" role="status" aria-label={t('matches.loading')}>
      {[0, 1].map(g => (
        <div key={g} className="league">
          <span className="sk sk-league" />
          {[0, 1, 2].map(r => (
            <span key={r} className="sk-row"><span className="sk sk-time" /><span className="sk-teams"><span className="sk" /><span className="sk" /></span></span>
          ))}
        </div>
      ))}
    </div>
  )
  if (error)
    return <p className="note note-error">{error}</p>

  if (matches.length === 0)
    return <p className="note">{emptyText ?? t('matches.empty')}</p>

  // Lig bazında grupla (Süper Lig en üstte), sıralama API'den gelen başlama saatine göre korunur. Dünden devam eden maçı olan lig her şeyin üstüne alınır (sıralama kararlı: diğer ligler kendi sırasında kalır).
  // Dünden devam eden maçların ligi en üstte, sonra favori ligler.
  const groups = groupByLeague(matches)
    .sort(favoriteLeaguesFirst(favoriteLeagues))
    .sort((a, b) => Number(b[1].some(m => carriedOver(m, day))) - Number(a[1].some(m => carriedOver(m, day))))
  // Yalnızca listede maçı olan favori ligler varsayılanı belirler (yoksa hepsi açık).
  const shownFavorites = listedFavorites(favoriteLeagues, groups.map(([league]) => league))
  const teamId = (id?: number | null) => showTeamIds && id != null
    && <span className="team-id" title={t('matches.teamIdTitle')}>#{id}</span>
  // Takım logosu (API-Football id'sinden); yoksa ya da yüklenemezse yerine renkli baş harf rozeti (Home.initialsHue).
  const logo = (id: number | null | undefined, name: string) => <TeamLogo src={teamLogo(id)} name={name} />
  // En olası sonuç ("MS 1 %57"; üç olasılık da ekran okuyucuya okunur) ve en güçlü tahmin: hazır tahmini olan ve bitmemiş maçta (bitince sonuç zaten görünür).
  const odds = (m: MatchSummary) => {
    const o = outcomes?.get(m.id)
    if (!o || isFinished(m))
      return null

    const fav = favouriteOutcome(o)
    const pick = o.topPick && { label: loc(o.topPick.label), p: pct(o.topPick.confidence) }

    return (
      <span className="match-forecast">
        {fav && (
          <span className="match-odds" role="img" aria-label={t('matches.oddsAria', { home: pct(o.home), draw: pct(o.draw), away: pct(o.away) })}>
            {t('outcome.fullTimeShort')} {OUTCOME_SIGN[fav]} {pct(o[fav])}
          </span>
        )}
        {pick && (
          <span className="match-pick" role="img" aria-label={t('matches.pickAria', { pick: pick.label, p: pick.p })}>
            <i>★</i> <b>{pick.label}</b> {pick.p}
          </span>
        )}
      </span>
    )
  }

  // İstanbul dışı saat diliminde: saatlerin yerel olduğunu belirten not (Home.timeZoneNote).
  const zone = timeZoneNote()

  return (
    <div className="match-groups">
      {zone && <p className="tz-note">{t('tz.note', { zone })}</p>}
      {groups.map(([league, items]) => {
        // Seçili maçın ligi ve arama sonuçları katlı olsa da açık gösterilir.
        const open = expandAll || !onToggleLeague || leagueOpen(league, shownFavorites, collapsedLeagues ?? new Set()) || items.some(m => m.id === selectedId)

        return (
        <div key={league} className="league">
          <h2 className="league-name">
            {onToggleLeague ? (
              <button type="button" className="league-toggle" aria-expanded={open} title={t('matches.leagueToggle')} onClick={() => onToggleLeague(league)}>
                <span>{leagueName(splitLeague(league).name, splitLeague(league).country)}{splitLeague(league).country && <small>{splitLeague(league).country}</small>}</span>
                <span className="league-count">{t('matches.leagueCount', { n: items.length })}</span>
                <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"><path d="m6 9 6 6 6-6" /></svg>
              </button>
            ) : leagueName(league)}
          </h2>
          {open && <ul>
            {items.map(m => {
              const live = isLive(m)
              // Canlı maçta anlık skor; bitmiş maçta (ör. dünün listesi) son skor ve saat yerine MS / UZ / PEN.
              const final = finalScore(m)
              const score = liveScore(m) ?? final

              return (
                <li key={m.id} className="match-row">
                  <a
                    href={matchPath(m.id)}
                    className={`match${m.id === selectedId ? ' is-selected' : ''}${goals.has(m.id) ? ' is-goal' : ''}`}
                    onClick={e => { if (isPlainClick(e)) onSelect(m.id) }}
                    aria-current={m.id === selectedId || undefined}
                  >
                    {live ? (
                      <span className="match-time match-live" aria-label={t('matches.live', { minute: minuteLabel(m, fetchedAt, now) })}>
                        {minuteLabel(m, fetchedAt, now)}
                      </span>
                    ) : final ? (
                      <span className="match-time match-ft" title={time(m.kickoff, locale)}>{finishedLabel(m)}</span>
                    ) : (
                      <span className="match-time">{time(m.kickoff, locale)}</span>
                    )}
                    <span className="match-teams">
                      <span className="match-team">{logo(m.homeTeamId, m.homeTeam)}<span>{m.homeTeam}{teamId(m.homeTeamId)}</span></span>
                      <span className="match-team">{logo(m.awayTeamId, m.awayTeam)}<span>{m.awayTeam}{teamId(m.awayTeamId)}</span></span>
                    </span>
                    {score && (
                      <span className={`match-score${final ? ' is-final' : ''}`} aria-label={t('matches.score', { home: score[0], away: score[1] })}>
                        <span>{score[0]}</span>
                        <span>{score[1]}</span>
                      </span>
                    )}
                    {/* Yüzdesi görünen satırda ayrıca işaret gerekmez. */}
                    {analyzedIds?.has(m.id) && !odds(m) && (
                      <span className="match-analyzed" title={t('matches.analyzed')} aria-label={t('matches.analyzed')}>✓</span>
                    )}
                    {odds(m)}
                  </a>
                  {/* Favori: satır bağlantısının kardeşi (bağlantı içinde düğme olmaz). Bitmiş maçta yalnızca favoriyse (çıkarmak için). */}
                  {onToggleFavorite && (!isFinished(m) || favoriteIds?.has(m.id)) && (
                    <FavoriteStar on={!!favoriteIds?.has(m.id)} guest={favoriteGuest} onToggle={() => onToggleFavorite(m.id)} />
                  )}
                </li>
              )
            })}
          </ul>}
        </div>
        )
      })}
    </div>
  )
}

// Logo; adres yoksa ya da yüklenemezse baş harf rozeti (renk takım adından: aynı takım hep aynı renk).
function TeamLogo({ src, name }: { src: string | null; name: string }) {
  const [failed, setFailed] = useState(false)
  if (src && !failed)
    return <img className="match-logo" src={src} alt="" loading="lazy" referrerPolicy="no-referrer" onError={() => setFailed(true)} onLoad={e => setFailed(isBlankImage(e.currentTarget))} />

  return <span className="match-ini" aria-hidden="true" style={{ background: `hsl(${initialsHue(name)} 45% 38%)` }}>{teamInitials(name)}</span>
}

// Favori yıldızı: dolu = favori. Kadrolar açıklanınca ve maç başlayınca bildirim gider (ilk dokunuşta izin istenir).
function FavoriteStar({ on, guest, onToggle }: { on: boolean; guest: boolean; onToggle: () => void }) {
  const { t } = useI18n()
  const label = t(guest ? 'guestFav.star' : on ? 'favorite.remove' : 'favorite.add')

  return (
    <button type="button" className={`match-fav${on ? ' is-on' : ''}${guest ? ' is-guest' : ''}`} onClick={onToggle} aria-pressed={guest ? undefined : on} title={label} aria-label={label}>
      <svg viewBox="0 0 24 24" aria-hidden="true" fill={on ? 'currentColor' : 'none'} stroke="currentColor" strokeWidth="1.8" strokeLinejoin="round">
        <path d="m12 3.2 2.7 5.5 6 .9-4.35 4.25 1.03 6L12 17l-5.38 2.85 1.03-6L3.3 9.6l6-.9z" />
      </svg>
    </button>
  )
}