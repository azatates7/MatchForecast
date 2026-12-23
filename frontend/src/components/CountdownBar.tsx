import type { CountdownView } from '../Countdown'
import { useI18n } from '../i18n/useI18n'

/*
 * Maça kalan süre (OSM tarzı): sol üst köşede süre rozeti, altında analizin tipini yazan renkli çubuk (ana sayfa kartında compact: tek satır). Rozet, saran karta göre konumlanır (.has-countdown). 12 saatten uzak maçta rozet, analizi hazır olmayan bugünkü maçta çubuk yoktur.
 * Süre ve aşama Countdown.ts > countdownView'den gelir. Maç başlayınca ikisi de gösterilmez.
 * Angular karşılığı: frontend-angular/src/app/components/countdown-bar.ts
 */
interface Props {
  view: CountdownView
  compact?: boolean
}

export default function CountdownBar({ view, compact = false }: Props) {
  const { t } = useI18n()

  return (
    <>
      {view.left && (
        <span className={`countdown-badge is-${view.kind}`} role="img" aria-label={view.label ?? undefined} title={view.label ?? undefined}>
          <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
            <circle cx="12" cy="12" r="9" /><path d={view.kind === 'lineup' ? 'm8 12.5 2.7 2.7L16 9.6' : 'M12 7v5l3 2'} />
          </svg>
          {view.left}
        </span>
      )}
      {view.text && (
        <span className={`countdown-bar is-${view.kind}${compact ? ' is-compact' : ''}`} title={compact ? view.text : view.hint ? t(view.hint) : undefined}>
          {compact ? view.short : view.text}
        </span>
      )}
    </>
  )
}
