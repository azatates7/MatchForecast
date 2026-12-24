import { useEffect, useRef, useState } from 'react'
import { useI18n } from '../i18n/useI18n'
import { SECTION_KEYS, SECTION_LABEL, activeSection, swipeSection, type SectionKey } from '../Absences'
import { useSwipe } from './UseSwipe'

// Bölüme gidilirken etkin çip kilidinin en uzun süresi (scrollend gelmeyen tarayıcı ya da kaydırma gerekmeyen hedef için).
const SCROLL_LOCK_MS = 900

/*
 * Maç sayfasındaki bölüm gezinme çubuğu: üst barın (telefonda skor çubuğunun) altında yapışkan; çipe dokununca bölüme kayar, ekrandaki bölümün çipi yeşil olur.
 * Bölümler data-section özniteliğiyle işaretlidir (ör. <section data-section="referee">); sayfada olmayan bölümün çipi çıkmaz.
 * Bazı bölümler sonradan yüklenir (son 5 maç, puan durumu), bu yüzden liste maç görünümündeki değişiklikler izlenerek (MutationObserver) güncellenir.
 * Katlanmış "Maç ayrıntıları" içindeki bölüme gidilirken bölüm önce açılır.
 * Puan durumu dar ekranda "Maç ayrıntıları" içinde bir bölümdür; genişte sağ sütunda olduğu için çipi çıkmaz (WIDE_ASIDE_QUERY).
 * Dokunmatik ekranda maç sayfasında sola kaydırınca sonraki, sağa kaydırınca önceki bölüme gidilir (swipeSection).
 * Çipe dokununca (ya da kaydırınca) hedef çip hemen etkin olur; sayfa kayarken aradan geçen bölümler çipi değiştirmez, çubuk da yatayda yumuşak kaydırılmaz (iki yumuşak kaydırma çakışınca sayfa kaydırması takılıyordu). Kilit scrollend ile, gelmezse SCROLL_LOCK_MS sonra kalkar.
 * Takım sekmeli bölümlerde (Son 5 Maç, Eksikler, İlk 11) önce takım değişir; son / ilk takımdayken hareket bölüm geçişine kalır (useSwipe).
 * Angular karşılığı: frontend-angular/src/app/components/section-nav.ts
 */
export default function SectionNav({ matchId }: { matchId: number }) {
  const { t } = useI18n()
  const navRef = useRef<HTMLElement>(null)
  const [present, setPresent] = useState<SectionKey[]>([])
  const [active, setActive] = useState<SectionKey | null>(null)
  // Bölüme gidilirken hedef bölüm; doluyken kaydırma etkin çipi değiştirmez.
  const lockRef = useRef<SectionKey | null>(null)

  // Sayfadaki bölümler: maç makalesi (dar ekranda puan durumu dahil) taranır; genişte sağ sütundaki puan durumu bölüm sayılmaz.
  useEffect(() => {
    const root = navRef.current?.closest('article') ?? document.body
    const scan = () => {
      const next = SECTION_KEYS.filter(k => root.querySelector(`[data-section="${k}"]`))
      setPresent(prev => (prev.length === next.length && prev.every((k, i) => k === next[i]) ? prev : next))
    }
    scan()
    const observer = new MutationObserver(scan)
    observer.observe(root, { childList: true, subtree: true })

    return () => observer.disconnect()
  }, [matchId])

  // Etkin bölüm: çubuğun altından geçen son bölüm (activeSection); kaydırmada en çok karede bir hesaplanır.
  useEffect(() => {
    const root = navRef.current?.closest('article') ?? document.body
    let frame = 0
    const update = () => {
      frame = 0
      if (lockRef.current)
        return

      const bottom = navRef.current?.getBoundingClientRect().bottom ?? 0
      const tops = present
        .map(k => ({ key: k, top: root.querySelector(`[data-section="${k}"]`)?.getBoundingClientRect().top ?? Infinity }))
      setActive(activeSection(tops, bottom))
    }
    const onScroll = () => { if (!frame) frame = requestAnimationFrame(update) }
    update()
    addEventListener('scroll', onScroll, { passive: true })

    return () => { removeEventListener('scroll', onScroll); if (frame) cancelAnimationFrame(frame) }
  }, [present])

  // Etkin çip çubukta görünür kalır (yatay kaydırma; sayfa dikeyde kaymaz).
  useEffect(() => {
    const nav = navRef.current
    const chip = nav?.querySelector<HTMLElement>('[aria-current="true"]')
    if (!nav || !chip)
      return

    if (chip.offsetLeft < nav.scrollLeft || chip.offsetLeft + chip.offsetWidth > nav.scrollLeft + nav.clientWidth)
      nav.scrollTo({ left: chip.offsetLeft - 16, behavior: lockRef.current ? 'auto' : 'smooth' })
  }, [active])

  // Maç makalesinde kaydırma: sonraki / önceki bölüm. Çubuk gizliyken (iki bölümden az) çalışmaz.
  const swipe = useSwipe<HTMLElement>(dir => {
    const next = present.length >= 2 ? swipeSection(present, active, dir) : null
    if (next)
      go(next)

    return next !== null
  })
  useEffect(() => {
    swipe(navRef.current?.closest('article') ?? null)

    return () => swipe(null)
  }, [swipe])

  const go = (key: SectionKey) => {
    const root = navRef.current?.closest('article') ?? document.body
    const target = root.querySelector<HTMLElement>(`[data-section="${key}"]`)
    if (!target)
      return

    // Katlanır bölüm (en olası tahminler) gidilince açılır.
    if (target instanceof HTMLDetailsElement)
      target.open = true

    // Hedef çip hemen etkin; kaydırma bitince (scrollend) ya da en geç SCROLL_LOCK_MS sonra kilit kalkar.
    lockRef.current = key
    setActive(key)
    let timer = 0
    const release = () => {
      if (lockRef.current === key)
        lockRef.current = null

      clearTimeout(timer)
      removeEventListener('scrollend', release)
    }
    timer = window.setTimeout(release, SCROLL_LOCK_MS)
    addEventListener('scrollend', release, { once: true })
    const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches
    target.scrollIntoView({ behavior: reduceMotion ? 'auto' : 'smooth', block: 'start' })
  }

  // Çubuk her zaman çizilir (bölümler izlenebilsin diye); ikiden az bölüm varken gizli.
  return (
    <nav ref={navRef} className="section-nav" aria-label={t('nav.aria')} hidden={present.length < 2}>
      {present.map(k => (
        <button key={k} type="button" data-target={k} aria-current={k === (active ?? present[0]) ? 'true' : undefined} onClick={() => go(k)}>
          {t(SECTION_LABEL[k])}
        </button>
      ))}
    </nav>
  )
}