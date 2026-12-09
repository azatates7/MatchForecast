import type { MatchSummary } from '../types'
import { groupByLeague, isFinished, isLive, liveScore, minuteLabel } from './MatchStatus'
import { useI18n } from '../i18n/useI18n'
import { teamLogo } from '../Absences'
import { timeZoneNote } from '../Home'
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
}

/*
 * Dünden devam eden maç: başlama günü listenin gününden önce (backend MatchDay, gece 06:00'ya kadar ve yalnızca bitmemişken
 * ekler). Başlama saati API'den İstanbul ofsetiyle gelir ("2026-12-08T23:00:00+03:00"), ilk 10 karakter günüdür.
 * Satırda başlama saati yerine canlı dakika / İY zaten gösterilir; bitince bir sonraki yenilemede listeden düşer.
 */
const carriedOver = (m: MatchSummary, day?: string) => !!day && m.kickoff.slice(0, 10) < day

const time = (iso: string, locale: string) =>
  new Date(iso).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })

export default function MatchList({ matches, loading, error, selectedId, onSelect, fetchedAt, now, emptyText, analyzedIds, showTeamIds, favoriteIds, onToggleFavorite, favoriteGuest = false, day }: Props) {
  const { t, locale } = useI18n()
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
  if (error) return <p className="note note-error">{error}</p>
  if (matches.length === 0) return <p className="note">{emptyText ?? t('matches.empty')}</p>

  // Lig bazında grupla (Süper Lig en üstte), sıralama API'den gelen başlama saatine göre korunur. Dünden devam eden maçı
  // olan lig her şeyin üstüne alınır (sıralama kararlı: diğer ligler kendi sırasında kalır).
  const groups = groupByLeague(matches)
    .sort((a, b) => Number(b[1].some(m => carriedOver(m, day))) - Number(a[1].some(m => carriedOver(m, day))))
  const teamId = (id?: number | null) => showTeamIds && id != null
    && <span className="team-id" title={t('matches.teamIdTitle')}>#{id}</span>
  // Takım logosu (API-Football id'sinden); yoksa ya da yüklenemezse yer kaplamadan gizlenir.
  const logo = (id?: number | null) => {
    const src = teamLogo(id)
    return src && <img className="match-logo" src={src} alt="" loading="lazy" referrerPolicy="no-referrer"
      onError={e => { e.currentTarget.style.visibility = 'hidden' }} />
  }

  // İstanbul dışı saat diliminde: saatlerin yerel olduğunu belirten not (Home.timeZoneNote).
  const zone = timeZoneNote()

  return (
    <div className="match-groups">
      {zone && <p className="tz-note">{t('tz.note', { zone })}</p>}
      {groups.map(([league, items]) => (
        <div key={league} className="league">
          <h2 className="league-name">{league}</h2>
          <ul>
            {items.map(m => {
              const live = isLive(m)
              const score = liveScore(m)
              return (
                <li key={m.id}>
                  <button
                    type="button"
                    className={`match${m.id === selectedId ? ' is-selected' : ''}${goals.has(m.id) ? ' is-goal' : ''}`}
                    onClick={() => onSelect(m.id)}
                    aria-pressed={m.id === selectedId}
                  >
                    {live ? (
                      <span className="match-time match-live" aria-label={t('matches.live', { minute: minuteLabel(m, fetchedAt, now) })}>
                        {minuteLabel(m, fetchedAt, now)}
                      </span>
                    ) : (
                      <span className="match-time">{time(m.kickoff, locale)}</span>
                    )}
                    <span className="match-teams">
                      <span className="match-team">{logo(m.homeTeamId)}<span>{m.homeTeam}{teamId(m.homeTeamId)}</span></span>
                      <span className="match-team">{logo(m.awayTeamId)}<span>{m.awayTeam}{teamId(m.awayTeamId)}</span></span>
                    </span>
                    {score && (
                      <span className="match-score" aria-label={t('matches.score', { home: score[0], away: score[1] })}>
                        <span>{score[0]}</span>
                        <span>{score[1]}</span>
                      </span>
                    )}
                    {analyzedIds?.has(m.id) && (
                      <span className="match-analyzed" title={t('matches.analyzed')} aria-label={t('matches.analyzed')}>✓</span>
                    )}
                  </button>
                  {/* Favori: satır düğmesinin kardeşi (düğme içinde düğme olmaz). Bitmiş maçta yalnızca favoriyse (çıkarmak için). */}
                  {onToggleFavorite && (!isFinished(m) || favoriteIds?.has(m.id)) && (
                    <FavoriteStar on={!!favoriteIds?.has(m.id)} guest={favoriteGuest} onToggle={() => onToggleFavorite(m.id)} />
                  )}
                </li>
              )
            })}
          </ul>
        </div>
      ))}
    </div>
  )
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