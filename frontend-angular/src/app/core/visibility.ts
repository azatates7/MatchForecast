/*
 * Periyodik isteği yalnızca sekme görünürken çalıştırır: arka plandaki sekme API kotası ve pil harcamasın.
 * Sekme yeniden görünür olunca işlev hemen bir kez çalışır (en az bir aralık geçtiyse) ve zamanlayıcı yeniden başlar.
 * Angular karşılığı: frontend-angular/src/app/core/visibility.ts (birebir aynı).
 */
export function visibleInterval(fn: () => void, ms: number): () => void {
  let timer: ReturnType<typeof setInterval> | undefined
  let lastRun = Date.now()
  const run = () => { lastRun = Date.now(); fn() }
  const stop = () => {
    if (timer === undefined)
      return

    clearInterval(timer)
    timer = undefined
  }
  const start = () => {
    stop()
    timer = setInterval(run, ms)
  }
  const onChange = () => {
    if (document.visibilityState !== 'visible') {
      stop()

      return
    }

    if (Date.now() - lastRun >= ms)
      run()

    start()
  }
  if (document.visibilityState === 'visible')
    start()

  document.addEventListener('visibilitychange', onChange)

  return () => {
    stop()
    document.removeEventListener('visibilitychange', onChange)
  }
}