import { useCallback, useEffect, useState } from 'react'
import { useI18n } from '../../i18n/useI18n'
import { getDailyForecastJob, runDailyForecastJob, runHalfTimeJob, updateDailyForecastSchedule } from '../../api'
import type { DailyForecastJobStatus, DailyForecastRun } from '../../types'
import { ActionStatus, useAction } from './AdminUI'
import PopularTeamsSection from './PopularTeamsSection'

// İş sürerken ilerleme bu aralıkla yeniden okunur.
const POLL_MS = 5000
// Backend sınırı (DailyForecastSchedule.MaxTimes) ile aynı.
const MAX_TIMES = 6
const pad = (n: number) => String(n).padStart(2, '0')
const HOURS = Array.from({ length: 24 }, (_, i) => pad(i))
const MINUTES = Array.from({ length: 12 }, (_, i) => pad(i * 5))

/*
 * Zamanlanmış işler sekmesi (jobs.manage; Admin örtük olarak sahip): gece maç analizi (DailyForecastJob, Hangfire).
 * - Çalışma saatleri: saat + dakika seçilip eklenir, × ile kaldırılır; her değişiklik hemen kaydedilir. Cron'a backend çevirir, her saat ayrı bir job olur (aynı iş günde birden fazla kez çalışabilir).
 * - Durum: süren çalışmanın ilerlemesi ve başlatan. Son çalışma: başlangıç, süre, başlatan, maç sayıları.
 * - "Şimdi çalıştır": günün Süper Lig + popüler maçlarının ✓'ini kaldırır ve tahminlerini yeniden üretir.
 * - Popüler takımlar: her zaman alınacak takımlar (PopularTeamsSection).
 * Asıl yetki kontrolü API'dedir (/api/admin/jobs/daily-forecasts). Angular karşılığı: admin-jobs-tab.ts
 */
export default function JobsTab() {
  const { t, locale } = useI18n()
  const [status, setStatus] = useState<DailyForecastJobStatus | null>(null)
  const [state, setState] = useState<{ loading: boolean; error?: string }>({ loading: true })
  const action = useAction()
  const scheduleAction = useAction()
  const [hour, setHour] = useState('00')
  const [minute, setMinute] = useState('15')

  const reload = useCallback(async (silent = false) => {
    if (!silent)
      setState({ loading: true })

    try {
      setStatus(await getDailyForecastJob())
      setState({ loading: false })
    } catch (e) {
      setState({ loading: false, error: (e as Error).message })
    }
  }, [])

  useEffect(() => { reload() }, [reload])

  // Çalışırken birkaç saniyede bir sessizce yenile; bitince durur.
  const running = status?.running != null
  useEffect(() => {
    if (!running)
      return

    const id = setInterval(() => reload(true), POLL_MS)

    return () => clearInterval(id)
  }, [running, reload])

  const num = (n: number) => n.toLocaleString(locale)
  const time = (iso: string) => new Date(iso).toLocaleString(locale, { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' })
  const minutes = (from: string, to: string) => Math.max(1, Math.round((Date.parse(to) - Date.parse(from)) / 60000))
  const who = (user: string | null) => (user ? t('jobs.byUser', { user }) : t('jobs.byScheduler'))

  // force=false: "Eksikleri tamamla" (hedefleri yeniden seçer, yalnızca tahmini olmayanları üretir)
  const run = (force = true) => {
    if (!window.confirm(t(force ? 'jobs.confirmRun' : 'jobs.confirmRunMissing')))
      return

    action.run(async () => {
      await runDailyForecastJob(force)
      // Hangfire işi bir iki saniye içinde alır; ilerleme görünsün diye kısa bir bekleme sonrası yenilenir.
      await new Promise(r => setTimeout(r, 1500))
      await reload(true)
    }, t('jobs.started'))
  }

  // İkinci yarı analizi zamanlanmaz; devre arasındaki maçlar için buradan elle başlatılır.
  const runHalfTime = () => {
    if (!window.confirm(t('jobs.confirmHalfTime')))
      return

    action.run(() => runHalfTimeJob(), t('jobs.halfTimeStarted'))
  }

  // Saat listesini kaydeder; doğrulama hatası API'ye gitmeden gösterilir.
  const saveTimes = (times: string[], error?: string) => {
    scheduleAction.run(async () => {
      if (error)
        throw new Error(error)

      await updateDailyForecastSchedule(times)
      await reload(true)
    }, t('jobs.scheduleSaved', { times: [...times].sort((a, b) => a.localeCompare(b)).join(', ') }))
  }

  const addTime = () => {
    const current = status?.times ?? []
    const value = `${hour}:${minute}`
    saveTimes([...current, value],
      current.includes(value) ? t('jobs.timeExists', { time: value })
        : current.length >= MAX_TIMES ? t('jobs.maxTimes', { n: MAX_TIMES })
        : undefined)
  }

  const removeTime = (value: string) => {
    const rest = (status?.times ?? []).filter(x => x !== value)
    saveTimes(rest, rest.length === 0 ? t('jobs.lastTime') : undefined)
  }

  const r = status?.running

  // Son çalışmalar tablosu (gece analizi ve maç öncesi güncelleme aynı biçimde).
  const runsTable = (runs: DailyForecastRun[]) => (
    <div className="admin-table-wrap">
      <table className="admin-table">
        <thead>
          <tr>
            <th>{t('jobs.startedAt')}</th>
            <th>{t('jobs.duration')}</th>
            <th>{t('jobs.triggeredBy')}</th>
            <th>{t('jobs.matches')}</th>
            <th>{t('jobs.failed')}</th>
          </tr>
        </thead>
        <tbody>
          {runs.map(run => (
            <tr key={run.startedAt}>
              <td>{time(run.startedAt)}</td>
              <td>{t('jobs.minutes', { n: num(minutes(run.startedAt, run.finishedAt)) })}</td>
              <td>{who(run.triggeredBy)}</td>
              <td>
                {num(run.total)}
                <div className="acc-sub">{t('jobs.matchesSub', { generated: num(run.generated), cached: num(run.alreadyCached) })}</div>
              </td>
              <td>
                {num(run.failed.length)}
                {run.failed.length > 0 && <div className="jobs-failed">{run.failed.join(', ')}</div>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )

  return (
    <>
      <p className="admin-hint admin-note admin-intro">{t('jobs.intro')}</p>
      <div className="admin-toolbar">
        <button type="button" className="cache-btn" onClick={() => reload()} disabled={state.loading || action.busy}>{t('admin.usage.refresh')}</button>
        {status?.enabled && (
          <>
            <button type="button" className="cache-btn" onClick={() => run(false)} disabled={state.loading || action.busy || running}>{t('jobs.runMissing')}</button>
            <button type="button" className="cache-btn" onClick={() => run()} disabled={state.loading || action.busy || running}>{t('jobs.run')}</button>
          </>
        )}
        {status?.enabled && (
          <button type="button" className="cache-btn" onClick={runHalfTime} disabled={state.loading || action.busy}>{t('jobs.runHalfTime')}</button>
        )}
      </div>
      <ActionStatus state={action} />

      {state.loading ? <p className="admin-placeholder pulse">{t('admin.loading')}</p>
        : state.error ? <p className="note-error" role="alert">{state.error}</p>
        : status && !status.enabled ? <p className="admin-placeholder">{t('jobs.disabled')}</p>
        : status && (
          <>
            <section className="jobs-section">
              <h3 className="section-title">{t('jobs.times')}</h3>
              <div className="jobs-times">
                {status.times.map(x => (
                  <span key={x} className="jobs-time-chip">
                    {x}
                    <button type="button" aria-label={t('jobs.removeTime', { time: x })} title={t('jobs.removeTime', { time: x })}
                      onClick={() => removeTime(x)} disabled={scheduleAction.busy}>×</button>
                  </span>
                ))}
                {status.cron && <span className="jobs-time-chip">{status.cron}</span>}
              </div>
              {status.cron && <p className="admin-hint">{t('jobs.legacyCron', { cron: status.cron })}</p>}
              <div className="jobs-add">
                <select className="search" aria-label={t('jobs.hour')} value={hour} onChange={e => setHour(e.target.value)}>
                  {HOURS.map(h => <option key={h} value={h}>{h}</option>)}
                </select>
                <span className="jobs-add-sep" aria-hidden="true">:</span>
                <select className="search" aria-label={t('jobs.minute')} value={minute} onChange={e => setMinute(e.target.value)}>
                  {MINUTES.map(m => <option key={m} value={m}>{m}</option>)}
                </select>
                <button type="button" className="cache-btn" onClick={addTime} disabled={scheduleAction.busy}>{t('jobs.addTime')}</button>
              </div>
              <p className="jobs-meta">
                {t('jobs.nextRun', { time: status.nextRun ? time(status.nextRun) : t('jobs.unknown') })}
                {' · '}{t('jobs.zone', { tz: status.timeZone })}
                {status.scheduleUpdatedBy && status.scheduleUpdatedAt && (
                  <>{' · '}{t('jobs.changedBy', { user: status.scheduleUpdatedBy, time: time(status.scheduleUpdatedAt) })}</>
                )}
              </p>
              <ActionStatus state={scheduleAction} />
            </section>

            <PopularTeamsSection />

            <section className="jobs-section">
              <h3 className="section-title">{t('jobs.status')}</h3>
              {!r ? <p className="jobs-meta">{t('jobs.idle')}</p> : (
                <>
                  <div className="jobs-progress" role="progressbar" aria-valuemin={0} aria-valuemax={r.total} aria-valuenow={r.done}>
                    <div className="jobs-progress-bar" style={{ width: `${r.total ? Math.round((r.done / r.total) * 100) : 0}%` }} />
                  </div>
                  <p className="jobs-meta">
                    {r.total === 0 ? t('jobs.preparing') : t('jobs.progress', { done: num(r.done), total: num(r.total) })}
                    {r.current && <>{' · '}{t('jobs.current', { match: r.current })}</>}
                    {' · '}{t('jobs.runningBy', { who: who(r.triggeredBy) })}
                  </p>
                </>
              )}
            </section>

            <section className="jobs-section">
              <h3 className="section-title">{t('jobs.recentRuns')}</h3>
              {status.recentRuns.length === 0 ? <p className="jobs-meta">{t('jobs.never')}</p> : runsTable(status.recentRuns)}
            </section>

            {/* Maç öncesi tekil yenileme (PreMatchRefreshJob): açıklama ve son çalışmaları; zamanlama sabit (5 dk'da bir). */}
            <section className="jobs-section">
              <h3 className="section-title">{t('jobs.preMatch')}</h3>
              <p className="jobs-meta">
                {status.preMatchEnabled ? t('jobs.preMatchOn', { n: status.preMatchMinutes ?? 60 }) : t('jobs.preMatchOff')}
              </p>
              {status.preMatchEnabled && (!status.recentPreMatchRuns?.length
                ? <p className="jobs-meta">{t('jobs.preMatchNone')}</p>
                : runsTable(status.recentPreMatchRuns))}
            </section>
          </>
        )}
    </>
  )
}