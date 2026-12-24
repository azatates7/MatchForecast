import { useEffect, useRef, useState, type FormEvent } from 'react'
import { askAi } from '../api'
import { isPlainClick, matchPath, navigate } from '../MatchRoute'
import type { AskSource, MatchSummary } from '../types'
import { useI18n } from '../i18n/useI18n'

/*
 * "Bana Sor": üst bardaki düğme ("Canlı"nın solunda; telefonda alt menüdeki sekme) ve sağ altta açılan sohbet penceresi.
 * - Cevaplar kayıtlı analizlerden gelir (backend AskService); altında dayandığı maçlar bağlantı olarak yazılır.
 * - matchId: ekranda açık maç ("Bu maç ne olur ?"). Açık maç yoksa son cevabın maçı gönderilir; "peki kim eksik ?" gibi devam soruları onu kasteder.
 * - match: açık maçın adı üstte yalnızca okunur ("Sporting CP – Estoril"). Soruda başka bir takım yazılırsa backend o takımın maçına bakar.
 * - Konuşma yalnızca bu sayfada tutulur; pencere kapanınca silinmez. "Yeni sohbet" ile, başka bir maç açılınca ya da sayfa yenilenince silinir. Esc ile kapanır.
 * Angular karşılığı: frontend-angular/src/app/components/ask-panel.ts
 */
interface Message { from: 'user' | 'ai'; text: string; sources?: AskSource[]; error?: boolean }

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
  // Yeni sohbet açılınca artar: önceki sohbetin geç gelen cevabı yeni sohbete yazılmaz.
  const chat = useRef(0)
  // Sohbetin ait olduğu maç: en son açılan. Maç kapatılıp aynısı yeniden açılırsa sohbet kalır.
  const chatMatch = useRef(matchId)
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

  const matchName = match && match.id === matchId ? `${match.homeTeam} – ${match.awayTeam}` : null

  const reset = () => {
    chat.current += 1
    setMessages([])
    setQuestion('')
    setBusy(false)
  }

  useEffect(() => {
    if (matchId === null || matchId === chatMatch.current)
      return

    chatMatch.current = matchId
    reset()
  }, [matchId])

  const startNew = () => {
    reset()
    field.current?.focus()
  }

  const ask = async (text: string) => {
    const trimmed = text.trim()
    if (trimmed.length < 2 || busy)
      return

    const id = chat.current
    const last = [...messages].reverse().find(m => m.sources?.length)?.sources?.[0].fixtureId ?? null
    setMessages(list => [...list, { from: 'user', text: trimmed }])
    setQuestion('')
    setBusy(true)
    try {
      const { answer, sources } = await askAi(trimmed, matchId ?? last)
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

  const suggestions = matchId === null ? [t('ask.suggest.today'), t('ask.suggest.best')] : [t('ask.suggest.match'), t('ask.suggest.missing')]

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
          {matchName && (
            <div className="ask-match">
              <strong>{matchName}</strong>
              <p>{t('ask.about')}</p>
            </div>
          )}
          <div className="ask-log" ref={log} role="log" aria-live="polite" aria-busy={busy}>
            {messages.length === 0 && (
              <>
                {!matchName && <p className="ask-intro">{t('ask.intro')}</p>}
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
                    {m.sources.map(s => (
                      <li key={s.fixtureId}>
                        <a href={matchPath(s.fixtureId)} onClick={e => { if (isPlainClick(e)) navigate(matchPath(s.fixtureId)) }}>{s.match}</a> · {t(`ask.source.${s.kind}`)}
                      </li>
                    ))}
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
