import { useEffect, useRef, useState, type FormEvent } from 'react'
import { askAi } from '../api'
import { matchHash } from '../MatchRoute'
import type { AskSource, MatchSummary } from '../types'
import { useI18n } from '../i18n/useI18n'

/*
 * "Bana Sor": üst bardaki düğme ("Canlı"nın solunda; telefonda alt menüdeki sekme) ve sağ altta açılan sohbet penceresi.
 * - Cevaplar kayıtlı analizlerden gelir (backend AskService); altında dayandığı maçlar bağlantı olarak yazılır.
 * - matchId: ekranda açık maç ("Bu maç ne olur ?"). Açık maç yoksa son cevabın maçı gönderilir; "peki kim eksik ?" gibi devam soruları onu kasteder.
 * - match: açık maçın takımları üstte seçilebilir; seçilen takım soruyla birlikte gider. Seçim yalnızca o maç için geçerlidir.
 * - Konuşma yalnızca bu sayfada tutulur; pencere kapanınca silinmez, "Yeni sohbet" ile ya da sayfa yenilenince silinir. Esc ile kapanır.
 * Angular karşılığı: frontend-angular/src/app/components/ask-panel.ts
 */
interface Message { from: 'user' | 'ai'; text: string; sources?: AskSource[]; error?: boolean }

type Side = 'home' | 'away'

interface Props {
  matchId: number | null
  // Açık maçın bilgisi; henüz yüklenmediyse ya da maç açık değilse null.
  match: MatchSummary | null
  open: boolean
  onOpenChange: (open: boolean) => void
}

export default function AskPanel({ matchId, match, open, onOpenChange }: Props) {
  const { t } = useI18n()
  const [question, setQuestion] = useState('')
  const [messages, setMessages] = useState<Message[]>([])
  const [busy, setBusy] = useState(false)
  const [picked, setPicked] = useState<{ id: number; side: Side } | null>(null)
  // Yeni sohbet açılınca artar: önceki sohbetin geç gelen cevabı yeni sohbete yazılmaz.
  const chat = useRef(0)
  const log = useRef<HTMLDivElement>(null)
  const field = useRef<HTMLInputElement>(null)
  const chip = useRef<HTMLButtonElement>(null)

  useEffect(() => { if (open) field.current?.focus() }, [open])
  useEffect(() => { log.current?.scrollTo({ top: log.current.scrollHeight }) }, [messages, busy, open])

  const close = () => {
    onOpenChange(false)
    // Üst bardaki düğme telefonda gizlidir; odak alt menüdeki sekmeye döner.
    requestAnimationFrame(() => (chip.current?.offsetParent ? chip.current : document.getElementById('tab-ask'))?.focus())
  }

  const teams = match && match.id === matchId ? { home: match.homeTeam, away: match.awayTeam } : null
  const side = teams && picked?.id === matchId ? picked.side : null
  const team = teams && side ? teams[side] : null

  const startNew = () => {
    chat.current += 1
    setMessages([])
    setQuestion('')
    setPicked(null)
    setBusy(false)
    field.current?.focus()
  }

  const pick = (next: Side) => {
    if (matchId !== null)
      setPicked(side === next ? null : { id: matchId, side: next })

    field.current?.focus()
  }

  const ask = async (text: string) => {
    const trimmed = text.trim()
    if (trimmed.length < 2 || busy)
      return

    const id = chat.current
    const last = [...messages].reverse().find(m => m.sources?.length)?.sources?.[0].fixtureId ?? null
    setMessages(list => [...list, { from: 'user', text: team && !trimmed.includes(team) ? `${team}: ${trimmed}` : trimmed }])
    setQuestion('')
    setBusy(true)
    try {
      const { answer, sources } = await askAi(trimmed, matchId ?? last, side)
      if (id === chat.current)
        setMessages(list => [...list, { from: 'ai', text: answer, sources }])
    } catch (e) {
      if (id === chat.current)
        setMessages(list => [...list, { from: 'ai', text: (e as Error).message || t('ask.failed'), error: true }])
    } finally {
      if (id === chat.current)
        setBusy(false)
    }
  }

  const submit = (e: FormEvent) => {
    e.preventDefault()
    void ask(question)
  }

  const suggestions = team ? [t('ask.suggest.teamMissing', { team }), t('ask.suggest.teamForm', { team })]
    : matchId === null ? [t('ask.suggest.today'), t('ask.suggest.best')]
      : [t('ask.suggest.match'), t('ask.suggest.missing')]

  return (
    <>
      <button type="button" ref={chip} className={`top-chip ask-chip${open ? ' is-active' : ''}`} aria-expanded={open} aria-controls="ask-panel"
        onClick={() => (open ? close() : onOpenChange(true))}>
        <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
          <path d="M20 11.5a7.5 7.5 0 0 1-11 6.6L4 19.5l1.4-4.6A7.5 7.5 0 1 1 20 11.5Z" />
        </svg>
        {t('ask.open')}
      </button>
      {open && (
        <section id="ask-panel" className="ask-panel" role="dialog" aria-labelledby="ask-title" onKeyDown={e => { if (e.key === 'Escape') close() }}>
          <header className="ask-head">
            <h2 id="ask-title">{t('ask.title')}</h2>
            {messages.length > 0 && <button type="button" className="cache-btn ask-new" onClick={startNew}>+ {t('ask.new')}</button>}
            <button type="button" className="cache-btn" onClick={close} aria-label={t('ask.close')}>✕</button>
          </header>
          {teams && (
            <div className="ask-match">
              <p>{t('ask.about')}</p>
              <div className="ask-teams" role="group" aria-label={t('ask.team')}>
                {(['home', 'away'] as const).map(s => (
                  <button type="button" key={s} aria-pressed={side === s} title={teams[s]} onClick={() => pick(s)}>{teams[s]}</button>
                ))}
              </div>
            </div>
          )}
          <div className="ask-log" ref={log} role="log" aria-live="polite" aria-busy={busy}>
            {messages.length === 0 && (
              <>
                {!teams && <p className="ask-intro">{t('ask.intro')}</p>}
                <div className="ask-suggest">
                  {suggestions.map(s => <button type="button" key={s} onClick={() => void ask(s)}>{s}</button>)}
                </div>
              </>
            )}
            {messages.map((m, i) => (
              <div key={i} className={`ask-msg is-${m.from}${m.error ? ' is-error' : ''}`}>
                <p>{m.text}</p>
                {!!m.sources?.length && (
                  <ul className="ask-sources" aria-label={t('ask.sources')}>
                    {m.sources.map(s => <li key={s.fixtureId}><a href={matchHash(s.fixtureId)}>{s.match}</a> · {t(`ask.source.${s.kind}`)}</li>)}
                  </ul>
                )}
              </div>
            ))}
            {busy && <p className="ask-intro pulse">{t('ask.thinking')}</p>}
          </div>
          <form className="ask-form" onSubmit={submit}>
            <input ref={field} type="text" maxLength={300} autoComplete="off" placeholder={t('ask.placeholder')} aria-label={t('ask.placeholder')}
              value={question} onChange={e => setQuestion(e.target.value)} />
            <button type="submit" className="ask-send" disabled={busy || question.trim().length < 2}>{t('ask.send')}</button>
          </form>
          <p className="ask-note">{t('ask.note')}</p>
        </section>
      )}
    </>
  )
}
