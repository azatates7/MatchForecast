import type { CountdownView } from '../Countdown'
import { useI18n } from '../i18n/useI18n'

/*
 * Maça kalan süre (OSM tarzı): sol üst köşede süre rozeti, altında resmi 11 aşamasını yazan ilerleme çubuğu. Rozet, saran karta göre konumlanır (.has-countdown).
 * Süre ve aşama Countdown.ts > countdownView'den gelir. steps verilirse (maç başlığı) çubuğun altında analiz / resmi 11 / başlangıç saatleri de yazar.
 * Angular karşılığı: frontend-angular/src/app/components/countdown-bar.ts
 */
interface Props {
  view: CountdownView
  steps?: { analysis: string | null; lineups: string; kickoff: string }
}

export default function CountdownBar({ view, steps }: Props) {
  const { t } = useI18n()

  return (
    <>
      <span className={`countdown-badge is-${view.stage}`} role="img" aria-label={view.label} title={view.label}>
        <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
          <circle cx="12" cy="12" r="9" /><path d={view.stage === 'official' ? 'm8 12.5 2.7 2.7L16 9.6' : 'M12 7v5l3 2'} />
        </svg>
        {view.left}
      </span>
      <span className={`countdown-bar is-${view.stage}`} title={t(view.hint)}>
        <span className="countdown-fill" style={{ width: `${view.percent}%` }} />
        {view.stage !== 'official' && <span className="countdown-mark" />}
        <span className="countdown-text">{view.text}</span>
      </span>
      {steps && (
        <span className="countdown-steps">
          <span>{t('countdown.step.analysis')}{steps.analysis && ` ${steps.analysis}`}</span>
          <span>{t('countdown.step.lineups')} {steps.lineups}</span>
          <span>{t('countdown.step.kickoff')} {steps.kickoff}</span>
        </span>
      )}
    </>
  )
}
