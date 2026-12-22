import type { MatchSummary } from '../types'
import { useI18n } from '../i18n/useI18n'
import { useGoalFlash } from './UseGoalFlash'
import { liveScore } from './MatchStatus'

/*
 * Listedeki canlı maçın skoru değişince ekran okuyucuya haber verir (görsel gol vurgusunun sesli karşılığı). İlk yükleme okunmaz, yalnızca değişiklik. Angular karşılığı: frontend-angular/src/app/components/score-announcer.ts
 */
export default function ScoreAnnouncer({ matches }: { matches: MatchSummary[] }) {
  const { t } = useI18n()
  const changed = useGoalFlash(matches)
  const text = matches
    .filter(m => changed.has(m.id))
    .map(m => {
      const score = liveScore(m)

      return score ? t('live.scoreChanged', { home: m.homeTeam, homeGoals: score[0], away: m.awayTeam, awayGoals: score[1] }) : ''
    })
    .filter(Boolean)
    .join(' ')

  return <div className="sr-only" role="status" aria-live="polite" aria-atomic="true">{text}</div>
}