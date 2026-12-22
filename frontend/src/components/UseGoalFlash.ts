import { useEffect, useRef, useState } from 'react'
import { scoreChanges } from '../Absences'
import type { MatchSummary } from '../types'

/*
 * Skoru değişen maçların numaraları (GOAL_FLASH_MS boyunca): liste satırı ve maç başlığı kısa süre parlar. İlk yükleme ve başlama (skorsuz => 0-0) sayılmaz (scoreChanges). Angular karşılığı: frontend-angular/src/app/core/goal-flash.ts
 */
export const GOAL_FLASH_MS = 5000

export function useGoalFlash(matches: MatchSummary[]): ReadonlySet<number> {
  const prev = useRef<Map<number, string>>(new Map())
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined)
  const [flash, setFlash] = useState<ReadonlySet<number>>(() => new Set())

  useEffect(() => {
    const { next, changed } = scoreChanges(prev.current, matches)
    prev.current = next
    if (changed.length === 0)
      return

    setFlash(new Set(changed))
    clearTimeout(timer.current)
    timer.current = setTimeout(() => setFlash(new Set()), GOAL_FLASH_MS)
  }, [matches])

  useEffect(() => () => clearTimeout(timer.current), [])

  return flash
}