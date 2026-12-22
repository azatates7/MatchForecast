import { useEffect, useRef, useState, type ChangeEvent, type KeyboardEvent } from 'react'
import { codeCaretStep, codeComplete, codeRest, editCode, isLongCode } from '../Home'
import { useI18n } from '../i18n/useI18n'

/*
 * Doğrulama kodu alanı: boş haneler ve tireler baştan görünür (" – – – – – "), karakterler geldikçe yerlerine oturur ("2– – – – – ").
 * Tek bir gerçek input'tur: yapıştırma, SMS / authenticator otomatik doldurma, Enter ve ekran okuyucu olağan çalışır; tireler üstteki maskededir (aria-hidden).
 * İmleç yazılan hanenin değil sıradaki boş hanenin başındadır (editCode). Kod dolunca gizlenir, sola çekilince yine görünür.
 * digitsOnly: yalnızca 6 haneli kod; değilse 8 karakterlik kurtarma kodu da yazılabilir. Angular karşılığı: code-input.ts
 */
export default function CodeInput({ value, onChange, digitsOnly = false, login = false }: {
  value: string; onChange: (code: string) => void; digitsOnly?: boolean; login?: boolean
}) {
  const { t } = useI18n()
  const field = useRef<HTMLInputElement>(null)
  const [atEnd, setAtEnd] = useState(true)

  useEffect(() => {
    const track = () => {
      const el = field.current
      if (el && document.activeElement === el)
        setAtEnd(el.selectionStart === el.value.length)
    }
    document.addEventListener('selectionchange', track)

    return () => document.removeEventListener('selectionchange', track)
  }, [])

  // Alan doğrudan da yazılır: React aynı değeri yeniden yazmaz, imleç verilen yerde kalır.
  const write = (e: ChangeEvent<HTMLInputElement>) => {
    const el = e.target
    const next = editCode(el.value, el.selectionStart ?? el.value.length, value, digitsOnly, (e.nativeEvent as InputEvent).inputType === 'deleteContentForward')
    el.value = next.code
    el.setSelectionRange(next.caret, next.caret)
    setAtEnd(next.caret === next.code.length)
    onChange(next.code)
  }

  const step = (e: KeyboardEvent<HTMLInputElement>) => {
    const el = e.currentTarget
    if ((e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') || e.shiftKey || e.ctrlKey || e.metaKey || e.altKey || el.selectionStart !== el.selectionEnd)
      return

    e.preventDefault()
    const caret = codeCaretStep(el.selectionStart ?? 0, el.value.length, e.key === 'ArrowLeft' ? -1 : 1)
    el.setSelectionRange(caret, caret)
    setAtEnd(caret === el.value.length)
  }

  return (
    <span className={`code-box${isLongCode(value) ? ' is-long' : ''}${codeComplete(value) && atEnd ? ' is-complete' : ''}`}>
      <input ref={field} type="text" className={login ? 'code-input' : 'code-input search'} autoComplete="one-time-code" inputMode={digitsOnly ? 'numeric' : undefined}
        pattern={digitsOnly ? '\\d(–\\d){5}' : undefined} autoCapitalize="characters" spellCheck={false}
        required={login} autoFocus={login} aria-label={t('auth.code')} value={value} onChange={write} onKeyDown={step} />
      <span className="code-mask" aria-hidden="true"><span>{value}</span>{codeRest(value)}</span>
    </span>
  )
}
