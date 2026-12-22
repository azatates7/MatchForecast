import { DestroyRef, effect, inject, signal, type Signal } from '@angular/core';
import { scoreChanges } from './absences';
import type { MatchSummary } from './types';

/*
 * Skoru değişen maçların numaraları (GOAL_FLASH_MS boyunca): liste satırı ve maç başlığı kısa süre parlar. İlk yükleme ve başlama (skorsuz => 0-0) sayılmaz (scoreChanges). Bileşen kurucusunda (injection context) çağrılır.
 * React karşılığı: frontend/src/components/useGoalFlash.ts
 */
export const GOAL_FLASH_MS = 5000;

export function goalFlash(matches: () => MatchSummary[]): Signal<ReadonlySet<number>> {
  const flash = signal<ReadonlySet<number>>(new Set());
  let prev = new Map<number, string>();
  let timer: ReturnType<typeof setTimeout> | undefined;
  inject(DestroyRef).onDestroy(() => clearTimeout(timer));
  effect(() => {
    const { next, changed } = scoreChanges(prev, matches());
    prev = next;
    if (changed.length === 0)
      return;

    flash.set(new Set(changed));
    clearTimeout(timer);
    timer = setTimeout(() => flash.set(new Set()), GOAL_FLASH_MS);
  });

  return flash.asReadonly();
}