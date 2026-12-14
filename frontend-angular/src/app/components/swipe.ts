import { DestroyRef, Directive, ElementRef, inject, input } from '@angular/core';
import { swipeDirection } from '../core/absences';

// Bir iç öğenin işlediği hareket dıştakine ikinci kez işlenmez (takım sekmesi bölüm geçişinden önce gelir; dinleyiciler içten dışa çalışır).
const handled = new WeakSet<Event>();

// Hareket yana kayabilen bir öğede (bölüm çubuğu, geniş tablo) başladıysa o öğenin kendi kaydırmasıdır, sayılmaz.
function inHorizontalScroller(target: EventTarget | null, root: HTMLElement): boolean {
  for (let el = target instanceof Element ? target : null; el && el !== root; el = el.parentElement) {
    const overflow = getComputedStyle(el).overflowX;
    if ((overflow === 'auto' || overflow === 'scroll') && el.scrollWidth > el.clientWidth)
      return true;
  }

  return false;
}

/*
 * Dokunmatik ekranda yatay kaydırma: öğede sola / sağa hızlı kaydırınca onSwipe çağrılır (yön kuralları: swipeDirection).
 * onSwipe true dönerse hareket işlenmiş sayılır, dıştaki öğelerin kaydırması çalışmaz; false dönerse (ör. son takımdayken sola) dışarıya kalır.
 * Dinleyiciler passive: dikey kaydırma engellenmez. Yalnızca dokunmatikte çalışır. Dönen fonksiyon dinleyicileri söker.
 * React karşılığı: frontend/src/components/UseSwipe.ts
 */
export function attachSwipe(el: HTMLElement, onSwipe: (dir: 'left' | 'right') => boolean): () => void {
  let start: { x: number; y: number; t: number } | null = null;
  const onStart = (e: TouchEvent) => {
    start = e.touches.length === 1 && !inHorizontalScroller(e.target, el)
      ? { x: e.touches[0].clientX, y: e.touches[0].clientY, t: e.timeStamp }
      : null;
  };
  const onEnd = (e: TouchEvent) => {
    const touch = e.changedTouches[0];
    if (!start || !touch || handled.has(e))
      return;

    const dir = swipeDirection(start, { x: touch.clientX, y: touch.clientY, t: e.timeStamp }, innerWidth);
    start = null;
    if (dir && onSwipe(dir))
      handled.add(e);
  };
  el.addEventListener('touchstart', onStart, { passive: true });
  el.addEventListener('touchend', onEnd, { passive: true });

  return () => {
    el.removeEventListener('touchstart', onStart);
    el.removeEventListener('touchend', onEnd);
  };
}

/*
 * Şablonda kaydırma: <section [appSwipe]="onSwipe"> (işleyici attachSwipe kurallarıyla çağrılır; her harekette güncel işleyici okunur).
 */
@Directive({ selector: '[appSwipe]' })
export class Swipe {
  readonly appSwipe = input.required<(dir: 'left' | 'right') => boolean>();

  constructor() {
    const detach = attachSwipe(inject(ElementRef<HTMLElement>).nativeElement, dir => this.appSwipe()(dir));
    inject(DestroyRef).onDestroy(detach);
  }
}