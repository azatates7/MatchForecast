import { useCallback, useRef } from 'react'
import { swipeDirection } from '../Absences'

// Bir iç öğenin işlediği hareket dıştakine ikinci kez işlenmez (takım sekmesi bölüm geçişinden önce gelir; dinleyiciler içten dışa çalışır).
const handled = new WeakSet<Event>()

// Hareket yana kayabilen bir öğede (bölüm çubuğu, geniş tablo) başladıysa o öğenin kendi kaydırmasıdır, sayılmaz.
function inHorizontalScroller(target: EventTarget | null, root: HTMLElement): boolean {
  for (let el = target instanceof Element ? target : null; el && el !== root; el = el.parentElement) {
    const overflow = getComputedStyle(el).overflowX
    if ((overflow === 'auto' || overflow === 'scroll') && el.scrollWidth > el.clientWidth)
      return true
  }

  return false
}

/*
 * Dokunmatik ekranda yatay kaydırma: dönen ref'in bağlandığı öğede sola / sağa hızlı kaydırınca onSwipe çağrılır (yön kuralları: swipeDirection).
 * onSwipe true dönerse hareket işlenmiş sayılır, dıştaki öğelerin kaydırması çalışmaz; false dönerse (ör. son takımdayken sola) dışarıya kalır.
 * Dikey kaydırmayı engellemez (dinleyiciler passive); yalnızca dokunmatikte çalışır (fare sürüklemesi sayılmaz).
 * Geri çağırmalı ref döner: öğe sonradan çizilse de (veri yüklenince) dinleyiciler bağlanır, öğe kalkınca sökülür.
 */
export function useSwipe<T extends HTMLElement>(onSwipe: (dir: 'left' | 'right') => boolean): (el: T | null) => void {
  // Her çizimde güncel işleyici (dinleyici yeniden bağlanmaz).
  const handler = useRef(onSwipe)
  handler.current = onSwipe
  const detach = useRef<(() => void) | null>(null)

  return useCallback((el: T | null) => {
    detach.current?.()
    detach.current = null
    if (!el)
      return

    let start: { x: number; y: number; t: number } | null = null
    const onStart = (e: TouchEvent) => {
      start = e.touches.length === 1 && !inHorizontalScroller(e.target, el)
        ? { x: e.touches[0].clientX, y: e.touches[0].clientY, t: e.timeStamp }
        : null
    }
    const onEnd = (e: TouchEvent) => {
      const touch = e.changedTouches[0]
      if (!start || !touch || handled.has(e))
        return

      const dir = swipeDirection(start, { x: touch.clientX, y: touch.clientY, t: e.timeStamp }, innerWidth)
      start = null
      if (dir && handler.current(dir))
        handled.add(e)
    }
    el.addEventListener('touchstart', onStart, { passive: true })
    el.addEventListener('touchend', onEnd, { passive: true })
    detach.current = () => {
      el.removeEventListener('touchstart', onStart)
      el.removeEventListener('touchend', onEnd)
    }
  }, [])
}