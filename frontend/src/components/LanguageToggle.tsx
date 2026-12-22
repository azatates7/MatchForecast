import { useEffect, useRef, useState } from 'react'
import { LANGS, type Lang } from '../i18n/i18n'
import { useI18n } from '../i18n/useI18n'

/*
 * Dil seçici (giriş ekranı ve hesap menüsü): tek düğme, üzerinde seçili dilin kodu (TR / EN) yazar. Tıklayınca dil listesi açılır, seçili dilde ✓ görünür.
 * Liste dışına tıklamak ya da Esc listeyi kapatır; seçim localStorage'da saklanır. Dil eklemek için LANGS ve LANG_NAMES'e satır eklemek yeter.
 * Site adı da dile göre değişir: TR -> "Maç Analiz", EN -> "Match Forecast", DE -> "Spielanalyse".
 * Angular karşılığı: frontend-angular/src/app/components/language-toggle.ts
 */
const LANG_NAMES: Record<Lang, string> = { tr: 'Türkçe', en: 'English', de: 'Deutsch' }

export default function LanguageToggle() {
  const { lang, setLang, t } = useI18n()
  const [open, setOpen] = useState(false)
  const root = useRef<HTMLDivElement>(null)
  const button = useRef<HTMLButtonElement>(null)

  useEffect(() => {
    if (!open)
      return

    const onPointer = (e: PointerEvent) => { if (!root.current?.contains(e.target as Node)) setOpen(false) }
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape')
        return

      setOpen(false)
      button.current?.focus()
    }
    document.addEventListener('pointerdown', onPointer)
    document.addEventListener('keydown', onKey)

    return () => {
      document.removeEventListener('pointerdown', onPointer)
      document.removeEventListener('keydown', onKey)
    }
  }, [open])

  const choose = (l: Lang) => {
    setLang(l)
    setOpen(false)
    button.current?.focus()
  }

  return (
    <div className="lang-menu" ref={root}>
      <button ref={button} type="button" className="lang-menu-btn" aria-haspopup="listbox" aria-expanded={open}
        aria-label={`${t('lang.label')}: ${LANG_NAMES[lang]}`} title={t('lang.label')} onClick={() => setOpen(v => !v)}>
        <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round">
          <circle cx="12" cy="12" r="9" /><path d="M3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18" />
        </svg>
        <span>{lang.toUpperCase()}</span>
        <svg className="lang-chev" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
          <path d="M6 9l6 6 6-6" />
        </svg>
      </button>
      {open && (
        <ul className="lang-pop" role="listbox" aria-label={t('lang.label')}>
          {LANGS.map(l => (
            <li key={l} role="presentation">
              <button type="button" role="option" aria-selected={l === lang} className={`lang-opt${l === lang ? ' is-active' : ''}`} onClick={() => choose(l)}>
                <span>{LANG_NAMES[l]}</span>
                <span className="lang-opt-code">
                  {l.toUpperCase()}
                  {l === lang && (
                    <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2.4" strokeLinecap="round" strokeLinejoin="round"><path d="M5 12l5 5 9-10" /></svg>
                  )}
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}