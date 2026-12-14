import { useEffect, useState } from 'react'

/*
 * Medya sorgusu eşleşiyor mu; pencere boyutu değişince güncellenir. matchMedia yoksa (eski tarayıcı, test) fallback döner.
 */
export function useMediaQuery(query: string, fallback = false): boolean {
  const [matches, setMatches] = useState(() => globalThis.matchMedia?.(query).matches ?? fallback)

  useEffect(() => {
    const mq = globalThis.matchMedia?.(query)
    if (!mq)
      return

    const update = () => setMatches(mq.matches)
    update()
    mq.addEventListener('change', update)

    return () => mq.removeEventListener('change', update)
  }, [query])

  return matches
}