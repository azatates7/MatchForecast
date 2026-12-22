import { codeRest, formatCode, isLongCode } from '../Home'
import { useI18n } from '../i18n/useI18n'

/*
 * Doğrulama kodu alanı: boş haneler ve tireler baştan görünür (" – – – – – "), karakterler geldikçe yerlerine oturur ("2– – – – – ").
 * Tek bir gerçek input'tur: yapıştırma, SMS / authenticator otomatik doldurma ve ekran okuyucu olağan çalışır; tireler üstteki maskededir (aria-hidden).
 * digitsOnly: yalnızca 6 haneli kod; değilse 8 karakterlik kurtarma kodu da yazılabilir. Angular karşılığı: code-input.ts
 */
export default function CodeInput({ value, onChange, digitsOnly = false, login = false }: {
  value: string; onChange: (code: string) => void; digitsOnly?: boolean; login?: boolean
}) {
  const { t } = useI18n()

  return (
    <span className={`code-box${isLongCode(value) ? ' is-long' : ''}`}>
      <input type="text" className={login ? 'code-input' : 'code-input search'} autoComplete="one-time-code" inputMode={digitsOnly ? 'numeric' : undefined}
        pattern={digitsOnly ? '\\d(–\\d){5}' : undefined} autoCapitalize="characters" spellCheck={false} maxLength={digitsOnly ? 11 : 15}
        required={login} autoFocus={login} aria-label={t('auth.code')} value={value} onChange={e => onChange(formatCode(e.target.value, digitsOnly))} />
      <span className="code-mask" aria-hidden="true"><span>{value}</span>{codeRest(value)}</span>
    </span>
  )
}
