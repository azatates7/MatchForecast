import { useEffect, useMemo, useState, type CSSProperties } from 'react'
import type { MatchEvent, MatchSummary } from '../types'
import { getMatchEvents, getMatchLineups } from '../api'
import { useI18n } from '../i18n/useI18n'
import { isFinished, isLive, timelineRows, type TimelineIcon, type TimelinePlayer } from './MatchStatus'
import { toLineupView, transfermarktUrl, type LineupView } from '../Absences'
import { visibleInterval } from '../Visibility'
import {
  benchAt, commentary, eventHalf, filterCommentary, flowMarkers, halftimePct, isEventPlayer, lineupAt,
  type CommentaryFilter, type CommentaryPart, type FlowPlayer
} from '../MatchFlow'

// Olayları oynatırken bir olaydan sonrakine geçiş süresi.
const PLAY_STEP_MS = 1600

// Canlı maçta olaylar bu aralıkla yeniden sorulur (backend 60 sn önbellekler; maç başına dakikada en fazla 1 API isteği).
const EVENTS_REFRESH_MS = 60_000

/*
 * Canlı / bitmiş maçın olayları üç görünümde: Maç akışı (zaman şeridi + seçili dakikadaki saha), Anlatım (olaylardan kalıp cümleler) ve Olay çizelgesi (iki yanlı liste).
 * Yalnızca canlı veya bitmiş maçta gösterilir; canlıda dakikada bir yenilenir ve şerit son olayı izler (kullanıcı bir olay seçmediyse). Hata olursa bölüm sessizce gizlenir.
 * Saha resmi 11 ve dizilişten çizilir (/lineups; canlıda açıklanmadıysa olaylarla birlikte yeniden sorulur); resmi 11 yoksa yalnızca şerit gösterilir. Angular karşılığı: frontend-angular/src/app/core/match-events.ts
 */
export default function MatchEvents({ match }: { match: MatchSummary }) {
  const { t, lang } = useI18n()
  const [events, setEvents] = useState<MatchEvent[] | null>(null)
  const [lineups, setLineups] = useState<LineupView[]>([])
  // Seçili olay; null iken son olay (canlıda yeni olay gelince onu izler).
  const [selected, setSelected] = useState<number | null>(null)
  const [view, setView] = useState<'commentary' | 'timeline'>('commentary')
  const [filter, setFilter] = useState<CommentaryFilter>('all')
  const active = isLive(match) || isFinished(match)
  const live = isLive(match)

  useEffect(() => {
    setEvents(null)
    setSelected(null)
    setLineups([])
    if (!active) return
    let cancelled = false
    let haveLineups = false
    const load = () => {
      getMatchEvents(match.id).then(e => { if (!cancelled) setEvents(e) }).catch(() => { /* bölüm gizli kalır */ })
      // Resmi 11 bir kez alınınca değişmez; alınamadıysa (henüz açıklanmadı / hata) sonraki yenilemede tekrar sorulur.
      if (!haveLineups)
        getMatchLineups(match.id).then(l => {
          if (cancelled || l.length < 2) return
          haveLineups = true
          setLineups(l.map(toLineupView))
        }).catch(() => { /* saha gösterilmez */ })
    }
    load()
    const stopPolling = live ? visibleInterval(load, EVENTS_REFRESH_MS) : undefined
    return () => { cancelled = true; stopPolling?.() }
  }, [match.id, active, live])

  // Dil değişince cümleler yeniden yazılır.
  const items = useMemo(() => (events ? commentary(match, events, t) : []), [match, events, t, lang])

  if (!active || events === null) return null
  const index = Math.min(selected ?? events.length - 1, events.length - 1)
  const rows = timelineRows(match, events)

  return (
    <>
      {events.length > 0 && (
        <MatchFlowView match={match} events={events} lineups={lineups} index={index} items={items} onSelect={setSelected} />
      )}
      <section className="events" data-section="commentary">
        <div className="events-head">
          <h3 className="section-title">{t(view === 'commentary' ? 'commentary.title' : 'events.title')}</h3>
          <div className="seg" role="group">
            <button type="button" className={view === 'commentary' ? 'is-on' : ''} aria-pressed={view === 'commentary'} onClick={() => setView('commentary')}>{t('commentary.title')}</button>
            <button type="button" className={view === 'timeline' ? 'is-on' : ''} aria-pressed={view === 'timeline'} onClick={() => setView('timeline')}>{t('events.title')}</button>
          </div>
        </div>
        {events.length === 0 && <p className="absences-note events-empty">{t('events.empty')}</p>}
        {view === 'commentary' ? (
          <>
            <div className="seg commentary-filter" role="group">
              {(['all', 'important', 'goals'] as const).map(f => (
                <button key={f} type="button" className={filter === f ? 'is-on' : ''} aria-pressed={filter === f} onClick={() => setFilter(f)}>{t(`commentary.${f}`)}</button>
              ))}
            </div>
            <ol className="commentary">
              {filterCommentary(items, filter).map(i => i.kind === 'divider'
                ? <li key={i.key} className="commentary-divider">{i.text}</li>
                : (
                  <li key={i.key} className={`commentary-row${i.goal ? ' is-goal' : ''}${i.index === index ? ' is-selected' : ''}`}>
                    <button type="button" className="commentary-minute" onClick={() => setSelected(i.index)}>{i.minute}</button>
                    <EventIcon icon={i.icon} />
                    <span className="commentary-text"><Parts parts={i.parts} /></span>
                    {i.score && <span className="commentary-score">{i.score}</span>}
                  </li>
                ))}
            </ol>
            <p className="flow-source">{t('commentary.source')}</p>
          </>
        ) : (
          <ol className="events-timeline">
            {rows.map(r => r.kind === 'divider'
              ? <li key={r.key} className="event-divider"><span>{r.label}</span></li>
              : (
                <li key={r.key} className={`event-row side-${r.side}${r.goal ? ' is-goal' : ''}`}>
                  <span className="event-minute">{r.minute}</span>
                  <span className="event-card">
                    <EventIcon icon={r.icon} />
                    <span className="event-text">
                      {r.score && <span className="event-score">{r.score}</span>}
                      <span className="event-main">{r.icon === 'sub' && <span className="ev-in" aria-label={t('events.subIn')}>▲ </span>}<EventName text={r.main} player={r.mainPlayer} /></span>
                      {r.sub && <span className="event-sub">{r.icon === 'sub' && <span className="ev-out" aria-label={t('events.subOut')}>▼ </span>}<EventName text={r.sub} player={r.subPlayer} /></span>}
                    </span>
                  </span>
                </li>
              ))}
          </ol>
        )}
      </section>
    </>
  )
}

type FlowProps = {
  match: MatchSummary
  events: MatchEvent[]
  lineups: LineupView[]
  index: number
  items: ReturnType<typeof commentary>
  onSelect: (index: number) => void
}

/*
 * Maç akışı: olaylar zaman şeridinde (ev sahibi üstte, deplasman altta), önceki / sonraki olay ve oynatma; seçili olayın cümlesi ve o andaki saha (değişiklikler uygulanmış, atılan oyuncu soluk, olaydaki oyuncu vurgulu).
 */
function MatchFlowView({ match, events, lineups, index, items, onSelect }: FlowProps) {
  const { t } = useI18n()
  const [playing, setPlaying] = useState(false)
  const markers = flowMarkers(match, events)
  const current = events[index]
  const item = items.find(i => i.kind === 'event' && i.index === index)
  const official = lineups.filter(l => l.kind === 'Official')
  const home = official.find(l => l.team === match.homeTeam)
  const away = official.find(l => l.team === match.awayTeam)
  const homeAt = home ? lineupAt(home, 'home', events, index) : null
  const awayAt = away ? lineupAt(away, 'away', events, index) : null
  const half = eventHalf(current)

  // Oynatma: sondaysa baştan başlar, son olayda durur.
  useEffect(() => {
    if (!playing)
      return

    const timer = setInterval(() => {
      onSelect(index + 1 < events.length ? index + 1 : index)
      if (index + 1 >= events.length - 1)
        setPlaying(false)
    }, PLAY_STEP_MS)

    return () => clearInterval(timer)
  }, [playing, index, events.length, onSelect])

  const play = () => {
    if (!playing && index >= events.length - 1)
      onSelect(0)

    setPlaying(!playing)
  }
  const goHalf = (h: 1 | 2) => {
    const at = events.findIndex(e => eventHalf(e) === h)
    if (at >= 0) { setPlaying(false); onSelect(at) }
  }

  return (
    <section className="flow" data-section="flow">
      <h3 className="section-title">{t('flow.title')}</h3>
      <div className="flow-layout">
        {homeAt && awayAt
          ? (
            <div className="flow-pitch" aria-hidden="true">
              <i className="flow-line flow-mid" /><i className="flow-line flow-circle" /><i className="flow-line flow-box is-home" /><i className="flow-line flow-box is-away" />
              <Spots players={homeAt} side="home" event={current} />
              <Spots players={awayAt} side="away" event={current} />
            </div>
          )
          : <p className="absences-note">{t('flow.noLineup')}</p>}
        {home && away && homeAt && awayAt && (home.substitutes.length > 0 || away.substitutes.length > 0) && (
          // Yedekler: seçili olaya kadar oyuna girenler işaretli.
          <div className="flow-bench">
            {[{ view: home, side: 'home' as const }, { view: away, side: 'away' as const }].map(({ view, side }) => (
              <div key={side}>
                <h4 className="lineup-bench-title">{t('flow.bench', { team: view.team })}</h4>
                <ul className="lineup-bench-list">
                  {benchAt(view, side, events, index).map(b => (
                    <li key={b.playerId ?? b.name} className={b.entered ? 'is-in' : ''} title={b.entered ? t('flow.entered') : undefined}>
                      <span className="lineup-number">{b.number ?? ''}</span>
                      <span>{b.entered && <span className="ev-in">▲ </span>}{b.name}</span>
                    </li>
                  ))}
                </ul>
              </div>
            ))}
          </div>
        )}
        <div className="flow-strip">
          <div className="flow-legend"><span>{t('flow.homeEvents', { team: match.homeTeam })}</span><span>{t('flow.awayEvents', { team: match.awayTeam })}</span></div>
          <div className="flow-track">
            <span className="flow-rail" />
            <span className="flow-fill" style={{ width: `${markers[index].pct}%` }} />
            <span className="flow-ht" style={{ left: `${halftimePct(match, events)}%` }} />
            {markers.map(mk => (
              <button key={mk.index} type="button" title={mk.minute}
                className={`flow-marker side-${mk.side}${mk.index === index ? ' is-on' : ''}`}
                style={{ left: `${mk.pct}%`, '--level': mk.level } as CSSProperties}
                onClick={() => { setPlaying(false); onSelect(mk.index) }}>
                <EventIcon icon={mk.icon} />
              </button>
            ))}
            <span className="flow-knob" style={{ left: `${markers[index].pct}%` }} />
          </div>
          <div className="flow-controls">
            <button type="button" className="flow-btn" aria-label={t('flow.prev')} disabled={index === 0} onClick={() => { setPlaying(false); onSelect(index - 1) }}>‹</button>
            <button type="button" className="flow-btn" aria-label={t(playing ? 'flow.pause' : 'flow.play')} onClick={play}>{playing ? '❚❚' : '▶'}</button>
            <button type="button" className="flow-btn" aria-label={t('flow.next')} disabled={index >= events.length - 1} onClick={() => { setPlaying(false); onSelect(index + 1) }}>›</button>
            <span className="flow-minute">{markers[index].minute}</span>
            <span className="seg">
              <button type="button" className={half === 1 ? 'is-on' : ''} onClick={() => goHalf(1)}>{t('flow.firstHalf')}</button>
              <button type="button" className={half === 2 ? 'is-on' : ''} onClick={() => goHalf(2)}>{t('flow.secondHalf')}</button>
            </span>
          </div>
          {item && item.kind === 'event' && (
            <p className={`flow-now${item.goal ? ' is-goal' : ''}`}>
              <b>{item.minute}</b> <EventIcon icon={item.icon} /> <span><Parts parts={item.parts} /></span>
            </p>
          )}
          <p className="flow-source">{t('flow.note')}</p>
        </div>
      </div>
    </section>
  )
}

// Sahadaki oyuncular: konum CSS değişkenleriyle (yatay sahada --hx/--hy, dar ekranda dikey sahada --vx/--vy).
function Spots({ players, side, event }: { players: FlowPlayer[]; side: 'home' | 'away'; event: MatchEvent | undefined }) {
  return (
    <>
      {players.map(p => (
        <span key={`${side}-${p.playerId ?? p.name}`}
          className={`flow-spot side-${side}${p.sentOff ? ' is-off' : ''}${p.subbedIn ? ' is-in' : ''}${isEventPlayer(p, event, side) ? ' is-active' : ''}`}
          style={{ '--hx': `${p.hx}%`, '--hy': `${p.hy}%`, '--vx': `${p.vx}%`, '--vy': `${p.vy}%` } as CSSProperties}>
          <b>{p.number ?? p.initials}</b>
          <em>{shortName(p.name)}</em>
        </span>
      ))}
    </>
  )
}

// Sahada kısa ad: "Kylian Mbappé" → "K. Mbappé"; tek kelime ya da zaten kısaltılmış ad olduğu gibi.
const shortName = (name: string) => {
  const words = name.trim().split(/\s+/)

  return words.length < 2 || words[0].endsWith('.') ? name : `${words[0][0]}. ${words.slice(1).join(' ')}`
}

// Anlatım cümlesi: oyuncu adları Transfermarkt bağlantısı.
function Parts({ parts }: { parts: CommentaryPart[] }) {
  return <>{parts.map((p, i) => ('text' in p ? <span key={i}>{p.text}</span> : <EventName key={i} text={p.player} player={{ name: p.player, id: p.id }} />))}</>
}

// Oyuncu adı tıklanınca Transfermarkt sayfası yeni sekmede açılır (kadrodaki fotoğraflarla aynı yönlendirme); oyuncu değilse düz metin.
function EventName({ text, player }: { text: string; player: TimelinePlayer | null }) {
  const { t, locale } = useI18n()
  if (!player) return <>{text}</>
  return (
    <a className="event-player" href={transfermarktUrl('player', player.id, player.name, locale)} target="_blank" rel="noopener noreferrer"
      title={t('links.transfermarkt', { name: player.name })}>{text}</a>
  )
}

function EventIcon({ icon }: { icon: TimelineIcon }) {
  const { t } = useI18n()
  switch (icon) {
    case 'goal': return <span className="event-icon" aria-hidden="true">⚽</span>
    case 'missedPenalty': return <span className="event-icon ev-miss" title={t('events.missedPenalty')}>✕</span>
    case 'yellow': return <span className="event-icon" title={t('events.yellow')}><span className="ev-card is-yellow" /></span>
    case 'red': return <span className="event-icon" title={t('events.red')}><span className="ev-card is-red" /></span>
    case 'secondYellow':
      return <span className="event-icon" title={t('events.secondYellow')}><span className="ev-card is-yellow" /><span className="ev-card is-red" /></span>
    case 'sub': return <span className="event-icon" aria-hidden="true">⇅</span>
    default: return <span className="event-icon"><span className="ev-var">{t('events.var')}</span></span>
  }
}